#pragma once
#include <stdint.h>
struct abi3_copy { uint16_t dst_segment,length; uint32_t dst_offset,src_segment,src_offset; };
/* New image already contains the exact ABI3 layout; identity copy only. */
static const struct abi3_copy abi3_recipe[]={{0u,32592u,0u,0u,0u},{1u,4160u,0u,1u,0u},{2u,5632u,0u,2u,0u},{3u,9824u,0u,3u,0u}};
static const uint32_t abi3_lengths[]={32592u,4160u,5632u,9824u};
static const uint32_t abi3_crc[]={0xc12d5d3au,0x54d00dcbu,0xdeb49835u,0xc7313f82u};
