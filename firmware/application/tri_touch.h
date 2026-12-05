#ifndef TRI_TOUCH_H
#define TRI_TOUCH_H

#include <stdint.h>

enum tri_touch_rx_status {
    TRI_TOUCH_PASSTHROUGH = 0,
    TRI_TOUCH_CONSUMED = 1,
    TRI_TOUCH_FRAME = 2,
    TRI_TOUCH_REJECTED = 3
};

struct tri_touch_frame {
    uint16_t x;
    uint16_t y;
    uint8_t enabled;
    uint8_t radius;
    uint8_t block_log2;
    uint8_t strength;
};

static inline uint32_t tri_touch_pack_xy(const struct tri_touch_frame *frame) {
    return (uint32_t)frame->x | ((uint32_t)frame->y << 16);
}

static inline uint32_t tri_touch_pack_parameters(const struct tri_touch_frame *frame) {
    return (uint32_t)frame->radius | ((uint32_t)frame->block_log2 << 12) |
           ((uint32_t)frame->strength << 16);
}

struct tri_touch_parser {
    uint8_t state;
    uint8_t count;
    uint8_t locked;
    uint8_t payload[10];
    uint32_t last_tick;
};

static inline void tri_touch_parser_reset(struct tri_touch_parser *parser) {
    parser->state = 0;
    parser->count = 0;
    parser->locked = 0;
    parser->last_tick = 0;
    parser->last_tick = 0;
}

static inline uint8_t tri_touch_crc8(const uint8_t *data, unsigned length) {
    uint8_t crc = 0;
    for (unsigned i = 0; i < length; ++i) {
        crc ^= data[i];
        for (unsigned bit = 0; bit < 8; ++bit)
            crc = (uint8_t)((crc & 0x80u) ? (crc << 1) ^ 0x07u : crc << 1);
    }
    return crc;
}

static inline int tri_touch_decode(const uint8_t payload[10], struct tri_touch_frame *frame) {
    if (tri_touch_crc8(payload, 9) != payload[9] || payload[0] != 1 ||
        (payload[1] & 0xfeu) != 0)
        return 0;

    uint16_t x = (uint16_t)payload[2] | (uint16_t)payload[3] << 8;
    uint16_t y = (uint16_t)payload[4] | (uint16_t)payload[5] << 8;
    uint8_t block_log2 = payload[7];
    if (x > 1919 || y > 1079 || block_log2 < 3 || block_log2 > 7)
        return 0;

    frame->x = x;
    frame->y = y;
    frame->enabled = payload[1] & 1u;
    frame->radius = payload[6];
    frame->block_log2 = block_log2;
    frame->strength = payload[8];
    return 1;
}

static inline enum tri_touch_rx_status tri_touch_feed(
    struct tri_touch_parser *parser, uint8_t byte, uint32_t now,
    uint32_t timeout_ticks, struct tri_touch_frame *frame) {
    if (parser->locked && (uint32_t)(now - parser->last_tick) > timeout_ticks) {
        parser->state = 0;
        parser->count = 0;
        parser->locked = 0;
    }

    if (parser->state == 0) {
        if (byte == 0xa5) {
            parser->state = 1;
            parser->locked = 1;
            parser->last_tick = now;
            return TRI_TOUCH_CONSUMED;
        }
        return parser->locked ? TRI_TOUCH_CONSUMED : TRI_TOUCH_PASSTHROUGH;
    }

    parser->last_tick = now;
    if (parser->state == 1) {
        if (byte == 0x5a) {
            parser->state = 2;
            parser->count = 0;
        } else if (byte != 0xa5) {
            parser->state = 0;
            parser->locked = 0;
        }
        return TRI_TOUCH_CONSUMED;
    }

    parser->payload[parser->count++] = byte;
    if (parser->count < sizeof(parser->payload))
        return TRI_TOUCH_CONSUMED;

    parser->state = 0;
    parser->count = 0;
    parser->locked = 0;
    return tri_touch_decode(parser->payload, frame) ? TRI_TOUCH_FRAME : TRI_TOUCH_REJECTED;
}

#endif
