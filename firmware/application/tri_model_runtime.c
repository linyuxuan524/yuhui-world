#include "tri_model_runtime.h"

#include <stddef.h>

static int range_ok(uint32_t address, uint32_t length) {
    return address < 0x10000000u && length <= 0x10000000u - address;
}

uint32_t tri_model_crc32(const void *data, uint32_t length) {
    const unsigned char *p = (const unsigned char *)data;
    uint32_t crc = 0xffffffffu;
    uint32_t i;
    unsigned bit;
    for (i = 0; i < length; ++i) {
        crc ^= p[i];
        for (bit = 0; bit < 8; ++bit)
            crc = (crc >> 1) ^ (0xedb88320u & (uint32_t)-(int)(crc & 1u));
    }
    return ~crc;
}

const struct tri_model_descriptor *tri_model_find(const struct tri_model_catalog *catalog,
                                                  uint32_t model_id) {
    uint32_t i;
    if (!catalog || !catalog->entries) return NULL;
    for (i = 0; i < catalog->count; ++i)
        if (catalog->entries[i].model_id == model_id) return &catalog->entries[i];
    return NULL;
}

int tri_model_deploy(const struct tri_model_catalog *catalog, uint32_t model_id,
                     struct tri_model_flash flash, struct tri_model_ddr ddr,
                     struct tri_model_descriptor *deployed) {
    const struct tri_model_descriptor *model;
    unsigned char buffer[256];
    uint32_t i, offset, chunk;
    uint32_t crc;
    if (!catalog || !flash.read || !ddr.write || !deployed) return TRI_MODEL_BAD_ARGUMENT;

    model = tri_model_find(catalog, model_id);
    if (!model) return TRI_MODEL_NOT_FOUND;
    if (model->segment_count != TRI_MODEL_MAX_SEGMENTS) return TRI_MODEL_BAD_ARGUMENT;
    if (model->version == 0 || model->style_id >= 3 || model->operation_count == 0 ||
        model->operation_count > 128 || model->postprocess > 2 || model->input_original > 1 ||
        !model->scratch_bytes || model->scratch_bytes > 0x0c000000u ||
        model->tensor_offset > model->scratch_bytes ||
        (model_id == TRI_MODEL_A2 ? 15360u : (model_id == TRI_MODEL_INK ? 1843200u : 51200u)) > model->scratch_bytes - model->tensor_offset)
        return TRI_MODEL_BAD_ARGUMENT;
    if (model_id == TRI_MODEL_A2 && (model->style_id != 2 || model->operation_count != 22 ||
        model->tensor_offset != 30976u || model->postprocess != 0 || model->input_original != 1 ||
        model->scratch_bytes != 2795776u || model->segments[0].ddr_address != 0x03800000u ||
        model->segments[1].ddr_address != 0x03820000u || model->segments[2].ddr_address != 0x03830000u ||
        model->segments[3].ddr_address != 0x03840000u || model->segments[0].length != 32592u ||
        model->segments[1].length != 4160u || model->segments[2].length != 5632u ||
        model->segments[3].length != 9824u)) return TRI_MODEL_BAD_ARGUMENT;
    /* Validate the entire catalog entry before the first destination write.
       These are the existing route-B parameter banks, not Flash partitions.
       This is not a graph/tensor lifetime verifier or atomic deployment. */
    for (i = 0; i < model->segment_count; ++i) {
        static const uint32_t begin[4] = {0x03800000u,0x03820000u,0x03830000u,0x03840000u};
        static const uint32_t end[4] = {0x03820000u,0x03830000u,0x03840000u,0x04000000u};
        const struct tri_model_segment *segment = &model->segments[i];
        if (!segment->length || !range_ok(segment->ddr_address, segment->length) ||
            (segment->ddr_address & 15u) || (segment->flash_offset & 15u) ||
            segment->length > UINT32_MAX - segment->flash_offset ||
            segment->ddr_address < begin[i] || segment->ddr_address >= end[i] ||
            segment->length > end[i] - segment->ddr_address)
            return TRI_MODEL_RANGE;
        if (i == 2 && ((segment->ddr_address & 255u) ||
            segment->length != model->operation_count * 256u)) return TRI_MODEL_RANGE;
    }
    for (i = 0; i < model->segment_count; ++i) {
        const struct tri_model_segment *segment = &model->segments[i];
        crc = 0xffffffffu;
        offset = 0;
        while (offset < segment->length) {
            chunk = segment->length - offset;
            if (chunk > sizeof(buffer)) chunk = sizeof(buffer);
            if (flash.read(flash.context, segment->flash_offset + offset, buffer, chunk))
                return TRI_MODEL_IO;
            if (ddr.write(ddr.context, segment->ddr_address + offset, buffer, chunk))
                return TRI_MODEL_IO;
            {
                uint32_t j;
                for (j = 0; j < chunk; ++j) {
                    unsigned bit;
                    crc ^= buffer[j];
                    for (bit = 0; bit < 8; ++bit)
                        crc = (crc >> 1) ^ (0xedb88320u & (uint32_t)-(int)(crc & 1u));
                }
            }
            offset += chunk;
        }
        if (~crc != segment->crc32) return TRI_MODEL_CRC;
    }
    *deployed = *model;
    return TRI_MODEL_OK;
}
