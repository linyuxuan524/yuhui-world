#include "tri_ai_backend.h"
#include "tri_ai.h"
#define ACC 0xf8110300u
#define PARAM 0x03940000u
int tri_ai_apply_tables(void*context,unsigned model,const uint8_t*data,unsigned n){
 struct tri_ai_io*io=(struct tri_ai_io*)context;unsigned i;int identity=1;
 if(!io||!io->read||!io->write||!io->store||!io->sync||model>2||n!=(model==0?256u:model==1?160u:196u))return -1;
 if((io->read(io->ctx,ACC+0x0c)&3u)||(io->read(io->ctx,ACC+0x24)&1u))return -1;
 if(model==2&&(io->read(io->ctx,PARAM+0x1300)!=0x38523756u||io->read(io->ctx,PARAM+0x1304)!=11u||io->read(io->ctx,PARAM+0x1308)!=20u))return -1;
 /* All schema/ownership checks above precede any side effect. */
 if(io->write(io->ctx,ACC+0x74,0)||io->write(io->ctx,ACC+0x7c,0))return -1;
 if(model==1){
  if(io->store(io->ctx,TRI_AI_GRID_ADDRESS,data,160))return -1;
  for(i=0;i<160;i++)if(data[i]!=i%80)identity=0;
  io->sync(io->ctx);if(io->write(io->ctx,ACC+0x74,identity?0:TRI_AI_GRID_ADDRESS))return -1;
 }else if(model==0){
  for(i=0;i<256;i++){if(data[i]!=i)identity=0;if(io->write(io->ctx,ACC+0x78,(i<<8)|data[i]))return -1;}
  if(io->write(io->ctx,ACC+0x7c,identity?0:1))return -1;
 }else if(io->store(io->ctx,PARAM+9632,data,192)||io->store(io->ctx,PARAM+0x1310,data+192,4))return -1;
 io->sync(io->ctx);
 if(io->read(io->ctx,ACC+0x74)!=(model==1&&!identity?TRI_AI_GRID_ADDRESS:0)||io->read(io->ctx,ACC+0x7c)!=(uint32_t)(model==0&&!identity))return -1;
 return 0;
}
