#ifndef TRI_FLASH_READONLY_H
#define TRI_FLASH_READONLY_H
#include <stddef.h>
#include <stdint.h>
#ifdef __cplusplus
extern "C" {
#endif
enum { TRI_FLASH_OK=0, TRI_FLASH_ARGUMENT=-1, TRI_FLASH_TIMEOUT=-2,
       TRI_FLASH_FIFO=-3, TRI_FLASH_POISONED=-4 };
typedef struct {
 void *context;
 uint32_t (*read32)(void *,uint32_t);
 void (*write32)(void *,uint32_t,uint32_t);
 uint32_t (*ticks)(void *);
 uint32_t timeout_ticks,settle_ticks,capacity_bytes;
 uint32_t poisoned;
} tri_flash_ro;
/* SPI register offsets, not raw Flash commands. Single-SPI, CPOL=CPHA=0.
 * This module exposes no erase, program, status-write, WREN or reset command.
 * On timeout the FIFO/CS state is unknown: quarantine until hardware restart. */
int tri_flash_ro_init(tri_flash_ro *,uint32_t divider);
int tri_flash_ro_identity(tri_flash_ro *,uint8_t jedec[3],uint8_t status[3]);
int tri_flash_ro_sfdp(tri_flash_ro *,uint32_t address,void *,size_t);
int tri_flash_ro_read(tri_flash_ro *,uint32_t address,void *,size_t);
#ifdef __cplusplus
}
#endif
#endif
