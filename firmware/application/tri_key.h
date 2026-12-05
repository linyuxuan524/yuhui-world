#ifndef TRI_KEY_H
#define TRI_KEY_H
#include "tri_console.h"
#ifdef __cplusplus
extern "C" {
#endif
#define TRI_KEY_ID 0x4b455931u
struct tri_key { uint32_t available; uint32_t sequence; };
void tri_key_init(struct tri_key *key, uint32_t identity, uint32_t registers);
/* Consume each hardware event once, including rejected/busy events. Multiple
 * presses during a foreground stall coalesce into one request, never a burst. */
int tri_key_poll(struct tri_key *key, uint32_t registers,
                 struct tri_console *console, const struct tri_console_status *status);
#ifdef __cplusplus
}
#endif
#endif
