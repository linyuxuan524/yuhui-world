#ifndef COMIC_LOCAL_CLEAR_H
#define COMIC_LOCAL_CLEAR_H
#include <stdint.h>
#ifdef __cplusplus
extern "C" {
#endif
/* Call only after the matching local-cut NPU job has completed and while its
 * output frame, scratch descriptors and mask arrays are exclusively owned.
 * Masks: 360 rows, 40 u32/row; per64 pixels Wlo,Whi,Slo,Shi.
 * Descriptors: 120x120, two40-bit fields in each128-bit beat; palette IDs in bits0..17.
 * Clears only unsupported dark islands. No image-wide RGB neighbourhood scan, temporal frame, allocation or blur. */
uint32_t comic_local_clear_apply(volatile uint32_t *frame,
 const volatile uint32_t *masks, const volatile uint32_t *descriptors,
 const volatile uint8_t *palette);
#ifdef __cplusplus
}
#endif
#endif
