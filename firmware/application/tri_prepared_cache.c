#include "tri_prepared_cache.h"
#include "tri_abi3_deploy.h"
#include "abi3_recipe.h"
#include <string.h>
static const uint32_t active[4]={TRI_ABI3_WEIGHTS,TRI_ABI3_BIASES,TRI_ABI3_PROGRAM,TRI_ABI3_PARAMETERS};
static const uint32_t limit[4]={0x20000u,0x10000u,0x10000u,0xc0000u};
/* Same IEEE CRC32 polynomial as the original bitwise checker; one table
 * lookup per byte. Table is metadata, never a model array or precision change. */
static uint32_t crc_table[256];
static uint32_t crc_ready;
uint32_t tri_cache_crc32(const void *data,uint32_t n){
 const volatile unsigned char *p=(const volatile unsigned char *)data;
 uint32_t crc=0xffffffffu,i,b;
 if(!crc_ready){
  for(i=0;i<256;i++){uint32_t x=i;for(b=0;b<8;b++)x=(x>>1)^(0xedb88320u&(0u-(x&1u)));crc_table[i]=x;}
  crc_ready=1;
 }
 for(i=0;i<n;i++)crc=crc_table[(crc^p[i])&255u]^(crc>>8);
 return ~crc;
}
static uint32_t now(struct tri_prepared_cache *c){return c->platform.now(c->platform.context);}
static void sync_mem(struct tri_prepared_cache *c){c->platform.sync(c->platform.context);}
static uint32_t cache_addr(uint32_t model,uint32_t segment){return TRI_CACHE_BASE+model*TRI_CACHE_STRIDE+(active[segment]-active[0]);}
static int copy_words(struct tri_prepared_cache *c,uint32_t dst,uint32_t src,uint32_t n){
 uint32_t buffer[32];
 if((dst|src|n)&3u)return TRI_MODEL_RANGE;
 while(n){
  uint32_t bytes=n>sizeof(buffer)?sizeof(buffer):n,i;
  const volatile uint32_t *p=(const volatile uint32_t *)(uintptr_t)src;
  for(i=0;i<bytes/4;i++)buffer[i]=p[i];
  if(c->ddr.write(c->ddr.context,dst,buffer,bytes))return TRI_MODEL_IO;
  dst+=bytes;src+=bytes;n-=bytes;
 }
 return 0;
}
static int descriptor_ok(const struct tri_prepared_cache *c,const struct tri_control *ctl,uint32_t model){
 const struct tri_cache_entry *e=&c->entry[model];
 const struct tri_model_descriptor *raw=tri_model_find(ctl->catalog,model);
 struct tri_model_descriptor expected;uint32_t i;
 if(!raw||!e->valid||e->descriptor_crc!=tri_cache_crc32(&e->model,sizeof(e->model)))return 0;
 expected=*raw;
 if(model==TRI_MODEL_A2)expected.operation_count=22;
 for(i=0;i<4;i++){
  expected.segments[i].ddr_address=active[i];
  if(model==TRI_MODEL_A2){expected.segments[i].length=abi3_lengths[i];expected.segments[i].crc32=abi3_crc[i];}
  if(!expected.segments[i].length||expected.segments[i].length>limit[i]||(expected.segments[i].length&3u))return 0;
 }
 return memcmp(&expected,&e->model,sizeof(expected))==0;
}
int tri_cache_boot(struct tri_prepared_cache *c,const struct tri_model_catalog *catalog,
 struct tri_model_flash flash,struct tri_model_ddr ddr,struct tri_cache_platform platform){
 uint32_t model,i;int rc;
 if(!c||!catalog||!flash.read||!ddr.write||!platform.sync||!platform.now)return TRI_MODEL_BAD_ARGUMENT;
 memset(c,0,sizeof(*c));c->ddr=ddr;c->platform=platform;
 for(model=0;model<3;model++){
  struct tri_model_descriptor m;
  rc=tri_model_deploy(catalog,model,flash,ddr,&m);
  if(!rc)rc=tri_abi3_prepare(&m,ddr);
  if(rc){c->poisoned=1;return rc;}
  sync_mem(c);
  for(i=0;i<4;i++){
   if(m.segments[i].ddr_address!=active[i]||!m.segments[i].length||m.segments[i].length>limit[i]||(m.segments[i].length&3u)){c->poisoned=1;return TRI_MODEL_RANGE;}
   rc=copy_words(c,cache_addr(model,i),active[i],m.segments[i].length);
   if(rc){c->poisoned=1;return rc;}
  }
  sync_mem(c);
  for(i=0;i<4;i++)if(tri_cache_crc32((const void *)(uintptr_t)cache_addr(model,i),m.segments[i].length)!=m.segments[i].crc32){c->poisoned=1;return TRI_MODEL_CRC;}
  c->entry[model].model=m;c->entry[model].descriptor_crc=tri_cache_crc32(&m,sizeof(m));c->entry[model].valid=1;
 }
 sync_mem(c);c->ready=1;return TRI_MODEL_OK;
}
int tri_cache_select(struct tri_prepared_cache *c,struct tri_control *ctl,uint32_t model){
 uint32_t i,t;int rc;struct tri_model_descriptor m;
 if(!c||!ctl)return TRI_CONTROL_BAD_ARGUMENT;
 if(ctl->state==TRI_CONTROL_ERROR||c->poisoned||!c->ready)return TRI_CONTROL_FAULT;
 if(ctl->state!=TRI_CONTROL_IDLE)return TRI_CONTROL_BUSY;
 if(ctl->accel.read(ctl->accel.context,0x0c)&2u)return TRI_CONTROL_FAULT;
 if((ctl->accel.read(ctl->accel.context,0x0c)&1u)||(ctl->accel.read(ctl->accel.context,0x24)&1u))return TRI_CONTROL_BUSY;
 if(model>=3)return TRI_CONTROL_UNSUPPORTED;
 if(model==TRI_MODEL_A2&&(ctl->accel.read(ctl->accel.context,0x3c)&0xffffu)!=0xffffu)return TRI_CONTROL_UNSUPPORTED;
 if(!descriptor_ok(c,ctl,model)){c->poisoned=1;ctl->state=TRI_CONTROL_ERROR;return TRI_CONTROL_FAULT;}
 m=c->entry[model].model;
 ctl->state=TRI_CONTROL_SWITCHING;
 c->source_check_ticks=c->copy_ticks=c->visibility_ticks=c->destination_check_ticks=c->bytes=0;
 t=now(c);sync_mem(c);
 /* Recheck the immutable template at EVERY switch. No unchecked early start. */
 for(i=0;i<4;i++)if(tri_cache_crc32((const void *)(uintptr_t)cache_addr(model,i),m.segments[i].length)!=m.segments[i].crc32)goto fail;
 c->source_check_ticks=now(c)-t;t=now(c);
 for(i=0;i<4;i++){
  rc=copy_words(c,active[i],cache_addr(model,i),m.segments[i].length);
  if(rc)goto fail;
  c->bytes+=m.segments[i].length;
 }
 c->copy_ticks=now(c)-t;t=now(c);sync_mem(c);c->visibility_ticks=now(c)-t;t=now(c);
 /* Flush/invalidate precedes destination reread, not just cached verification. */
 for(i=0;i<4;i++)if(tri_cache_crc32((const void *)(uintptr_t)active[i],m.segments[i].length)!=m.segments[i].crc32)goto fail;
 c->destination_check_ticks=now(c)-t;
 ctl->model=m;ctl->job.weights=active[0];ctl->job.biases=active[1];ctl->job.microcode=active[2];ctl->job.parameters=active[3];
 ctl->job.scratch=0x04000000u;ctl->job.operation_count=m.operation_count;ctl->job.style_id=m.style_id;
 ctl->job.tensor_offset=m.tensor_offset;ctl->job.postprocess=m.postprocess;
 ++ctl->epoch;ctl->state=TRI_CONTROL_IDLE;return TRI_CONTROL_OK;
fail:
 c->poisoned=1;ctl->state=TRI_CONTROL_ERROR;return TRI_CONTROL_FAULT;
}
