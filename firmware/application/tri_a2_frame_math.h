#ifndef TRI_A2_FRAME_MATH_H
#define TRI_A2_FRAME_MATH_H
#include <stddef.h>
#include <stdint.h>
#ifdef __cplusplus
extern "C" {
#endif

/* Compute helpers only: no MMIO, camera ownership, cache maintenance or publish.
 * Caller owns one immutable 640x480 RGBX frame through PREP -> graph -> RENDER.
 * These offsets are tied to graph_lifetime_plan.json, not a new DDR partition. */
enum {
 TRI_A2_FRAME_BYTES=640*480*4, TRI_A2_ARENA_BYTES=2795776,
 TRI_A2_CANDIDATE_OFFSET=256, TRI_A2_ROW_BYTES=120*128,
 TRI_A2_INPUT_OFFSET=15616, TRI_A2_INPUT_BYTES=120*120*8*2,
 TRI_A2_FUSED_OFFSET=30976,
 TRI_A2_GRAY_OFFSET=246016, TRI_A2_MAG_OFFSET=553216,
 TRI_A2_HIST_OFFSET=1782016, TRI_A2_DILATED_OFFSET=1814784,
 TRI_A2_CLOSED_OFFSET=2121984, TRI_A2_PREP_END=2429184,
 TRI_A2_LUMA_OFFSET=65536, TRI_A2_MEAN_OFFSET=1294336,
 TRI_A2_COLOR_LUT_OFFSET=1351936, TRI_A2_COLOR_LUT_BYTES=33024, TRI_A2_RENDER_END=1384960,
 TRI_A2_PIXELS=640*480, TRI_A2_SMALL_PIXELS=120*120
};
enum tri_a2_math_result {
 TRI_A2_MATH_OK=0, TRI_A2_MATH_ARGUMENT=-1, TRI_A2_MATH_SPAN=-2,
 TRI_A2_MATH_ALIAS=-3, TRI_A2_MATH_CLASS=-4
};
struct tri_a2_prep_stats { uint32_t threshold_square,nonzero_pixels; };

/* Arena must be 16-byte aligned and disjoint from source. PREP leaves the
 * C8/A16 input and zero-padded ROW128 candidate at the offsets above. All large
 * temporaries live in the arena. stats, when supplied, must be a separate object.
 * On success graph DMA may reuse all PREP temporaries, but not either live input. */
int tri_a2_frame_prep(const uint8_t *source,size_t source_bytes,
                     uint8_t *arena,size_t arena_bytes,
                     struct tri_a2_prep_stats *stats);

/* Called only after successful graph completion and CPU cache invalidation.
 * Preserve fused_index at FUSED_OFFSET; other graph tensors are dead here.
 * Palette is 64 RGB8 triples, disjoint from arena and output. Destination is a
 * separate RGBX frame, X=0. Invalid active classes are rejected before writing.
 * Success means a completed CPU buffer; caller still owns cache clean/publish. */
int tri_a2_frame_render(const uint8_t *source,size_t source_bytes,
                       const uint8_t *palette,size_t palette_bytes,
                       uint8_t *arena,size_t arena_bytes,
                       uint8_t *destination,size_t destination_bytes);

/* Exact nonzero 90th percentile helper; 25-bit nonnegative Scharr mag^2 only.
 * Histogram needs 8192 U32 entries. Buffers are disjoint and aligned. Exposed to
 * support a later shared-HW/CPU split; not an arbitrary-domain selection API. */
uint32_t tri_a2_mag_threshold(const uint32_t *mag,uint32_t count,
                            uint32_t *hist,uint32_t *nonzero);
#ifdef __cplusplus
}
#endif
#endif
