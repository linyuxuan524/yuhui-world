#ifndef TRI_A2_FRAME_PHASES_H
#define TRI_A2_FRAME_PHASES_H
#include "tri_a2_frame_math.h"
#ifdef __cplusplus
extern "C" {
#endif
enum {TRI_A2_PHASE_BAD_BINARY=-5};
/* Math-only. Immutable same source and arena across both calls. Begin writes
 * gray/mag/hist and required stats, never candidate/input/dilated/closed.
 * Caller cleans mag/descriptor, runs both HW ops and invalidates closed.
 * Finish validates closed binary before any writes, then reuses the first
 * 10240 bytes of dead histogram storage for vertical sums and writes input/candidate.
 * No ownership, fences, interrupts or publish is performed by these helpers.
 * Compile this prototype .c alone instead of also linking original math.c;
 * the independent copy includes the unchanged full CPU PREP/RENDER API. */
int tri_a2_frame_prep_begin(const uint8_t*,size_t,uint8_t*,size_t,struct tri_a2_prep_stats*);
int tri_a2_frame_prep_finish(const uint8_t*,size_t,uint8_t*,size_t);
#ifdef __cplusplus
}
#endif
#endif
