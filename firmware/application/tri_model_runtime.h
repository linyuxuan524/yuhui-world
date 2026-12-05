#ifndef TRI_MODEL_RUNTIME_H
#define TRI_MODEL_RUNTIME_H

#include <stdint.h>

#ifdef __cplusplus
extern "C" {
#endif

#define TRI_MODEL_GRID80 1u
#define TRI_MODEL_INK 0u
#define TRI_MODEL_A2 2u
#define TRI_MODEL_MAX_SEGMENTS 4u

enum tri_model_result {
    TRI_MODEL_OK = 0,
    TRI_MODEL_BAD_ARGUMENT = -20,
    TRI_MODEL_NOT_FOUND = -21,
    TRI_MODEL_UNSUPPORTED = -22,
    TRI_MODEL_IO = -23,
    TRI_MODEL_CRC = -24,
    TRI_MODEL_RANGE = -25,
};

struct tri_model_segment {
    uint32_t flash_offset;
    uint32_t ddr_address;
    uint32_t length;
    uint32_t crc32;
};

struct tri_model_descriptor {
    uint32_t model_id;
    uint32_t style_id;
    uint32_t version;
    uint32_t operation_count;
    uint32_t tensor_offset;
    uint32_t postprocess;
    uint32_t input_original;
    uint32_t scratch_bytes;
    uint32_t segment_count;
    struct tri_model_segment segments[TRI_MODEL_MAX_SEGMENTS];
};

struct tri_model_flash {
    void *context;
    int (*read)(void *context, uint32_t offset, void *dst, uint32_t length);
};

struct tri_model_ddr {
    void *context;
    int (*write)(void *context, uint32_t address, const void *src, uint32_t length);
};

struct tri_model_catalog {
    const struct tri_model_descriptor *entries;
    uint32_t count;
};

uint32_t tri_model_crc32(const void *data, uint32_t length);
const struct tri_model_descriptor *tri_model_find(const struct tri_model_catalog *catalog,
                                                  uint32_t model_id);
int tri_model_deploy(const struct tri_model_catalog *catalog, uint32_t model_id,
                     struct tri_model_flash flash, struct tri_model_ddr ddr,
                     struct tri_model_descriptor *deployed);

#ifdef __cplusplus
}
#endif
#endif
