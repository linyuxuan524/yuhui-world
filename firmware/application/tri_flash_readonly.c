#include "tri_flash_readonly.h"
enum { DATA=0, BUFFER=4, CONFIG=8, IRQ=12, DIVIDER=32, SETUP=36,HOLD=40,DISABLE=44 };
static int valid(const tri_flash_ro *f){
 return f&&f->read32&&f->write32&&f->ticks&&f->timeout_ticks&&
  f->timeout_ticks<0x80000000u&&f->settle_ticks&&f->settle_ticks<f->timeout_ticks;
}
static int fail(tri_flash_ro *f,int code){f->poisoned=1;return code;}
static int expired(tri_flash_ro *f,uint32_t begin){
 return (uint32_t)(f->ticks(f->context)-begin)>=f->timeout_ticks;
}
static int command(tri_flash_ro *f,uint32_t v,uint32_t begin){
 for(;;){
  uint32_t n=f->read32(f->context,BUFFER)&0xffffu;
  if(n>256u)return fail(f,TRI_FLASH_FIFO);
  if(n){f->write32(f->context,DATA,v);return 0;}
  if(expired(f,begin))return fail(f,TRI_FLASH_TIMEOUT);
 }
}
static int receive(tri_flash_ro *f,uint8_t *dst,uint32_t begin){
 int rc=command(f,0x200u,begin);if(rc)return rc;
 for(;;){
  uint32_t n=f->read32(f->context,BUFFER)>>16;
  if(n>256u)return fail(f,TRI_FLASH_FIFO);
  if(n){uint32_t v=f->read32(f->context,DATA);
   /* This generated Sapphire uses bit31=EMPTY, despite the vendor header's
    * ambiguous SPI_RSP_VALID name. Check the actual generated RTL. */
   if(v&0x80000000u)return fail(f,TRI_FLASH_FIFO);
   *dst=(uint8_t)v;return 0;}
  if(expired(f,begin))return fail(f,TRI_FLASH_TIMEOUT);
 }
}
static int finish(tri_flash_ro *f,uint32_t begin){
 int rc=command(f,0x800u,begin);if(rc)return rc;
 for(;;){
  uint32_t v=f->read32(f->context,BUFFER);
  if((v&0xffffu)>256u||(v>>16)!=0)return fail(f,TRI_FLASH_FIFO);
  if((v&0xffffu)==256u)break;
  if(expired(f,begin))return fail(f,TRI_FLASH_TIMEOUT);
 }
 /* FIFO empty is not SPI idle: there are two pipeline command registers.
  * Last RX already completed, so only CS hold/disable remains. */
 uint32_t start=f->ticks(f->context);
 while((uint32_t)(f->ticks(f->context)-start)<f->settle_ticks)
  if(expired(f,begin))return fail(f,TRI_FLASH_TIMEOUT);
 return 0;
}
static int transfer(tri_flash_ro *f,const uint8_t *header,size_t h,void *data,size_t n){
 if(!valid(f)||!header||!h||(!data&&n))return TRI_FLASH_ARGUMENT;
 if(f->poisoned)return TRI_FLASH_POISONED;
 if((f->read32(f->context,BUFFER)>>16)!=0)return fail(f,TRI_FLASH_FIFO);
 uint32_t begin=f->ticks(f->context);int rc=command(f,0x880u,begin);if(rc)return rc;
 for(size_t i=0;i<h;i++){rc=command(f,0x100u|header[i],begin);if(rc)return rc;}
 for(size_t i=0;i<n;i++){rc=receive(f,(uint8_t*)data+i,begin);if(rc)return rc;}
 return finish(f,begin);
}
int tri_flash_ro_init(tri_flash_ro *f,uint32_t divider){
 /* Setup/hold/disable store divider+1 in 12-bit generated registers. */
 if(!valid(f)||divider>4094u)return TRI_FLASH_ARGUMENT;
 if(f->poisoned)return TRI_FLASH_POISONED;
 /* Settle must cover two CS pipeline stages, hold and disable clocks. */
 if(f->settle_ticks<2u*(divider+1u)+16u)return TRI_FLASH_ARGUMENT;
 if(f->read32(f->context,BUFFER)!=256u)return fail(f,TRI_FLASH_FIFO);
 f->write32(f->context,IRQ,0);f->write32(f->context,CONFIG,0);
 f->write32(f->context,DIVIDER,divider);f->write32(f->context,SETUP,divider+1u);
 f->write32(f->context,HOLD,divider+1u);f->write32(f->context,DISABLE,divider+1u);
 return finish(f,f->ticks(f->context));
}
int tri_flash_ro_identity(tri_flash_ro *f,uint8_t jedec[3],uint8_t status[3]){
 if(!jedec||!status)return TRI_FLASH_ARGUMENT;
 uint8_t cmd=0x9f;int rc=transfer(f,&cmd,1,jedec,3);if(rc)return rc;
 const uint8_t commands[3]={0x05,0x35,0x15};
 for(size_t i=0;i<3;i++){cmd=commands[i];rc=transfer(f,&cmd,1,status+i,1);if(rc)return rc;}
 return 0;
}
static int address_ok(tri_flash_ro *f,uint32_t address,const void *dst,size_t n,uint32_t limit){
 if(!valid(f)||!dst||!n||n>limit||address>=limit||n>limit-address)return 0;
 return 1;
}
int tri_flash_ro_sfdp(tri_flash_ro *f,uint32_t address,void *dst,size_t n){
 if(!address_ok(f,address,dst,n,0x1000000u))return TRI_FLASH_ARGUMENT;
 uint8_t h[5]={0x5a,(uint8_t)(address>>16),(uint8_t)(address>>8),(uint8_t)address,0};
 return transfer(f,h,5,dst,n);
}
int tri_flash_ro_read(tri_flash_ro *f,uint32_t address,void *dst,size_t n){
 uint32_t limit=(f&&f->capacity_bytes)?f->capacity_bytes:0x1000000u;
 if(limit>0x1000000u||!address_ok(f,address,dst,n,limit))return TRI_FLASH_ARGUMENT;
 uint8_t h[4]={0x03,(uint8_t)(address>>16),(uint8_t)(address>>8),(uint8_t)address};
 return transfer(f,h,4,dst,n);
}
