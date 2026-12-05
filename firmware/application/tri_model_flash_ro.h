#ifndef TRI_MODEL_FLASH_RO_H
#define TRI_MODEL_FLASH_RO_H
#include "tri_flash_readonly.h"
#include "tri_model_runtime.h"
#ifdef __cplusplus
extern "C" {
#endif
typedef struct {
 tri_flash_ro *device;
 uint32_t begin,length;
 int last_error;
} tri_model_flash_ro;
/* begin/length must describe a separately established model partition. This
 * binding neither discovers a free partition nor writes model contents. */
int tri_model_flash_ro_bind(tri_model_flash_ro *,tri_flash_ro *,uint32_t begin,uint32_t length);
int tri_model_flash_ro_read(void *,uint32_t relative_offset,void *,uint32_t length);
#ifdef __cplusplus
}
#endif
#endif
