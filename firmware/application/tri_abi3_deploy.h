#ifndef TRI_ABI3_DEPLOY_H
#define TRI_ABI3_DEPLOY_H
#include "tri_model_runtime.h"
#ifdef __cplusplus
extern "C" {
#endif
#define TRI_ABI3_WEIGHTS 0x03900000u
#define TRI_ABI3_BIASES 0x03920000u
#define TRI_ABI3_PROGRAM 0x03930000u
#define TRI_ABI3_PARAMETERS 0x03940000u
/* Called only after all original Flash segments pass their original CRCs. */
int tri_abi3_prepare(struct tri_model_descriptor *model,struct tri_model_ddr ddr);
int tri_abi3_frame_destination(uint32_t result);
#ifdef __cplusplus
}
#endif
#endif

/* Hardware-generated exact mean, owned until this frame final B; outside model images. */
#define TRI_ABI3_Q20_MEAN 0x03a00000u
