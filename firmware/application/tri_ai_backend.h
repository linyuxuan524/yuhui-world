#ifndef TRI_AI_BACKEND_H
#define TRI_AI_BACKEND_H
#include <stdint.h>
#ifdef __cplusplus
extern "C" {
#endif
struct tri_ai_io {void*ctx;uint32_t(*read)(void*,uint32_t);int(*write)(void*,uint32_t,uint32_t);int(*store)(void*,uint32_t,const uint8_t*,unsigned);void(*sync)(void*);};
int tri_ai_apply_tables(void*,unsigned,const uint8_t*,unsigned);
#ifdef __cplusplus
}
#endif
#endif
