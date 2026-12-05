// RISC-V owns model deployment, job launch, IRQ acceptance and frame publish.
#include <stdint.h>
#include "bsp.h"
#include "intc.h"
#include "plic.h"
#include "tri_accel_driver.h"
#include "tri_control.h"
#include "tri_switch_trace.h"
#include "tri_console.h"
#include "tri_key.h"
#include "tri_ai.h"
#include "tri_ai_backend.h"
#include <stdio.h>
#include <string.h>
#include "tri_abi3_deploy.h"
#include "tri_prepared_cache.h"
#include "tri_flash_identify.h"
#include "tri_model_flash_ro.h"
#include "model_catalog_exact.h"
#include "tri_touch.h"
#include "j7_uart.h"
#include "comic_local_clear.h"
#ifndef TRI_SWITCH_INPUT_OVERLAP
#error Select the bounded input/cache schedule explicitly
#endif
extern "C" {
#include "sensor_bus.h"
#include "sensor_recipe.h"
alignas(64) volatile uint32_t tri_switch_trace[64]={0};
alignas(64) volatile uint32_t tri_live[64]={0x544c4931,0};
alignas(64) volatile uint32_t tri_flash_live[32]={0x464c5631,0};
// Local-cut v2: hardware keeps hard palette boundaries. CPU mode1 only
// clears unsupported isolated dark pixels using packed masks; mode0 bypasses it.
alignas(64) volatile uint32_t tri_cleanup[64]={0x434c4e31,2,1};
}
#define MMIO(a) (*(volatile uint32_t *)(uintptr_t)(a))
static constexpr uint32_t LINE=0xf8110000,JOB=LINE+0x200;
static tri_control control;
extern "C" { alignas(64) volatile uint32_t tri_stage1[32]={0x41424933,3,150000000}; }
static tri_console console;
static tri_console wifi_console;
static tri_touch_parser j7_touch_parser;
static tri_key key;
static tri_ai ai;static bool ai_ready;static uint64_t telemetry_started;
static void ai_emit(void*,const char *text){tri_console_message(&console,text);}
static void wifi_ai_emit(void*,const char *text){tri_console_message(&wifi_console,text);}
static int ai_apply(void*,unsigned,const uint8_t*,unsigned);
static uint32_t console_last_poll,console_poll_valid;
static uint32_t desired_model,view_seen;
static bool preview_capable;
static void clean_status(){
 char text[192];
 unsigned us=tri_cleanup[6]?(unsigned)((uint64_t)tri_cleanup[5]*1000000u/tri_cleanup[6]):0;
 snprintf(text,sizeof(text),"CLEAN_STATUS mode=%u pending=%u frames=%u source=%u us=%u spatial=%u temporal=%u pixels=%u kind=local_cut",
  (unsigned)tri_cleanup[2],(unsigned)tri_cleanup[17],(unsigned)tri_cleanup[15],(unsigned)tri_cleanup[13],us,
  (unsigned)tri_cleanup[7],(unsigned)tri_cleanup[8],(unsigned)tri_cleanup[10]);
 tri_console_message(&console,text);
}
static void service_console();
static volatile int completion_result=TRI_ACCEL_NOT_DONE;
static tri_accel_completion completion;
static void flush(){asm volatile("fence iorw, iorw\n.word 0x500f\nfence iorw, iorw" ::: "memory");}
static void fail(uint32_t e){
 csr_write(mie,0);csr_clear(mstatus,MSTATUS_MIE);
 tri_switch_trace[TS_ERROR]=e;tri_switch_trace[TS_ACTIVE]=0;
 MMIO(LINE+4)=0;tri_flash_live[1]=255;tri_live[3]=e;tri_live[1]=255;control.state=TRI_CONTROL_ERROR;flush();
 // A fatal trap may interrupt foreground console work. Start a fresh queue.
 tri_console_init(&console);tri_console_init(&wifi_console);
 tri_console_fault(&console,e);tri_console_fault(&wifi_console,e);
 for(;;)service_console();
}
static uint32_t rd(void*,uint32_t o){return MMIO(TRI_ACCEL_BASE+o);}
static int wr(void*,uint32_t o,uint32_t v){MMIO(TRI_ACCEL_BASE+o)=v;asm volatile("fence iorw, iorw" ::: "memory");return 0;}
static tri_accel_io accel={0,rd,wr};
// Runtime firmware contains metadata/CRCs only. No model array fallback.
static constexpr uint32_t MODEL_FLASH_BASE=0x400000u,MODEL_FLASH_BYTES=204800u;
static constexpr uint32_t LOAD_TIMEOUT=BSP_CLINT_HZ*15u;
static tri_flash_ro flash_device;
static tri_model_flash_ro flash_backend;
static uint32_t load_begin,load_active;
static uint32_t ticks(void*);

