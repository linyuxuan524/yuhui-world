#ifndef TRI_FLASH_IDENTIFY_H
#define TRI_FLASH_IDENTIFY_H
#include "tri_flash_readonly.h"
#ifdef __cplusplus
extern "C" {
#endif
enum { TRI_FLASH_CAP_SFDP=1,TRI_FLASH_CAP_EF6017_LEGACY=2 };
typedef struct {uint32_t bytes,origin,bfpt_pointer,bfpt_dwords,density,sfdp_bytes;} tri_flash_capacity;
/* scratch needs 512 bytes. A legacy fallback is limited to the documented
 * EF 60 17 entry AND an entirely FF SFDP header. Other malformed data fails. */
int tri_flash_ro_identify(tri_flash_ro *,const uint8_t id[3],uint8_t scratch[512],tri_flash_capacity *);
#ifdef __cplusplus
}
#endif
#endif
