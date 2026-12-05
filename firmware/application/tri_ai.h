#ifndef TRI_AI_H
#define TRI_AI_H
#include <stdint.h>
#ifdef __cplusplus
extern "C" {
#endif
#define TRI_AI_GRID_ADDRESS 0x03860000u
struct tri_ai_meta {uint32_t id,crc,epoch;unsigned reported;};
struct tri_ai {
 char line[542];unsigned length,receiving,discard,pending;
 uint8_t packet[256];unsigned packet_model,packet_length;uint32_t packet_id,packet_epoch,packet_crc;
 uint8_t grid[160],ink[256],a2[196];struct tri_ai_meta active[3];
};
typedef void (*tri_ai_emit)(void*,const char*);
typedef int (*tri_ai_apply)(void*,unsigned,const uint8_t*,unsigned);
uint32_t tri_ai_crc(const uint8_t*,unsigned);
void tri_ai_init(struct tri_ai*,const uint8_t *default_palette,const uint8_t *default_thresholds);
/* 0 legacy byte;1 consumed;model+2 accepted;negative CONFIG_ERR. */
int tri_ai_receive(struct tri_ai*,unsigned char,uint32_t epoch,int busy,uint32_t source,tri_ai_emit,void*);
/* Called after select_model's immutable-cache CRC/copy and one epoch increment,
 * before any next inference. No ISR or RX callback applies parameters. */
int tri_ai_activate(struct tri_ai*,unsigned model,uint32_t epoch,int owned_idle,tri_ai_apply,void*,tri_ai_emit,void*);
void tri_ai_published(struct tri_ai*,unsigned model,uint32_t epoch,uint32_t source,tri_ai_emit,void*);
void tri_ai_status(const struct tri_ai*,unsigned model,tri_ai_emit,void*);
void tri_ai_cancel(struct tri_ai*,tri_ai_emit,void*);
#ifdef __cplusplus
}
#endif
#endif