static uint32_t trace_dump_word=64,trace_ready_sent;
static uint32_t trace_timer_min,trace_timer_max,trace_timer_sum;
extern "C" uint32_t tri_switch_now(void){return ticks(0);}
static void trace_calibrate(){
 trace_timer_min=0xffffffffu;
 for(unsigned i=0;i<32;++i){
  uint32_t begin=tri_switch_now(),end=tri_switch_now(),delta=end-begin;
  if(delta<trace_timer_min)trace_timer_min=delta;
  if(delta>trace_timer_max)trace_timer_max=delta;
  trace_timer_sum+=delta;
 }
}
static void trace_request(uint32_t model,uint32_t received){
 if(tri_switch_trace[TS_ACTIVE]){++tri_switch_trace[TS_NESTED_REQUESTS];return;}
 uint32_t sequence=tri_switch_trace[3]+1;
 for(unsigned i=0;i<64;++i)tri_switch_trace[i]=0;
 trace_dump_word=64;trace_ready_sent=0;
 tri_switch_trace[0]=0x53575431;tri_switch_trace[1]=4;
 tri_switch_trace[2]=BSP_CLINT_HZ;tri_switch_trace[3]=sequence;
 tri_switch_trace[4]=model;tri_switch_trace[5]=control.model.model_id;
 tri_switch_trace[TS_TARGET_EPOCH]=control.epoch+1;
 tri_switch_trace[TS_REQUEST_STATE]=control.state;
 tri_switch_trace[TS_RECEIPT]=received;tri_switch_trace[54]=1u<<TS_RECEIPT;
 tri_switch_trace[TS_TIMER_MIN]=trace_timer_min;tri_switch_trace[TS_TIMER_MAX]=trace_timer_max;
 tri_switch_trace[TS_TIMER_SUM]=trace_timer_sum;tri_switch_trace[TS_TIMER_SAMPLES]=32;
 // Runtime counters bind actual Flash deltas and the ISP identity to this request.
 tri_switch_trace[12]=tri_flash_live[9];tri_switch_trace[13]=tri_flash_live[8];
 tri_switch_trace[34]=TRI_SWITCH_INPUT_OVERLAP?3u:0u;tri_switch_trace[62]=MMIO(LINE+0x7c);
 tri_switch_trace[TS_ACTIVE]=1;
}
static void trace_poll(uint32_t now){
 if(!tri_switch_trace[TS_ACTIVE])return;
 if(tri_switch_trace[TS_FLAGS]&8u){
  uint32_t before=ticks(0),id=MMIO(LINE+0x44),after=ticks(0);
  tri_switch_trace[TS_DISPLAY_ID]=id;
  tri_switch_trace[TS_DISPLAY_FLAGS]=MMIO(LINE+0x3c);
  if(id==tri_switch_trace[TS_FIRST_SOURCE]){
   tri_trace_record(TS_DISPLAY_LO,tri_switch_trace[56]?tri_switch_trace[TS_POLL_PREV]:tri_switch_trace[TS_FIRST_COMPLETE]);
   tri_trace_record(TS_DISPLAY_HI,after);tri_switch_trace[TS_FLAGS]|=16u;
   tri_switch_trace[60]=tri_flash_live[9];tri_switch_trace[61]=tri_flash_live[8];
   tri_switch_trace[45]=tri_switch_trace[60]-tri_switch_trace[12];
   tri_switch_trace[TS_FLASH_BYTES]=tri_switch_trace[61]-tri_switch_trace[13];
   tri_switch_trace[TS_ACTIVE]=0;
  }
  tri_switch_trace[TS_POLL_PREV]=before;tri_switch_trace[56]=1;
 }
 if((uint32_t)(now-tri_switch_trace[TS_RECEIPT])>5u*BSP_CLINT_HZ){
  tri_switch_trace[TS_ERROR]=0x54524354u;tri_switch_trace[TS_ACTIVE]=0;
 }
}

