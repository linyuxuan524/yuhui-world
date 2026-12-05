#include "tri_key.h"
void tri_key_init(struct tri_key *key, uint32_t identity, uint32_t registers) {
    key->available = identity == TRI_KEY_ID;
    key->sequence = registers >> 16;
}
int tri_key_poll(struct tri_key *key, uint32_t registers,
                 struct tri_console *console, const struct tri_console_status *status) {
    uint32_t sequence = registers >> 16;
    if (!key->available) return TRI_CONSOLE_NO_REQUEST;
    if (!(registers & 1u)) {
        key->sequence = sequence;
        return TRI_CONSOLE_NO_REQUEST;
    }
    if (sequence == key->sequence) return TRI_CONSOLE_NO_REQUEST;
    key->sequence = sequence;
    return tri_console_key(console, status);
}
