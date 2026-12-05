#include "tri_model_flash_ro.h"
int tri_model_flash_ro_bind(tri_model_flash_ro *b,tri_flash_ro *f,uint32_t begin,uint32_t length){
 if(!b||!f||!f->read32||!f->write32||!f->ticks||f->poisoned||!f->capacity_bytes||
    f->capacity_bytes>0x1000000u||!length||(begin&4095u)||(length&4095u)||
    begin>=f->capacity_bytes||length>f->capacity_bytes-begin)return TRI_FLASH_ARGUMENT;
 b->device=f;b->begin=begin;b->length=length;b->last_error=0;return 0;
}
int tri_model_flash_ro_read(void *context,uint32_t offset,void *dst,uint32_t length){
 tri_model_flash_ro *b=(tri_model_flash_ro*)context;
 if(!b||!b->device)return TRI_FLASH_ARGUMENT;
 if(!dst||!length||offset>=b->length||length>b->length-offset){b->last_error=TRI_FLASH_ARGUMENT;return b->last_error;}
 b->last_error=tri_flash_ro_read(b->device,b->begin+offset,dst,length);return b->last_error;
}
