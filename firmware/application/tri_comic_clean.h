#ifndef TRI_COMIC_CLEAN_H
#define TRI_COMIC_CLEAN_H
#include <stdint.h>
#ifdef __cplusplus
extern "C" {
#endif
#define COMIC_CELLS 14400
#define COMIC_TRACE_FRAMES 16
struct comic_trace_frame {
 uint32_t source,epoch,mode,changed,pixels;
 uint8_t raw[COMIC_CELLS],clean[COMIC_CELLS],guide[COMIC_CELLS];
};
struct comic_clean_context {
 uint8_t current[COMIC_CELLS],spatial[COMIC_CELLS],accepted[COMIC_CELLS];
 uint8_t previous_raw[COMIC_CELLS],previous_guide[COMIC_CELLS];
 uint8_t guide[COMIC_CELLS],visited[COMIC_CELLS],dirty[COMIC_CELLS];
 uint32_t previous_rgb[COMIC_CELLS];
 uint16_t queue[COMIC_CELLS];
 uint8_t canonical[64];
 uint32_t palette_hash,epoch,last_source,last_mode,valid;
};
struct comic_clean_stats {uint32_t spatial_cells,temporal_cells,dirty_cells,written_pixels,reset,motion_cells;};
void comic_clean_reset(struct comic_clean_context *c);
/* Called only while the completed job owns both source and result. The original
 * graph index and source are immutable. Mode bit0=small components, bit1=temporal,
 * bit2=local diagonal RGB antialiasing (no spatial averaging of class IDs).
 * This does not add an FPGA operator, alter a class ID numerically, or claim to
 * restore details absent from the 120x120 categorical image. */
int comic_clean_apply(struct comic_clean_context *c,const uint32_t *source,uint32_t *result,
 const uint8_t *row128,const uint32_t *means,const uint8_t *palette,
 uint32_t source_id,uint32_t epoch,uint32_t mode,uint32_t corner,
 struct comic_clean_stats *stats,struct comic_trace_frame *trace);
#ifdef __cplusplus
}
#endif
#endif
