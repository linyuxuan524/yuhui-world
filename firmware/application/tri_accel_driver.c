#include "tri_accel_driver.h"
#include <stddef.h>

static int valid_io(struct tri_accel_io io) { return io.read!=NULL&&io.write!=NULL; }
int tri_accel_probe(struct tri_accel_io io) {
 if(!valid_io(io))return TRI_ACCEL_BAD_CONFIG;
 return io.read(io.context,0)==TRI_ACCEL_ID&&io.read(io.context,4)==3?
  TRI_ACCEL_OK:TRI_ACCEL_BAD_CONFIG;
}
int tri_accel_start(struct tri_accel_io io,const struct tri_accel_job *j) {
 uint32_t values[13];uint32_t status;unsigned i;
 if(!valid_io(io)||j==NULL||j->operation_count==0||j->operation_count>128||j->style_id>=3||j->postprocess>2)
  return TRI_ACCEL_BAD_CONFIG;
 values[0]=j->input;values[1]=j->scratch;values[2]=j->weights;values[3]=j->biases;
 values[4]=j->microcode;values[5]=j->parameters;values[6]=j->source_id;
 values[7]=j->style_id;values[8]=j->epoch;values[9]=j->operation_count;
 values[10]=j->result;values[11]=j->tensor_offset;values[12]=j->postprocess;
 for(i=0;i<6;i++)if(values[i]>=0x10000000u||(values[i]&15u)!=0)return TRI_ACCEL_BAD_CONFIG;
 if((j->microcode&255u)!=0||j->operation_count*256u>0x10000000u-j->microcode)
  return TRI_ACCEL_BAD_CONFIG;
 if(j->postprocess&&((j->result&15u)||(j->tensor_offset&15u)||j->result>0x0fed4000u||
    j->tensor_offset>0x10000000u-j->scratch||(j->postprocess==2?614400u:51200u)>0x10000000u-j->scratch-j->tensor_offset))
  return TRI_ACCEL_BAD_CONFIG;
 status=io.read(io.context,0x0c);
 if(status&2u)return TRI_ACCEL_FAULT;
 if(status&1u)return TRI_ACCEL_BUSY;
 /* Preserve an unconsumed completion instead of replacing its ticket. */
 if(io.read(io.context,0x24)&1u)return TRI_ACCEL_BUSY;
 for(i=0;i<13;i++)if(io.write(io.context,0x40u+4u*i,values[i]))return TRI_ACCEL_FAULT;
 if(io.write(io.context,0x20,1)||io.write(io.context,0x08,1))return TRI_ACCEL_FAULT;
 return TRI_ACCEL_OK;
}
int tri_accel_collect(struct tri_accel_io io,const struct tri_accel_job *j,
                      struct tri_accel_completion *c) {
 uint32_t status;
 if(!valid_io(io)||j==NULL||c==NULL)return TRI_ACCEL_BAD_CONFIG;
 if(!(io.read(io.context,0x24)&1u))return TRI_ACCEL_NOT_DONE;
 status=io.read(io.context,0x0c);
 if(status&1u)return TRI_ACCEL_NOT_DONE;
 c->source_id=io.read(io.context,0x2c);c->style_id=io.read(io.context,0x30);
 c->epoch=io.read(io.context,0x34);c->error=(status>>8)&255u;
 c->cycles=io.read(io.context,0x14);c->read_bytes=io.read(io.context,0x18);
 c->write_bytes=io.read(io.context,0x1c);
 if(c->source_id!=j->source_id||c->style_id!=j->style_id||c->epoch!=j->epoch)
  return TRI_ACCEL_STALE;
 if(io.write(io.context,0x24,1))return TRI_ACCEL_FAULT;
 return c->error?TRI_ACCEL_FAULT:TRI_ACCEL_OK;
}
