#include "comic_local_clear.h"
static uint32_t weak_word(const volatile uint32_t *p, unsigned b) {
 return p[(b >> 1)*4u+(b & 1u)];
}
static const uint8_t bit_index[32]={0,1,28,2,29,14,24,3,30,22,20,15,25,17,4,8,31,27,13,23,21,19,16,7,26,12,18,6,11,5,10,9};
uint32_t comic_local_clear_apply(volatile uint32_t *frame,
 const volatile uint32_t *masks, const volatile uint32_t *descriptors,
 const volatile uint8_t *palette) {
 uint32_t colors[64],selected=0;
 for(unsigned i=0;i<64;i++)colors[i]=(uint32_t)palette[3*i]|((uint32_t)palette[3*i+1]<<8)|((uint32_t)palette[3*i+2]<<16);
 unsigned cy=0,sub=0;
 for(unsigned y=0;y<360;y++) {
  const volatile uint32_t *c=masks+y*40u;
  const volatile uint32_t *p=y?c-40u:0,*n=y<359?c+40u:0;
  uint32_t pl=0,cl=0,nl=0,pm=p?weak_word(p,0):0,cm=weak_word(c,0),nm=n?weak_word(n,0):0;
  for(unsigned b=0;b<20;b++) {
   uint32_t ph=p&&b<19?weak_word(p,b+1):0,ch=b<19?weak_word(c,b+1):0,nh=n&&b<19?weak_word(n,b+1):0;
   // Blank32-pixel blocks need no neighbourhood classification or strong
   // mask read. Keep rolling neighbour words below, even when this skips.
   if(cm) {
   uint32_t strong=c[(b>>1)*4u+(b&1u)+2u],seen=0,twos=0,threes=0;
#define ADD_NEIGHBOR(v) do { uint32_t q=(v);threes|=twos&q;twos|=seen&q;seen|=q; } while(0)
   ADD_NEIGHBOR(pm);ADD_NEIGHBOR((pm<<1)|(pl>>31));ADD_NEIGHBOR((pm>>1)|(ph<<31));
   ADD_NEIGHBOR((cm<<1)|(cl>>31));ADD_NEIGHBOR((cm>>1)|(ch<<31));
   ADD_NEIGHBOR(nm);ADD_NEIGHBOR((nm<<1)|(nl>>31));ADD_NEIGHBOR((nm>>1)|(nh<<31));
#undef ADD_NEIGHBOR
   // Weak texture needs three neighbours; high-contrast one-pixel contours
   // remain connected with two neighbours, including diagonal neighbours.
   uint32_t keep=cm&~(threes|(strong&twos));
   while(keep) {
    uint32_t one=keep&(0u-keep);unsigned x=b*32u+bit_index[(one*0x077cb531u)>>27];
    unsigned cx=(6u*x+3u)>>5;
    unsigned point=cy*120u+cx;unsigned packed=descriptors[(point>>1)*4u+(point&1u)]>>((point&1u)?8u:0u);unsigned mid=(packed>>6)&63u;unsigned id=mid==(packed&63u)?(packed>>12)&63u:mid;
    frame[y*640u+x]=colors[id];selected++;keep&=keep-1u;
   }
   }
   pl=pm;pm=ph;cl=cm;cm=ch;nl=nm;nm=nh;
  }
  if(++sub==3) {sub=0;cy++;}
 }
 return selected;
}
