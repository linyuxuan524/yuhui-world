#include "tri_abi3_deploy.h"
#include "abi3_recipe.h"
#include <stddef.h>

static const uint32_t raw_bases[4]={0x03800000u,0x03820000u,0x03830000u,0x03840000u};
static const uint32_t private_bases[4]={TRI_ABI3_WEIGHTS,TRI_ABI3_BIASES,TRI_ABI3_PROGRAM,TRI_ABI3_PARAMETERS};
static const uint32_t bank_bytes[4]={0x20000u,0x10000u,0x10000u,0xc0000u};

static int copy(struct tri_model_ddr io,uint32_t dst,uint32_t src,uint32_t count){
 unsigned char bytes[128];
 while(count){
  uint32_t n=count>sizeof(bytes)?sizeof(bytes):count,i;
  const volatile unsigned char *p=(const volatile unsigned char *)(uintptr_t)src;
  for(i=0;i<n;i++)bytes[i]=p[i];
  if(io.write(io.context,dst,bytes,n))return TRI_MODEL_IO;
  count-=n;src+=n;dst+=n;
 }
 return TRI_MODEL_OK;
}
int tri_abi3_prepare(struct tri_model_descriptor *m,struct tri_model_ddr io){
 uint32_t i;int rc;
 if(!m||!io.write||m->segment_count!=4)return TRI_MODEL_BAD_ARGUMENT;
 /* Originals live in separate staging banks and remain available for audit.
    No candidate pointer becomes active until every generated image passes. */
 for(i=0;i<4;i++)if(m->segments[i].ddr_address!=raw_bases[i])return TRI_MODEL_RANGE;
 if(m->model_id==TRI_MODEL_A2){
  for(i=0;i<sizeof(abi3_recipe)/sizeof(abi3_recipe[0]);i++){
   const struct abi3_copy *r=&abi3_recipe[i];
   if(r->dst_segment>=4||!r->length||r->dst_offset>abi3_lengths[r->dst_segment]||
      r->length>abi3_lengths[r->dst_segment]-r->dst_offset)return TRI_MODEL_RANGE;
   if(r->src_segment==0xffffffffu){
    unsigned char bytes[4];uint32_t j;
    if(r->length>4)return TRI_MODEL_RANGE;
    for(j=0;j<r->length;j++)bytes[j]=(unsigned char)(r->src_offset>>(8*j));
    rc=io.write(io.context,private_bases[r->dst_segment]+r->dst_offset,bytes,r->length);
   }else{
    if(r->src_segment>=4||r->src_offset>m->segments[r->src_segment].length||
       r->length>m->segments[r->src_segment].length-r->src_offset)return TRI_MODEL_RANGE;
    rc=copy(io,private_bases[r->dst_segment]+r->dst_offset,raw_bases[r->src_segment]+r->src_offset,r->length);
   }
   if(rc)return TRI_MODEL_IO;
  }
 }else{
  for(i=0;i<4;i++){
   if(m->segments[i].length>bank_bytes[i])return TRI_MODEL_RANGE;
   rc=copy(io,private_bases[i],raw_bases[i],m->segments[i].length);if(rc)return rc;
  }
 }
 for(i=0;i<4;i++){
  uint32_t n=m->model_id==TRI_MODEL_A2?abi3_lengths[i]:m->segments[i].length;
  uint32_t crc=m->model_id==TRI_MODEL_A2?abi3_crc[i]:m->segments[i].crc32;
  if(n>bank_bytes[i]||tri_model_crc32((const void *)(uintptr_t)private_bases[i],n)!=crc)return TRI_MODEL_CRC;
  m->segments[i].ddr_address=private_bases[i];m->segments[i].length=n;m->segments[i].crc32=crc;
 }
 if(m->model_id==TRI_MODEL_A2)m->operation_count=22;
 return TRI_MODEL_OK;
}
int tri_abi3_frame_destination(uint32_t result){
 volatile uint32_t *d=(volatile uint32_t *)(uintptr_t)(TRI_ABI3_PROGRAM+21u*256u);
 if(result<0x02800000u||result>0x02c00000u||((result-0x02800000u)%0x200000u)||
    d[0]!=0x384f3756u||d[2]!=21||d[3]!=15||d[4]!=0x51323032u)return TRI_MODEL_RANGE;
 d[5]=result;return TRI_MODEL_OK;
}
