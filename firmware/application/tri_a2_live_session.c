#include "tri_a2_live_session.h"
#include <string.h>

static uint32_t now(struct tri_a2_live_session *s){return s->control->clock.now(s->control->clock.context);}
static int fault(struct tri_a2_live_session *s,int rc){
 s->control->state=TRI_CONTROL_ERROR;s->stage=TRI_A2_LIVE_ERROR;
 /* Keep ownership/quarantine, including an outstanding DMA, until platform recovery. */
 return rc;
}
int tri_a2_live_collect(struct tri_a2_live_session *s){
 int rc;
 if(!s||!s->active)return TRI_CONTROL_BAD_ARGUMENT;
 if(!s->awaiting){++s->spurious;return TRI_ACCEL_NOT_DONE;}
 rc=tri_accel_collect(s->control->accel,&s->expected,&s->completion);
 if(rc==TRI_ACCEL_NOT_DONE){++s->spurious;return rc;}
 s->graph_result=rc;s->awaiting=0;s->completed=s->generation;
 return rc;
}
static void descriptor(uint32_t *d,unsigned mode,uint32_t threshold){
 memset(d,0,256);d[0]=0x384f3756;d[1]=2;d[2]=mode;d[3]=8+mode;
 d[5]=mode?TRI_A2_CLOSED_OFFSET:TRI_A2_DILATED_OFFSET;d[6]=TRI_A2_PIXELS;
 d[8]=1;d[9]=480;d[10]=640;d[29]=2;d[30]=1;
 d[32]=mode?TRI_A2_DILATED_OFFSET:TRI_A2_MAG_OFFSET;
 d[33]=TRI_A2_PIXELS*(mode?1:4);d[34]=1;d[35]=480;d[36]=640;
 d[37]=mode?640:2560;d[48]=mode?0:threshold;
}
static int graph(struct tri_a2_live_session *s,uint32_t program,uint32_t operations){
 struct tri_control *c=s->control;int rc;uint32_t saved,start,polls=0;
 saved=s->platform.mask(s->platform.context);
 if(s->awaiting||(c->accel.read(c->accel.context,0x0c)&3u)||
    (c->accel.read(c->accel.context,0x24)&1u)||s->platform.drain(s->platform.context)){
  rc=fault(s,TRI_CONTROL_FAULT);s->platform.restore(s->platform.context,saved);return rc;
 }
 s->expected=c->job;s->expected.microcode=program;s->expected.operation_count=operations;
 s->graph_result=TRI_ACCEL_NOT_DONE;++s->generation;s->awaiting=1;
 start=now(s);rc=tri_accel_start(c->accel,&s->expected);
 if(rc){s->awaiting=0;fault(s,TRI_CONTROL_FAULT);}
 s->platform.restore(s->platform.context,saved);
 if(rc)return TRI_CONTROL_FAULT;
 while(s->graph_result==TRI_ACCEL_NOT_DONE){
  if((++polls&1023u)!=0)continue;
  s->platform.service(s->platform.context);
  if(s->graph_result==TRI_ACCEL_NOT_DONE&&(uint32_t)(now(s)-start)>=2u*100000000u)
   return fault(s,TRI_CONTROL_TIMEOUT);
 }
 if(s->graph_result||s->awaiting||s->completed!=s->generation)return fault(s,TRI_CONTROL_FAULT);
 /* Full cache maintenance before CPU reads DMA-written closed/fused. */
 s->platform.sync(s->platform.context);
 if(s->completion.read_bytes!=(operations==2?1536512u:38636752u)||
    s->completion.write_bytes!=(operations==2?614400u:16865280u))return fault(s,TRI_CONTROL_FAULT);
 return TRI_CONTROL_OK;
}
int tri_a2_live_run(struct tri_a2_live_session *s,struct tri_control *c,
 struct tri_a2_live_platform p,uint32_t source_id,uint32_t original,uint32_t result){
 uint8_t *arena;uint32_t start,t;int rc;struct tri_a2_prep_stats stats;
 if(!s||!c||!p.sync||!p.mask||!p.restore||!p.drain||!p.service||!c->clock.now||
    c->state!=TRI_CONTROL_IDLE||s->active||c->model.model_id!=TRI_MODEL_A2||!c->model.version||
    c->model.style_id!=2||c->model.postprocess!=0||c->model.input_original!=1||
    c->model.operation_count!=33||c->model.scratch_bytes!=TRI_A2_ARENA_BYTES||
    c->model.tensor_offset!=30976u||c->job.parameters!=0x03840000u||
    c->model.segments[3].length!=5120u||c->job.scratch!=0x04000000u||
    original<0x01000000u||original>0x01600000u||((original-0x01000000u)%0x200000u)||
    result<0x02800000u||result>0x02c00000u||((result-0x02800000u)%0x200000u))
  return TRI_CONTROL_BAD_ARGUMENT;
 if((c->accel.read(c->accel.context,0x3c)&0xffffu)!=0xffffu)return TRI_CONTROL_UNSUPPORTED;
 *s=(struct tri_a2_live_session){0};s->control=c;s->platform=p;s->active=1;
 s->source_id=source_id;s->epoch=c->epoch;s->original=original;s->result=result;
 c->job.input=original;c->job.result=result;c->job.source_id=source_id;c->job.epoch=c->epoch;
 c->state=TRI_CONTROL_RUNNING;s->stage=TRI_A2_LIVE_BEGIN;start=now(s);
 /* The claimed camera source becomes CPU-visible before PREP reads it. */
 p.sync(p.context);arena=(uint8_t*)(uintptr_t)c->job.scratch;t=now(s);
 rc=tri_a2_frame_prep_begin((const uint8_t*)(uintptr_t)original,TRI_A2_FRAME_BYTES,arena,TRI_A2_ARENA_BYTES,&stats);
 s->begin_ticks=now(s)-t;if(rc)return fault(s,TRI_CONTROL_FAULT);
 s->threshold=stats.threshold_square;s->nonzero=stats.nonzero_pixels;
 descriptor((uint32_t*)(uintptr_t)TRI_A2_LIVE_MORPH_ADDRESS,0,stats.threshold_square);
 descriptor((uint32_t*)(uintptr_t)(TRI_A2_LIVE_MORPH_ADDRESS+256u),1,0);
 p.sync(p.context);s->stage=TRI_A2_LIVE_MORPH;
 rc=graph(s,TRI_A2_LIVE_MORPH_ADDRESS,2);if(rc)return rc;s->morph_cycles=s->completion.cycles;
 s->stage=TRI_A2_LIVE_FINISH;t=now(s);
 rc=tri_a2_frame_prep_finish((const uint8_t*)(uintptr_t)original,TRI_A2_FRAME_BYTES,arena,TRI_A2_ARENA_BYTES);
 s->finish_ticks=now(s)-t;if(rc)return fault(s,TRI_CONTROL_FAULT);
 p.sync(p.context);s->stage=TRI_A2_LIVE_NETWORK;
 rc=graph(s,c->job.microcode,33);if(rc)return rc;s->network_cycles=s->completion.cycles;
 s->stage=TRI_A2_LIVE_RENDER;t=now(s);
 rc=tri_a2_frame_render((const uint8_t*)(uintptr_t)original,TRI_A2_FRAME_BYTES,
  (const uint8_t*)(uintptr_t)(c->job.parameters+TRI_A2_LIVE_PALETTE_OFFSET),192,
  arena,TRI_A2_ARENA_BYTES,(uint8_t*)(uintptr_t)result,TRI_A2_FRAME_BYTES);
 s->render_ticks=now(s)-t;if(rc)return fault(s,TRI_CONTROL_FAULT);
 /* Clean final RGBX before main may publish. No phase ever publishes itself. */
 p.sync(p.context);s->total_ticks=now(s)-start;s->stage=TRI_A2_LIVE_READY;
 return tri_a2_live_ready(s)?TRI_CONTROL_OK:fault(s,TRI_CONTROL_STALE);
}
int tri_a2_live_ready(const struct tri_a2_live_session *s){
 const struct tri_control *c;
 if(!s||!s->active||s->stage!=TRI_A2_LIVE_READY||s->awaiting||s->generation!=2||s->completed!=2)return 0;
 c=s->control;
 return c&&c->state==TRI_CONTROL_RUNNING&&c->model.model_id==2&&c->epoch==s->epoch&&
  c->job.source_id==s->source_id&&c->job.epoch==s->epoch&&c->job.input==s->original&&c->job.result==s->result;
}
int tri_a2_live_release(struct tri_a2_live_session *s){
 if(!tri_a2_live_ready(s))return TRI_CONTROL_BAD_ARGUMENT;
 s->control->state=TRI_CONTROL_IDLE;s->active=0;s->stage=TRI_A2_LIVE_IDLE;return TRI_CONTROL_OK;
}
