#ifndef TRI_PREPARED_CACHE_H
#define TRI_PREPARED_CACHE_H
#include "tri_control.h"
#ifdef __cplusplus
extern "C" {
#endif
/* CPU-owned reserved DDR, outside all original/core/result/model/scratch banks. */
#define TRI_CACHE_BASE 0x05000000u
#define TRI_CACHE_STRIDE 0x00100000u
struct tri_cache_platform {
 void *context;
 void (*sync)(void *); /* writeback + invalidate CPU data cache, then memory fence */
 uint32_t (*now)(void *);
};
struct tri_cache_entry {
 struct tri_model_descriptor model;
 uint32_t descriptor_crc,valid;
};
struct tri_prepared_cache {
 struct tri_cache_entry entry[3];
 struct tri_model_ddr ddr;
 struct tri_cache_platform platform;
 uint32_t ready,poisoned;
 uint32_t source_check_ticks,copy_ticks,visibility_ticks,destination_check_ticks,bytes;
};
uint32_t tri_cache_crc32(const void *,uint32_t);
/* Boot only: caller guarantees capture/accelerator stopped; no concurrent jobs. */
int tri_cache_boot(struct tri_prepared_cache *,const struct tri_model_catalog *,
                   struct tri_model_flash,struct tri_model_ddr,struct tri_cache_platform);
/* Same control/hardware idle checks as deployment. Caller additionally owns
 * the mailbox safe window; profile-changing hardware uses held+drained.
 * Once writes begin ANY error poisons the cache and puts control in ERROR.
 * Existing PENDING/DISPLAY/result/scratch leases are never modified here. */
int tri_cache_select(struct tri_prepared_cache *,struct tri_control *,uint32_t);
#ifdef __cplusplus
}
#endif
#endif
