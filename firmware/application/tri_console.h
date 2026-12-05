#ifndef TRI_CONSOLE_H
#define TRI_CONSOLE_H

#include <stdint.h>

#ifdef __cplusplus
extern "C" {
#endif

#define TRI_CONSOLE_TX_CAPACITY 1024u
#define TRI_CONSOLE_NO_MODEL UINT32_MAX
#define TRI_CONSOLE_NO_REQUEST (-1)

/* Single foreground owner; ISRs must not enqueue output. */
struct tri_console {
    char tx[TRI_CONSOLE_TX_CAPACITY];
    uint32_t head;
    uint32_t count;
    uint32_t dropped_lines;
};

struct tri_console_status {
    uint32_t phase;
    uint32_t state;
    uint32_t model;
    uint32_t epoch;
    uint32_t pending;
    uint32_t source;
    uint32_t frames;
    uint32_t error;
    uint32_t config_id,map_crc;
};

struct tri_console_metrics {
    uint32_t captured, processed, published, hdmi, fps, seconds;
    uint32_t selected, invalid, no_slot, state, camera, display, cycles, view;
};;
void tri_console_metrics(struct tri_console *,const struct tri_console_metrics *);
void tri_console_message(struct tri_console *,const char*);

struct tri_preview_status {
    uint32_t view,desired,loaded,source,display_frames;
    uint32_t captures,nn_starts,nn_frames,processes,invalid,error,hold,profile,generation;
};
void tri_console_preview(struct tri_console *,const struct tri_preview_status *);

int tri_console_trace_ready(struct tri_console *,uint32_t,uint32_t,uint32_t,uint32_t);
void tri_console_trace_word(struct tri_console *console,uint32_t index,uint32_t value);
void tri_console_init(struct tri_console *console);
/* Return model 0/1 only after ACK is queued. Caller immediately records it as
 * pending, before consuming another byte. Never deploy from this function. */
int tri_console_receive(struct tri_console *console, unsigned char command,
                        const struct tri_console_status *status);
int tri_console_take_tx(struct tri_console *console, unsigned char *byte);
void tri_console_ready(struct tri_console *console, uint32_t model, uint32_t epoch);
void tri_console_deployed(struct tri_console *console, uint32_t model, uint32_t epoch);
void tri_console_switch_error(struct tri_console *console, uint32_t model, int32_t code);
void tri_console_fault(struct tri_console *console, uint32_t error);
/* A physical key must keep working even if the serial TX queue is full. */
int tri_console_key(struct tri_console *console, const struct tri_console_status *status);
void tri_console_key_capability(struct tri_console *console, uint32_t available);

#ifdef __cplusplus
}
#endif
#endif
