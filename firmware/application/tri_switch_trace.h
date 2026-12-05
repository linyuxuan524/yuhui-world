#ifndef TRI_SWITCH_TRACE_H
#define TRI_SWITCH_TRACE_H
#include <stdint.h>
#ifdef __cplusplus
extern "C" {
#endif
extern volatile uint32_t tri_switch_trace[64];
uint32_t tri_switch_now(void);
enum {
 TS_RECEIPT=6,TS_WINDOW=7,TS_SELECT_BEGIN=8,TS_SELECT_END=9,
 TS_DEPLOY_BEGIN=10,TS_DEPLOY_END=11,TS_FLASH_FIRST=12,TS_FLASH_LAST=13,
 TS_FLASH_TICKS=14,TS_FLASH_BYTES=15,TS_DDR_TICKS=16,TS_DDR_BYTES=17,
 TS_RAW_CRC_TICKS=18,TS_RAW_CRC_BYTES=19,TS_PREP_BEGIN=20,TS_PREP_END=21,
 TS_PREP_BUILD_END=22,TS_PREP_CRC_TICKS=23,TS_PREP_CRC_BYTES=24,
 TS_DEPLOYED=25,TS_FIRST_START=26,TS_FIRST_COMPLETE=27,TS_FIRST_PUBLISH=28,
 TS_DISPLAY_LO=29,TS_DISPLAY_HI=30,TS_FIRST_SOURCE=31,TS_TARGET_EPOCH=32,
 TS_FLAGS=33,TS_FIRST_STYLE=35,TS_ERROR=36,TS_REQUEST_STATE=37,
 TS_DISPLAY_FLAGS=38,TS_DISPLAY_ID=39,TS_POLL_PREV=40,TS_NESTED_REQUESTS=41,
 TS_COMPLETION_ERROR=42,TS_OLD_COMPLETE=46,TS_OLD_SOURCE=47,
 TS_OLD_STYLE=48,TS_OLD_EPOCH=49,TS_TIMER_MIN=50,TS_TIMER_MAX=51,
 TS_TIMER_SUM=52,TS_TIMER_SAMPLES=53,TS_ACTIVE=63
};
static inline uint32_t tri_trace_begin_span(void){
 return tri_switch_trace[TS_ACTIVE]?tri_switch_now():0;
}
static inline void tri_trace_record(unsigned index,uint32_t value){
 if(tri_switch_trace[TS_ACTIVE]){
  tri_switch_trace[index]=value;
  tri_switch_trace[54]|=1u<<index;
 }
}
static inline void tri_trace_mark(unsigned index){
 if(tri_switch_trace[TS_ACTIVE])tri_trace_record(index,tri_switch_now());
}
static inline void tri_trace_span(unsigned ticks,unsigned bytes,uint32_t begin,uint32_t n){
 if(tri_switch_trace[TS_ACTIVE]){
  tri_switch_trace[ticks]+=tri_switch_now()-begin;
  tri_switch_trace[bytes]+=n;
 }
}
#ifdef __cplusplus
}
#endif
#endif
