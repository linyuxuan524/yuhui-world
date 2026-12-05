#ifndef TRI_A2_LIVE_SESSION_H
#define TRI_A2_LIVE_SESSION_H
#include "tri_control.h"
#include "tri_a2_frame_phases.h"
#ifdef __cplusplus
extern "C" {
#endif
enum tri_a2_live_stage {
 TRI_A2_LIVE_IDLE=0, TRI_A2_LIVE_BEGIN=1, TRI_A2_LIVE_MORPH=2,
 TRI_A2_LIVE_FINISH=3, TRI_A2_LIVE_NETWORK=4, TRI_A2_LIVE_RENDER=5,
 TRI_A2_LIVE_READY=6, TRI_A2_LIVE_ERROR=255
};
enum {TRI_A2_LIVE_MORPH_ADDRESS=0x03850000u, TRI_A2_LIVE_PALETTE_OFFSET=4928u};
struct tri_a2_live_platform {
 void *context;
 void (*sync)(void *);
 uint32_t (*mask)(void *);
 void (*restore)(void *,uint32_t);
 int (*drain)(void *);
 void (*service)(void *);
};
/* One camera claim owns the entire CPU -> graph -> CPU -> graph -> CPU chain.
 * The enclosing control stays RUNNING through READY and diagnostic hold.
 * Release only AFTER successful mailbox publication. No hidden reset/recovery. */
struct tri_a2_live_session {
 struct tri_control *control;
 struct tri_a2_live_platform platform;
 struct tri_accel_job expected;
 struct tri_accel_completion completion;
 volatile uint32_t active,stage,awaiting,generation,completed,spurious;
 volatile int graph_result;
 uint32_t source_id,epoch,original,result;
 uint32_t begin_ticks,finish_ticks,render_ticks,total_ticks;
 uint32_t morph_cycles,network_cycles,threshold,nonzero;
};
int tri_a2_live_collect(struct tri_a2_live_session *session);
int tri_a2_live_run(struct tri_a2_live_session *session,struct tri_control *control,
 struct tri_a2_live_platform platform,uint32_t source_id,uint32_t original,uint32_t result);
int tri_a2_live_ready(const struct tri_a2_live_session *session);
int tri_a2_live_release(struct tri_a2_live_session *session);
#ifdef __cplusplus
}
#endif
#endif