static uint32_t flash_rd(void*,uint32_t o){return MMIO(SYSTEM_SPI_0_IO_CTRL+o);}
static void flash_wr(void*,uint32_t o,uint32_t v){MMIO(SYSTEM_SPI_0_IO_CTRL+o)=v;asm volatile("fence iorw, iorw" ::: "memory");}
static uint32_t flash_ticks(void*){
 // service_console uses raw ticks(), never this SPI callback; no recursion.
 // It only queues requests. Deployment remains owned by the main loop.
 service_console();return ticks(0);
}
static int live_flash_read(void*,uint32_t offset,void *dst,uint32_t length){
 uint32_t trace_begin=tri_trace_begin_span();
 if(!load_active||(uint32_t)(ticks(0)-load_begin)>=LOAD_TIMEOUT){
  flash_device.poisoned=1;flash_backend.last_error=TRI_FLASH_TIMEOUT;return TRI_FLASH_TIMEOUT;
 }
 int rc=tri_model_flash_ro_read(&flash_backend,offset,dst,length);
 if(!rc&&(uint32_t)(ticks(0)-load_begin)>=LOAD_TIMEOUT){flash_device.poisoned=1;rc=TRI_FLASH_TIMEOUT;}
 flash_backend.last_error=rc;tri_flash_live[15]=(uint32_t)rc;
 if(!rc){tri_flash_live[8]+=length;++tri_flash_live[9];}
 if(tri_switch_trace[TS_ACTIVE])tri_switch_trace[TS_FLASH_TICKS]+=ticks(0)-trace_begin;
 return rc;
}
static int prepare_flash(){
 tri_flash_live[1]=1;
 flash_device={0,flash_rd,flash_wr,flash_ticks,BSP_CLINT_HZ*2u,10000u,0,0};
 int rc=tri_flash_ro_init(&flash_device,74);if(rc)return rc;
 uint8_t id[3],status[3],scratch[512];tri_flash_capacity cap={};
 rc=tri_flash_ro_identity(&flash_device,id,status);if(rc)return rc;
 tri_flash_live[3]=(uint32_t)id[0]|((uint32_t)id[1]<<8)|((uint32_t)id[2]<<16);
 tri_flash_live[4]=(uint32_t)status[0]|((uint32_t)status[1]<<8)|((uint32_t)status[2]<<16);
 if(tri_flash_live[3]!=0x1760efu||(status[0]&3u))return -30;
 rc=tri_flash_ro_identify(&flash_device,id,scratch,&cap);if(rc)return rc;
 if(cap.bytes!=0x800000u)return -31;
 rc=tri_model_flash_ro_bind(&flash_backend,&flash_device,MODEL_FLASH_BASE,MODEL_FLASH_BYTES);
 tri_flash_live[5]=cap.bytes;tri_flash_live[6]=MODEL_FLASH_BASE;tri_flash_live[7]=MODEL_FLASH_BYTES;
 tri_flash_live[16]=cap.origin;tri_flash_live[1]=rc?255u:2u;return rc;
}
static int ddr_write(void*,uint32_t address,const void *src,uint32_t length){
 const unsigned char *p=(const unsigned char*)src;volatile unsigned char *d=(volatile unsigned char*)(uintptr_t)address;
 uint32_t i=0;
 if(((address|(uintptr_t)src)&3u)==0){
  volatile uint32_t *dw=(volatile uint32_t*)(uintptr_t)address;
  const uint32_t *sw=(const uint32_t*)src;
  for(;i+4<=length;i+=4)dw[i/4]=sw[i/4];
 }
 for(;i<length;i++)d[i]=p[i];
 return 0;
}
static tri_prepared_cache prepared_cache;
static void cache_sync(void*){flush();}
static uint32_t cache_now(void*){return ticks(0);}
static tri_model_flash model_flash={0,live_flash_read};
static tri_model_ddr model_ddr={0,ddr_write};
static const tri_model_catalog model_catalog={model_entries,3};
static int select_model(uint32_t model){
 load_begin=ticks(0);load_active=1;tri_flash_live[13]=1;tri_flash_live[1]=3;tri_flash_live[11]=model;
 tri_trace_mark(TS_DEPLOY_BEGIN);
 int rc=tri_cache_select(&prepared_cache,&control,model);
 tri_trace_mark(TS_DEPLOY_END);
 if(tri_switch_trace[TS_ACTIVE]){
  tri_switch_trace[TS_RAW_CRC_TICKS]=prepared_cache.source_check_ticks;
  tri_switch_trace[TS_RAW_CRC_BYTES]=prepared_cache.bytes;
  tri_switch_trace[TS_DDR_TICKS]=prepared_cache.copy_ticks;tri_switch_trace[TS_DDR_BYTES]=prepared_cache.bytes;
  tri_switch_trace[TS_PREP_CRC_TICKS]=prepared_cache.destination_check_ticks;tri_switch_trace[TS_PREP_CRC_BYTES]=prepared_cache.bytes;
  tri_switch_trace[44]=prepared_cache.visibility_ticks;
 }
 tri_flash_live[10]=ticks(0)-load_begin;load_active=0;tri_flash_live[13]=0;
 tri_flash_live[2]=(uint32_t)rc;tri_flash_live[15]=(uint32_t)flash_backend.last_error;
 if(!rc&&ai_ready){
  int safe=control.state==TRI_CONTROL_IDLE&&MMIO(JOB+4)<=1&&!(MMIO(TRI_ACCEL_BASE+0x0c)&3u)&&!(MMIO(TRI_ACCEL_BASE+0x24)&1u);
  if(tri_ai_activate(&ai,model,control.epoch,safe,ai_apply,0,ai_emit,0))rc=TRI_CONTROL_FAULT;
 }
 if(!rc){MMIO(LINE+0x98)=model;asm volatile("fence iorw, iorw" ::: "memory");}
 if(!rc)++tri_flash_live[12];
 tri_flash_live[1]=rc&&rc!=TRI_CONTROL_UNSUPPORTED?255u:4u;flush();return rc;
}
extern "C" void trap(){
 uint32_t cause=csr_read(mcause);
 if(cause!=0x8000000bu)fail(0xe1000000|(cause&0xffff));
 uint32_t g=plic_claim(BSP_PLIC,BSP_PLIC_CPU_0);
 if(g==SYSTEM_PLIC_USER_INTERRUPT_B_INTERRUPT){
  int rc=tri_control_collect(&control,&completion);
  completion_result=rc==TRI_CONTROL_BUSY?TRI_ACCEL_NOT_DONE:rc;++tri_live[4];
  if(rc==TRI_CONTROL_OK&&tri_switch_trace[TS_ACTIVE]){
   if(completion.epoch==tri_switch_trace[TS_TARGET_EPOCH]&&completion.source_id==tri_switch_trace[TS_FIRST_SOURCE]){
    tri_switch_trace[TS_FIRST_COMPLETE]=ticks(0);tri_switch_trace[55]|=1u<<TS_FIRST_COMPLETE;
    tri_switch_trace[57]=completion.epoch;tri_switch_trace[58]=completion.source_id;tri_switch_trace[TS_FLAGS]|=4u;
    tri_switch_trace[TS_FIRST_STYLE]=completion.style_id;tri_switch_trace[TS_COMPLETION_ERROR]=completion.error;
   }else if(completion.epoch!=tri_switch_trace[TS_TARGET_EPOCH]&&!tri_switch_trace[TS_OLD_COMPLETE]){
    tri_switch_trace[TS_OLD_COMPLETE]=ticks(0);tri_switch_trace[TS_OLD_SOURCE]=completion.source_id;
    tri_switch_trace[TS_OLD_STYLE]=completion.style_id;tri_switch_trace[TS_OLD_EPOCH]=completion.epoch;
   }
  }
 }
 else if(g)fail(0xe2000000|g);
 if(g)plic_release(BSP_PLIC,BSP_PLIC_CPU_0,g);
}
static uint32_t bus_rd(void*,uint32_t a){return MMIO(0xf8015000+a);}
static void bus_wr(void*,uint32_t a,uint32_t v){MMIO(0xf8015000+a)=v;}
static uint32_t ticks(void*){return MMIO(BSP_CLINT+0xbff8);}
static sensor_bus camera={0,bus_rd,bus_wr,ticks};
static tri_control_clock control_clock={0,ticks};
static tri_console_status console_status(){
 // Keep a single query coherent with the completion ISR. Never hold the
 // interrupt mask while formatting or transmitting a response.
 uint32_t saved=csr_read(mstatus);csr_clear(mstatus,MSTATUS_MIE);
 asm volatile("" ::: "memory");
 tri_console_status status={tri_live[1],control.state,
  control.model.version?(preview_capable?desired_model:control.model.model_id):TRI_CONSOLE_NO_MODEL,control.epoch,
  preview_capable&&(MMIO(LINE+0x84)&3u)?TRI_CONSOLE_NO_MODEL:((tri_live[46]&0x100u)?(tri_live[46]&0xffu):TRI_CONSOLE_NO_MODEL),
  tri_live[6],tri_live[5],tri_live[3],ai.active[1].id,ai.active[1].crc};
 asm volatile("" ::: "memory");
 if(saved&MSTATUS_MIE)csr_set(mstatus,MSTATUS_MIE);
 return status;
}
static void queue_model(uint32_t model,uint32_t received){
 desired_model=model;
 // While the requested view is original, selecting a model only changes the
 // resume choice. It cannot change the ISP generation, cache or input stream.
 if(preview_capable&&(MMIO(LINE+0x84)&1u)){tri_live[46]=0;return;}
 if(!preview_capable||!(MMIO(LINE+0x84)&2u))trace_request(model,received);
 tri_live[46]=0x100u|model;
 if(TRI_SWITCH_INPUT_OVERLAP){MMIO(LINE+0x70)=5;asm volatile("fence iorw, iorw" ::: "memory");}
}
static void apply_touch_frame(const tri_touch_frame& frame){
 MMIO(LINE+0x8c)=tri_touch_pack_xy(&frame);
 MMIO(LINE+0x90)=tri_touch_pack_parameters(&frame);
 asm volatile("fence iorw, iorw" ::: "memory");
 MMIO(LINE+0x88)=frame.enabled;
 asm volatile("fence iorw, iorw" ::: "memory");
}
static void service_console(){
 if((tri_live[2]&0x100u)&&tri_live[46]==0){queue_model(tri_live[2]&0xffu,ticks(0));tri_live[2]=0;}

 uint32_t now=ticks(0);
 if(console_poll_valid&&(uint32_t)(now-console_last_poll)<BSP_CLINT_HZ/2000u)return;
 console_last_poll=now;console_poll_valid=1;
 if(preview_capable){
  uint32_t requested=MMIO(LINE+0x84)&1u;
  if(requested!=view_seen){
   view_seen=requested;MMIO(LINE+0x70)=5;
   // A view transition supersedes a model-only latency trace. No mixed-mode
   // trace is used as evidence for switch-to-effect latency.
   tri_switch_trace[TS_ACTIVE]=0;
   asm volatile("fence iorw, iorw" ::: "memory");
  }
 }
 trace_poll(now);
 if(!tri_switch_trace[TS_ACTIVE]&&(tri_switch_trace[TS_FLAGS]&16u)&&!trace_ready_sent&&!console.count)
  trace_ready_sent=tri_console_trace_ready(&console,tri_switch_trace[3],tri_switch_trace[4],tri_switch_trace[TS_TARGET_EPOCH],tri_switch_trace[TS_FIRST_SOURCE]);
 if(trace_dump_word<64&&!tri_switch_trace[TS_ACTIVE]&&!console.count)
  tri_console_trace_word(&console,trace_dump_word,tri_switch_trace[trace_dump_word]),++trace_dump_word;
 // ABI v2: KEY1 and UART share tri_live[46]. Existing requests win; if both arrive in
 // this poll the key is sampled first. Never load parameters in this service.
 if(key.available&&!ai.pending){
  tri_console_status status=console_status();
  int model=tri_key_poll(&key,MMIO(LINE+0x6c),&console,&status);
  if(model!=TRI_CONSOLE_NO_REQUEST)queue_model((uint32_t)model,ticks(0));
 }
 // Bounded service; a disconnected or flooded UART cannot block video work.
 for(unsigned i=0;i<16&&uart_writeAvailability(BSP_UART_TERMINAL);++i){
  unsigned char byte;if(!tri_console_take_tx(&console,&byte))break;
  write_u32(byte,BSP_UART_TERMINAL+UART_DATA);
 }
 for(unsigned i=0;i<16&&tri_j7_uart_tx_space();++i){
  unsigned char byte;if(!tri_console_take_tx(&wifi_console,&byte))break;
  tri_j7_uart_write(byte);
 }
 for(unsigned i=0;i<8&&uart_readOccupancy(BSP_UART_TERMINAL);++i){
  unsigned char command=(unsigned char)read_u32(BSP_UART_TERMINAL+UART_DATA);
  uint32_t command_received=ticks(0);
   int ai_busy=!ai_ready||tri_live[46]!=0||control.state==TRI_CONTROL_SWITCHING||control.state==TRI_CONTROL_ERROR||(preview_capable&&(MMIO(LINE+0x84)&3u));
   int arc=tri_ai_receive(&ai,command,control.epoch,ai_busy,tri_live[6],ai_emit,0);
   if(arc>=2){queue_model((uint32_t)(arc-2),command_received);continue;}
   if(arc<0){char text[64];snprintf(text,sizeof(text),"CONFIG_ERR code=%d",arc);tri_console_message(&console,text);continue;}
   if(arc==1)continue;
   if(command=='n'){clean_status();continue;}
   if(command=='j'||command=='k'){
    if(ai.pending||control.state==TRI_CONTROL_SWITCHING||control.state==TRI_CONTROL_ERROR||tri_cleanup[17]){tri_console_message(&console,"CLEAN_ERR busy=1");continue;}
    tri_cleanup[17]=0x100u|(command=='j'?1u:0u);
    tri_console_message(&console,command=='j'?"CLEAN_ACK mode=1":"CLEAN_ACK mode=0");continue;
   }
   if(ai.pending&&(command=='0'||command=='1'||command=='2'||command=='p'||command=='e')){tri_console_message(&console,"ERR busy");continue;}
  if(preview_capable&&(command=='p'||command=='e')){
   uint32_t view=command=='p',toggle=(MMIO(LINE+0x6c)>>2)&1u;
   MMIO(LINE+4)=(MMIO(LINE+4)&~4u)|((view^toggle)<<2);
   continue;
  }
  if(preview_capable&&command=='v'){
   tri_preview_status s={MMIO(LINE+0x84),desired_model,control.model.model_id,MMIO(LINE+0x44),
    MMIO(LINE+0x28),MMIO(LINE+0x20),tri_live[63],tri_live[5],MMIO(LINE+0x24),
    MMIO(LINE+0x34),tri_live[3]|((MMIO(LINE+0x3c)&0x800u)?0x800u:0u)|MMIO(LINE+0x60),MMIO(LINE+0x70),MMIO(LINE+0x74),MMIO(LINE+0x78)};
   tri_console_preview(&console,&s);continue;
  }
  if(command=='t'){trace_dump_word=0;continue;}
  tri_console_status status=console_status();
  int model=tri_console_receive(&console,command,&status);
   if(command=='s'||command=='S'||command=='?'){
    struct tri_console_metrics m={MMIO(LINE+0x20),MMIO(LINE+0x24),MMIO(LINE+0x28),MMIO(LINE+0x2c),MMIO(LINE+0x4c),
     (uint32_t)((clint_getTime(BSP_CLINT)-telemetry_started)/BSP_CLINT_HZ),MMIO(LINE+0x30),MMIO(LINE+0x34),MMIO(LINE+0x38),MMIO(LINE+0x3c),MMIO(LINE+0x40),MMIO(LINE+0x44),MMIO(LINE+0x48),(MMIO(LINE+0x84)>>1)&1u};
    tri_console_metrics(&console,&m);tri_ai_status(&ai,0,ai_emit,0);tri_ai_status(&ai,2,ai_emit,0);
   }
  if(model!=TRI_CONSOLE_NO_REQUEST)queue_model((uint32_t)model,command_received);
  }
 for(unsigned i=0;i<8;++i){
  u8 byte;if(!tri_j7_uart_read(&byte))break;
  tri_touch_frame frame;
  enum tri_touch_rx_status rx=tri_touch_feed(&j7_touch_parser,byte,ticks(0),BSP_CLINT_HZ/10u,&frame);
  if(rx==TRI_TOUCH_FRAME){apply_touch_frame(frame);continue;}
  if(rx!=TRI_TOUCH_PASSTHROUGH||
     (byte!='h'&&byte!='H'&&byte!='s'&&byte!='S'&&byte!='?'))continue;
  tri_console_status status=console_status();
  (void)tri_console_receive(&wifi_console,byte,&status);
  if(byte=='s'||byte=='S'||byte=='?'){
   struct tri_console_metrics metrics={MMIO(LINE+0x20),MMIO(LINE+0x24),MMIO(LINE+0x28),MMIO(LINE+0x2c),MMIO(LINE+0x4c),
    (uint32_t)((clint_getTime(BSP_CLINT)-telemetry_started)/BSP_CLINT_HZ),MMIO(LINE+0x30),MMIO(LINE+0x34),MMIO(LINE+0x38),MMIO(LINE+0x3c),MMIO(LINE+0x40),MMIO(LINE+0x44),MMIO(LINE+0x48),(MMIO(LINE+0x84)>>1)&1u};
   tri_console_metrics(&wifi_console,&metrics);tri_ai_status(&ai,0,wifi_ai_emit,0);tri_ai_status(&ai,2,wifi_ai_emit,0);
  }
 }
}
// The same backend runs in the native cache/protocol lifecycle test.
static uint32_t ai_read(void*,uint32_t address){return MMIO(address);}
static int ai_write(void*,uint32_t address,uint32_t value){MMIO(address)=value;return 0;}
static int ai_store(void*,uint32_t address,const uint8_t*data,unsigned n){return ddr_write(0,address,data,n);}
static void ai_sync(void*){flush();}
static tri_ai_io ai_io={0,ai_read,ai_write,ai_store,ai_sync};
static int ai_apply(void*,unsigned model,const uint8_t*data,unsigned n){
 if(control.state!=TRI_CONTROL_IDLE)return -1;
 return tri_ai_apply_tables(&ai_io,model,data,n);
}
static int prepare_camera(){
 sensor_bus_configure(&camera);int e=sensor_check_id(&camera);if(e)return e;
 for(unsigned i=0;i<LINE15_SENSOR_RECIPE_COUNT;i++){
  // Keep streaming stopped until input storage and CPU are both ready.
  if(line15_sensor_recipe[i].address==0x0100&&line15_sensor_recipe[i].value==1)continue;
  e=sensor_write_reg(&camera,line15_sensor_recipe[i].address,line15_sensor_recipe[i].value);if(e)return e;
 }
 uint8_t hi,lo,hdr;
 if((e=sensor_read_reg(&camera,0x3281,&hdr))||(e=sensor_read_reg(&camera,0x320e,&hi))||
    (e=sensor_read_reg(&camera,0x320f,&lo)))return e;
 if((hdr&1)||((((unsigned)hi&127)<<8)|lo)!=1500)return -8;
 // Restore the actual independent A2 launcher's sensor profile. The sensor
 // and frontend are shared by all three models; this is not per-model tuning.
 // BLC subtraction and calibrated_tone from that project are absent in v83
 // hardware. These firmware values alone do not restore the full old ISP.
 const uint16_t profile_reg[5]={0x3e00,0x3e01,0x3e02,0x3e08,0x3e09};
 const uint8_t profile_value[5]={0,0x8f,0xc0,0x81,0x2a};
 for(unsigned i=0;i<5;i++){
  uint8_t actual=0;
  if((e=sensor_write_reg(&camera,profile_reg[i],profile_value[i]))||
     (e=sensor_read_reg(&camera,profile_reg[i],&actual)))return e;
  if(actual!=profile_value[i])return -9;
  tri_live[61+i/4]=(tri_live[61+i/4]&~(255u<<((i%4)*8)))|((uint32_t)actual<<((i%4)*8));
 }
 return 0;
}
static void snapshot(){
 const uint8_t offsets[]={0x20,0x24,0x28,0x2c,0x30,0x34,0x38,0x3c,0x4c,0x44,0x48,0x40,0x50,0x54,0x58};
 for(unsigned i=0;i<15;i++)tri_live[16+i]=MMIO(LINE+offsets[i]);
 tri_live[14]=control.model.style_id;tri_live[15]=control.epoch;
 ++tri_live[31];
 for(unsigned i=0;i<6;i++)tri_live[40+i]=MMIO(LINE+0x100+i*4);
}
static void release_target_input(uint32_t model,bool preview=false){
 // Caller still owns the original held+drained/mailbox-IDLE safe window.
 // Capture writes source/core banks only; inference remains unsubmitted until
 // the fixed model bank has passed its complete copy and reread CRC.
 if(model>TRI_MODEL_A2||(MMIO(LINE+0x70)&3u)!=3u||MMIO(JOB+4)!=0)fail(0xe3000103u);
 uint32_t profile=preview||model==TRI_MODEL_A2,generation=MMIO(LINE+0x78);
 if(generation==0xffffffffu)fail(0xe3000104u);
 MMIO(LINE+0x74)=profile|(preview?2u:0u);asm volatile("fence iorw, iorw" ::: "memory");
 if(MMIO(LINE+0x74)!=profile||MMIO(LINE+0x78)!=generation+1u||((MMIO(LINE+0x84)>>1)&1u)!=(uint32_t)preview||(MMIO(LINE+0x3c)&0x800u))fail(0xe3000105u);
 tri_switch_trace[21]=profile;tri_switch_trace[22]=generation+1u;
 tri_trace_mark(TS_PREP_BEGIN);
 MMIO(LINE+0x70)=0;asm volatile("fence iorw, iorw" ::: "memory");
}
int main(){
#ifdef TRI_LIVE_INK
 const uint32_t default_model=TRI_MODEL_INK;
#else
 const uint32_t default_model=TRI_MODEL_GRID80;
#endif
 bsp_init();csr_write(mie,0);csr_clear(mstatus,MSTATUS_MIE);csr_write(mtvec,trap_entry);trace_calibrate();
 desired_model=default_model;
 tri_console_init(&console);tri_console_init(&wifi_console);
 tri_touch_parser_reset(&j7_touch_parser);tri_j7_uart_init();
 telemetry_started=clint_getTime(BSP_CLINT);
 MMIO(LINE+4)=0;MMIO(LINE+0x0c)=0;tri_live[1]=1;
 if(MMIO(LINE)!=0x4c363316||MMIO(LINE+0x7c)!=0x49535033u||MMIO(JOB)!=0x494e4b4a||tri_accel_probe(accel))fail(0xe3000001);
 int flash_rc=prepare_flash();if(flash_rc){tri_flash_live[2]=(uint32_t)flash_rc;fail(0xef100000u|((uint32_t)-flash_rc&0xffffu));}
 if(tri_control_init(&control,accel,control_clock,&model_catalog,BSP_CLINT_HZ)!=TRI_CONTROL_OK||
    (load_begin=ticks(0),load_active=1,
     tri_cache_boot(&prepared_cache,&model_catalog,model_flash,model_ddr,{0,cache_sync,cache_now}))!=TRI_MODEL_OK||
    (load_active=0,select_model(default_model))!=TRI_CONTROL_OK)fail(0xe5000001);
 if((MMIO(TRI_ACCEL_BASE+0x3c)&0x30000u)!=0x30000u)fail(0xe3000074u);
 unsigned interrupted_packet=ai.receiving;
 const uint8_t*default_a2=(const uint8_t*)(uintptr_t)(TRI_CACHE_BASE+2u*TRI_CACHE_STRIDE+0x40000u);
 tri_ai_init(&ai,default_a2+9632,default_a2+0x1310);
 if(interrupted_packet){ai.receiving=1;ai.discard=1;}
 ai_ready=true;if(tri_ai_activate(&ai,default_model,control.epoch,1,ai_apply,0,ai_emit,0))fail(0xe3000075u);
 tri_live[59]=MMIO(TRI_ACCEL_BASE+0x3c);flush();tri_live[14]=control.model.style_id;tri_live[15]=control.epoch;
 tri_live[1]=2;flush();int e=prepare_camera();if(e)fail(0xe6000000|((uint32_t)-e&0xffff));
 MMIO(LINE+0x10)=400;MMIO(LINE+0x14)=505;
 if(MMIO(LINE+0x10)!=400||MMIO(LINE+0x14)!=505)fail(0xe600000au);
 plic_set_threshold(BSP_PLIC,BSP_PLIC_CPU_0,0);
 plic_set_priority(BSP_PLIC,SYSTEM_PLIC_USER_INTERRUPT_B_INTERRUPT,1);
 plic_set_enable(BSP_PLIC,BSP_PLIC_CPU_0,SYSTEM_PLIC_USER_INTERRUPT_B_INTERRUPT,1);
 csr_set(mie,0x800);csr_set(mstatus,MSTATUS_MIE);
 if(MMIO(LINE+0x7c)!=0x49535033u)fail(0xe3000089u);
 MMIO(LINE+0x70)=1;MMIO(LINE+0x74)=control.model.model_id==TRI_MODEL_A2;
 MMIO(LINE+0x70)=0;
 MMIO(LINE+4)=9; // armed + run, preserve every admitted source frame
 if((e=sensor_write_reg(&camera,0x0100,1)))fail(0xe6000000|((uint32_t)-e&0xffff));
 tri_live[1]=3;flush();uint32_t last_progress=ticks(0);
 tri_console_ready(&console,control.model.model_id,control.epoch);
 tri_console_ready(&wifi_console,control.model.model_id,control.epoch);
 // Frozen bitstreams return zero at 0x68: retain their legacy KEY1 behavior.
 uint32_t key_identity=MMIO(LINE+0x68);
 if(key_identity==TRI_KEY_ID){MMIO(LINE+0x6c)=1;asm volatile("fence iorw, iorw" ::: "memory");}
 tri_key_init(&key,key_identity,key_identity==TRI_KEY_ID?MMIO(LINE+0x6c):0);
 tri_console_key_capability(&console,key.available);
 tri_console_key_capability(&wifi_console,key.available);
 preview_capable=true;view_seen=MMIO(LINE+0x84)&1u;
 uint32_t preview_last_display=MMIO(LINE+0x28);
 for(;;){
  service_console();
  snapshot();if(MMIO(LINE+0x3c)&0x800)fail(0xe7000001);
  uint32_t mailbox_state=MMIO(JOB+4);
  uint32_t request=tri_live[46];
  uint32_t view=MMIO(LINE+0x84),want_preview=view&1u,active_preview=(view>>1)&1u;
   // A physical long-press may arrive after ACK, independently of UART gates.
   // It cancels an uninstalled config; never leave pending stuck in preview.
   if(ai.pending&&(want_preview||active_preview)){tri_ai_cancel(&ai,ai_emit,0);tri_live[46]=0;}
  // Opposite gestures may coalesce before a mode commit. If the final request
  // equals the active contract, resume its allocations instead of leaving a
  // canceled transition's hold asserted indefinitely.
  if(want_preview==active_preview&&!(request&0x100u)&&(MMIO(LINE+0x70)&1u))MMIO(LINE+0x70)=0;
  if(want_preview!=active_preview){
   MMIO(LINE+0x70)=5;
   if(control.state==TRI_CONTROL_IDLE&&mailbox_state==0&&(MMIO(LINE+0x70)&2u)){
    release_target_input(desired_model,want_preview!=0);
    if(!want_preview&&control.model.model_id!=desired_model){
     int rc=select_model(desired_model);
     if(rc!=TRI_CONTROL_OK)fail(0xe8000000|((uint32_t)-rc&0xffff));
     tri_console_deployed(&console,desired_model,control.epoch);
     tri_console_deployed(&wifi_console,desired_model,control.epoch);
    }
    view_seen=want_preview;tri_live[46]=0;tri_live[1]=want_preview?6u:3u;
    last_progress=ticks(0);preview_last_display=MMIO(LINE+0x28);
   }
   if((uint32_t)(ticks(0)-last_progress)>3*BSP_CLINT_HZ)fail(0xe7000102u);
   continue;
  }
  if(active_preview){
   tri_live[46]=0;tri_live[1]=6;
   uint32_t displayed=MMIO(LINE+0x28);
   if(displayed!=preview_last_display){preview_last_display=displayed;last_progress=ticks(0);}
   if((uint32_t)(ticks(0)-last_progress)>3*BSP_CLINT_HZ)fail(0xe7000103u);
   continue;
  }
  // ISP2 holds allocations and discards only unstarted old frames.
  if(request&0x100u)MMIO(LINE+0x70)=5;
  if((request&0x100u)&&control.state==TRI_CONTROL_IDLE&&mailbox_state==0&&(MMIO(LINE+0x70)&2u)){
   uint32_t requested_model=request&0xffu;
   tri_trace_mark(TS_WINDOW);
   if(TRI_SWITCH_INPUT_OVERLAP)release_target_input(requested_model);
   tri_trace_mark(TS_SELECT_BEGIN);
   int switch_result=select_model(requested_model);
   tri_trace_mark(TS_SELECT_END);
   tri_live[47]=request;tri_live[48]=(uint32_t)switch_result;
   if(switch_result!=TRI_CONTROL_OK){
    tri_console_switch_error(&console,requested_model,switch_result);
    tri_console_switch_error(&wifi_console,requested_model,switch_result);
   }
   if(switch_result==TRI_CONTROL_UNSUPPORTED){tri_live[3]=0xe8000002;tri_live[46]=0;}
   else if(switch_result!=TRI_CONTROL_OK)fail(0xe8000000|((uint32_t)-switch_result&0xffff));
   else {tri_live[46]=0;tri_live[1]=3;tri_live[14]=control.model.style_id;tri_live[15]=control.epoch;flush();
    tri_switch_trace[59]=control.epoch;tri_trace_mark(TS_DEPLOYED);tri_switch_trace[TS_FLAGS]|=2u;
    tri_console_deployed(&console,requested_model,control.epoch);
    tri_console_deployed(&wifi_console,requested_model,control.epoch);last_progress=ticks(0);}
   if(switch_result==TRI_CONTROL_OK&&!TRI_SWITCH_INPUT_OVERLAP)release_target_input(requested_model);
   mailbox_state=MMIO(JOB+4);
  }
  // A long press can arrive during synchronous cache installation. Never
  // launch a hidden job after a newly requested preview or changed model.
  if(MMIO(LINE+0x84)&1u)continue;
  if((request&0x100u)||mailbox_state!=1){
   if((uint32_t)(ticks(0)-last_progress)>3*BSP_CLINT_HZ)fail(0xe7000002);
   flush();continue;
  }
  uint32_t id=MMIO(JOB+8),original=MMIO(JOB+12),result=MMIO(JOB+16),input=MMIO(JOB+0x24);
  if(original<0x01000000||original>0x01600000||((original-0x01000000)%0x200000)||
     input!=0x02000000+((original-0x01000000)>>1)||result<0x02800000||result>0x02c00000||
     ((result-0x02800000)%0x200000))fail(0xe3000003);
  if(tri_switch_trace[TS_ACTIVE]&&control.epoch==tri_switch_trace[TS_TARGET_EPOCH]&&!(tri_switch_trace[TS_FLAGS]&32u)){
   tri_switch_trace[43]=ticks(0);tri_switch_trace[TS_FLAGS]|=32u;
  }
  uint32_t isp_p=MMIO(JOB+0x28),isp_g=MMIO(JOB+0x2c);
  if(isp_p!=(control.model.model_id==TRI_MODEL_A2)||isp_g!=MMIO(LINE+0x78))fail(0xe300008au);
  MMIO(JOB+0x30)=id;MMIO(JOB+0x34)=isp_p;MMIO(JOB+0x38)=isp_g;
  asm volatile("fence iorw, iorw" ::: "memory");
  MMIO(JOB+4)=1;if(MMIO(JOB+4)!=2||MMIO(JOB+0x3c))fail(0xe300008bu);control.job.input=control.model.input_original?original:input;control.job.result=result;
  tri_live[1]=4;tri_live[6]=id;tri_live[7]=original;tri_live[8]=control.job.input;tri_live[9]=result;tri_live[15]=control.epoch;
  uint32_t start=ticks(0);
  completion_result=TRI_ACCEL_NOT_DONE;
  uint32_t saved_interrupts=csr_read(mstatus);csr_clear(mstatus,MSTATUS_MIE);
  uint32_t submit_begin=ticks(0);
  if(control.model.model_id==TRI_MODEL_A2&&tri_abi3_frame_destination(result))fail(0xea200001u);
  flush();
  if(tri_switch_trace[TS_ACTIVE]&&control.epoch==tri_switch_trace[TS_TARGET_EPOCH]&&!(tri_switch_trace[54]&(1u<<TS_FIRST_START))){
   tri_switch_trace[TS_FIRST_SOURCE]=id;tri_trace_mark(TS_FIRST_START);
  }
  int start_result=tri_control_start(&control,id,control.job.input,result);
  tri_stage1[3]=ticks(0)-submit_begin;
  if(saved_interrupts&MSTATUS_MIE)csr_set(mstatus,MSTATUS_MIE);
  if(start_result!=TRI_CONTROL_OK)fail(0xe3000004);
  ++tri_live[63];
  // IRQ stays enabled. Spin on the cached volatile completion word; bound
  // peripheral/clock polling instead of issuing several MMIO reads per spin.
  // This is a software polling divider, not a time base or a WFI dependency.
  uint32_t wait_begin=ticks(0),wait_polls=0;
  while(completion_result==TRI_ACCEL_NOT_DONE){
   if((++wait_polls&1023u)!=0)continue;
   service_console();
   // Completion may arrive while the console is serviced: recheck before timeout.
   if(completion_result==TRI_ACCEL_NOT_DONE&&
      (tri_control_expired(&control)||(uint32_t)(ticks(0)-start)>BSP_CLINT_HZ))fail(0xe3000005);
  }
  tri_stage1[4]=ticks(0)-wait_begin;
  uint32_t collect_begin=ticks(0);flush();
  if(completion_result)fail(0xe4000000|completion.error);
  if(control.state!=TRI_CONTROL_COMPLETE_HELD)fail(0xe4000100u);
  if(control.model.model_id==TRI_MODEL_A2&&
     (completion.read_bytes==0u||completion.write_bytes<921600u))fail(0xea200004u);
  tri_stage1[5]=ticks(0)-collect_begin;
  tri_live[10]=completion.cycles;tri_live[11]=completion.read_bytes;tri_live[12]=completion.write_bytes;
  tri_live[49]=6;tri_live[50]=1;tri_live[51]=0;tri_live[52]=completion.cycles;
  tri_live[53]=tri_stage1[3];tri_live[54]=tri_stage1[5];tri_live[55]=0;
  tri_live[58]=ticks(0)-start;
  // CPU postprocessing must pass the same complete ticket/ISP generation gate
  // BEFORE its first result write, while both buffers remain mailbox-leased.
  if(control.state!=TRI_CONTROL_COMPLETE_HELD||completion.source_id!=id||
     completion.style_id!=control.model.style_id||completion.epoch!=control.epoch)fail(0xea200002u);
  if(MMIO(JOB+8)!=id||MMIO(JOB+12)!=original||MMIO(JOB+16)!=result||
     MMIO(JOB+0x28)!=isp_p||MMIO(JOB+0x2c)!=isp_g||MMIO(LINE+0x78)!=isp_g||MMIO(JOB+0x3c))fail(0xe300008cu);
  if(tri_cleanup[17]&0x100u){tri_cleanup[2]=tri_cleanup[17]&1u;tri_cleanup[17]=0;}
  if(control.model.model_id==TRI_MODEL_A2){
   const uint32_t clean_begin=ticks(0),mode=tri_cleanup[2];
   const uint32_t index_base=control.job.scratch+30976u;
   const uint32_t cleared=mode?comic_local_clear_apply((volatile uint32_t*)(uintptr_t)result,
    (const volatile uint32_t*)(uintptr_t)(index_base+0x68000u),
    (const volatile uint32_t*)(uintptr_t)(index_base+0x48400u),
    (const volatile uint8_t*)(uintptr_t)(control.job.parameters+9632u)):0u;
   tri_cleanup[5]=ticks(0)-clean_begin;tri_cleanup[6]=BSP_CLINT_HZ;
   tri_cleanup[7]=cleared;tri_cleanup[8]=0u;
   tri_cleanup[9]=cleared;tri_cleanup[10]=cleared;
   tri_cleanup[11]=0u;tri_cleanup[12]=0u;
   tri_cleanup[13]=id;tri_cleanup[14]=control.epoch;++tri_cleanup[15];
   if(tri_cleanup[5]>tri_cleanup[16])tri_cleanup[16]=tri_cleanup[5];
   flush();
  }
  // Per-layer DDR traffic varies with cache scheduling; graph completion, error,
  // source/style/epoch tickets and full-frame byte floor remain mandatory.
  // Optional diagnostic hold: keep this frame and result owned for an exact
  // host dump. No frame may be published or released before the host resumes.
  // ABI v2: model requests=46, explicit hold=2 (value 1). R2 word32
  // remains a compatibility hold; either hold must be cleared by its owner.
  if(tri_live[2]==1u||tri_live[32]==1u){tri_live[1]=5;snapshot();flush();while(tri_live[2]==1u||tri_live[32]==1u){service_console();asm volatile("" ::: "memory");}}
  if(control.state!=TRI_CONTROL_COMPLETE_HELD||completion.source_id!=id||
     completion.style_id!=control.model.style_id||completion.epoch!=control.epoch)fail(0xea200002u);
  if(MMIO(JOB+8)!=id||MMIO(JOB+0x28)!=isp_p||MMIO(JOB+0x2c)!=isp_g||MMIO(LINE+0x78)!=isp_g||MMIO(JOB+0x3c))fail(0xe300008cu);
  uint32_t publish_begin=ticks(0);
  MMIO(JOB+0x20)=0;asm volatile("fence iorw, iorw" ::: "memory");MMIO(JOB+4)=2;
  // The mailbox now owns this matching result. Report exactly one published
  // frame for the active configuration; this is not an HDMI display ACK.
  tri_ai_published(&ai,control.model.model_id,completion.epoch,completion.source_id,ai_emit,0);
  if(tri_switch_trace[TS_ACTIVE]&&id==tri_switch_trace[TS_FIRST_SOURCE]&&control.epoch==tri_switch_trace[TS_TARGET_EPOCH]&&!(tri_switch_trace[TS_FLAGS]&8u)){
   tri_trace_mark(TS_FIRST_PUBLISH);tri_switch_trace[TS_FLAGS]|=8u;
  }
  /* Both source and result remain leased until mailbox publication. */
  if(control.model.model_id==TRI_MODEL_A2)++tri_live[60];
  control.state=TRI_CONTROL_IDLE;
  tri_stage1[6]=ticks(0)-publish_begin;
  tri_stage1[7]=tri_stage1[3]+tri_stage1[5]+tri_stage1[6];
  tri_stage1[8]=wait_polls;
  tri_stage1[9]=completion.source_id;tri_stage1[10]=completion.style_id;tri_stage1[11]=completion.epoch;
  tri_stage1[12]++;
  ++tri_live[5];tri_live[13]=ticks(0)-start;tri_live[1]=3;last_progress=ticks(0);snapshot();flush();
 }
}
