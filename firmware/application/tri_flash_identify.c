#include "tri_flash_identify.h"
#include <string.h>
static uint32_t word(const uint8_t *p){return (uint32_t)p[0]|((uint32_t)p[1]<<8)|((uint32_t)p[2]<<16)|((uint32_t)p[3]<<24);}
int tri_flash_ro_identify(tri_flash_ro *f,const uint8_t id[3],uint8_t s[512],tri_flash_capacity *out){
 if(!f||!id||!s||!out)return TRI_FLASH_ARGUMENT;
 tri_flash_capacity info={0};int rc=tri_flash_ro_sfdp(f,0,s,256);if(rc)return rc;
 info.sfdp_bytes=256;
 if(word(s)!=0x50444653u){
  unsigned all_ff=1;for(unsigned i=0;i<256;i++)if(s[i]!=255)all_ff=0;
  if(!all_ff||id[0]!=0xef||id[1]!=0x60||id[2]!=0x17)return -12;
  /* Linux spi-nor's exact EF6017 table entry and Winbond W25Q64DW
   * Rev D: 64Mbit/8MiB. DW/FW/JW suffix cannot be inferred from this ID.
   * Evidence is pinned in the experiment's references.json. */
  info.bytes=0x800000;info.origin=TRI_FLASH_CAP_EF6017_LEGACY;
 }else{
  if(s[6]>30)return -13;
  for(unsigned i=0;i<=(unsigned)s[6];i++){
   const uint8_t *h=s+8+i*8;
   if(h[0]==0&&h[7]==255){info.bfpt_dwords=h[3];info.bfpt_pointer=(uint32_t)h[4]|((uint32_t)h[5]<<8)|((uint32_t)h[6]<<16);break;}
  }
  if(info.bfpt_dwords<2||info.bfpt_dwords>64||info.bfpt_pointer>0xffffffu-info.bfpt_dwords*4u)return -14;
  rc=tri_flash_ro_sfdp(f,info.bfpt_pointer,s+256,info.bfpt_dwords*4u);if(rc)return rc;
  info.density=word(s+260);uint32_t density=info.density;
  if(density&0x80000000u){uint32_t e=density&0x7fffffffu;if(e<3||e>27)return -15;info.bytes=1u<<(e-3);}
  else{uint64_t bits=(uint64_t)density+1u;if(bits%8u)return -15;info.bytes=(uint32_t)(bits/8u);}
  if(info.bytes<4096u||info.bytes>0x1000000u||info.bytes%4096u)return -16;
  info.sfdp_bytes+=info.bfpt_dwords*4u;info.origin=TRI_FLASH_CAP_SFDP;
 }
 f->capacity_bytes=info.bytes;*out=info;return 0;
}
