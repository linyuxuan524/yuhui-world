#ifndef TRI_ACCEL_DRIVER_H
#define TRI_ACCEL_DRIVER_H
#include <stdint.h>
#ifdef __cplusplus
extern "C" {
#endif
#define TRI_ACCEL_BASE 0xf8110300u
#define TRI_ACCEL_ID 0x54524942u
enum tri_accel_result { TRI_ACCEL_OK=0, TRI_ACCEL_BUSY=-1, TRI_ACCEL_BAD_CONFIG=-2,
 TRI_ACCEL_FAULT=-3, TRI_ACCEL_STALE=-4, TRI_ACCEL_NOT_DONE=1 };
struct tri_accel_io {
 void *context;
 uint32_t (*read)(void *,uint32_t offset);
 int (*write)(void *,uint32_t offset,uint32_t value);
};
struct tri_accel_job {
 uint32_t input,scratch,weights,biases,microcode,parameters;
 uint32_t source_id,style_id,epoch,operation_count;
 /* postprocess=0: graph only; 1: Grid80 C8 tensor -> 640x480 RGBX;
  * 2: Ink 320x240 C8 head -> frozen LUT and nearest 2x RGBX. */
 uint32_t result,tensor_offset,postprocess;
};
struct tri_accel_completion {
 uint32_t source_id,style_id,epoch,error,cycles,read_bytes,write_bytes;
};
int tri_accel_probe(struct tri_accel_io io);
int tri_accel_start(struct tri_accel_io io,const struct tri_accel_job *job);
/* Call from the IRQ service or bounded foreground poll. Completion metadata is
 * checked before acknowledging the sticky event, including fault completions. */
int tri_accel_collect(struct tri_accel_io io,const struct tri_accel_job *expected,
                      struct tri_accel_completion *completion);
#ifdef __cplusplus
}
#endif
#endif
