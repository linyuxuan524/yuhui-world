#include "tri_a2_frame_math.h"

static int span_valid(const void *p,size_t n) {
 return p && n<=UINTPTR_MAX-(uintptr_t)p;
}
static int overlaps(const void *a,size_t an,const void *b,size_t bn) {
 uintptr_t x=(uintptr_t)a,y=(uintptr_t)b;
 return x<y+bn && y<x+an;
}
static int frame_args(const uint8_t *src,size_t sn,uint8_t *arena,size_t n) {
 if(!src||!arena)return TRI_A2_MATH_ARGUMENT;
 if(sn<TRI_A2_FRAME_BYTES||n<TRI_A2_ARENA_BYTES||((uintptr_t)arena&15u)||
    !span_valid(src,TRI_A2_FRAME_BYTES)||!span_valid(arena,TRI_A2_ARENA_BYTES))
  return TRI_A2_MATH_SPAN;
 if(overlaps(src,TRI_A2_FRAME_BYTES,arena,TRI_A2_ARENA_BYTES))return TRI_A2_MATH_ALIAS;
 return 0;
}
static uint32_t rne64(uint64_t n) {
 uint32_t q=(uint32_t)(n>>6),r=(uint32_t)n&63u;
 return q+(r>32u||(r==32u&&(q&1u)));
}
/* Exact signed RNE: q=floor(n/2^22), r=n-q*2^22 in [0,2^22).
 * GCC RV32 and the native test target use arithmetic signed right shift.
 * Assert that implementation property rather than silently assuming it.
 * Bounds +/-267386880 ensure q+increment cannot overflow. */
_Static_assert((-1 >> 1)==-1,"signed arithmetic shift is required");
static int detail_rne(int32_t n) {
 int32_t q=n>>22;uint32_t r=(uint32_t)n&4194303u;
 return q+(int32_t)(r>2097152u||(r==2097152u&&((uint32_t)q&1u)));
}
uint32_t tri_a2_mag_threshold(const uint32_t *mag,uint32_t count,
                            uint32_t *hist,uint32_t *nonzero) {
 uint32_t i,n=0,k,bin=0,below=0,value;
 for(i=0;i<8192;i++)hist[i]=0;
 for(i=0;i<count;i++)if(mag[i]){hist[mag[i]>>12]++;n++;}
 *nonzero=n;
 if(!n)return 48400;
 k=(uint32_t)(((uint64_t)n*9u)/10u);
 while(hist[bin]<=k-below){below+=hist[bin];bin++;}
 for(i=0;i<4096;i++)hist[i]=0;
 for(i=0;i<count;i++)if(mag[i]&&(mag[i]>>12)==bin)hist[mag[i]&4095u]++;
 k-=below;i=0;
 while(hist[i]<=k){k-=hist[i];i++;}
 value=(bin<<12)|i;
 return value<48400?48400:value;
}
static unsigned reflect(int p,unsigned size) {
 if(p<0)return (unsigned)-p;
 if((unsigned)p>=size)return 2u*size-2u-(unsigned)p;
 return (unsigned)p;
}
static void scharr(const uint8_t *gray,uint32_t *mag) {
 unsigned x,y;
 for(y=0;y<480;y++) {
  const uint8_t *a=gray+reflect((int)y-1,480)*640;
  const uint8_t *b=gray+y*640,*c=gray+reflect((int)y+1,480)*640;
  for(x=0;x<640;x++) {
   unsigned l=reflect((int)x-1,640),r=reflect((int)x+1,640);
   int gx=3*((int)a[r]-a[l])+10*((int)b[r]-b[l])+3*((int)c[r]-c[l]);
   int gy=3*((int)c[l]-a[l])+10*((int)c[x]-a[x])+3*((int)c[r]-a[r]);
   mag[y*640+x]=(uint32_t)(gx*gx+gy*gy);
  }
 }
}
static void dilate_mag(const uint32_t *mag,uint32_t threshold,uint8_t *dst) {
 unsigned y,x;
 for(y=0;y<480;y++)for(x=0;x<640;x++) {
  unsigned ya=y?y-1:0,yb=y<479?y+1:479,xa=x?x-1:0,xb=x<639?x+1:639;
  unsigned py,px,v=0;
  for(py=ya;py<=yb;py++)for(px=xa;px<=xb;px++)v|=mag[py*640+px]>=threshold;
  dst[y*640+x]=(uint8_t)v;
 }
}
static void erode(const uint8_t *src,uint8_t *dst) {
 unsigned y,x;
 for(y=0;y<480;y++)for(x=0;x<640;x++) {
  unsigned ya=y?y-1:0,yb=y<479?y+1:479,xa=x?x-1:0,xb=x<639?x+1:639;
  unsigned py,px,v=1;
  for(py=ya;py<=yb;py++)for(px=xa;px<=xb;px++)v&=src[py*640+px];
  dst[y*640+x]=(uint8_t)v;
 }
}
static unsigned overlap_weight(unsigned lo,unsigned hi,unsigned x) {
 unsigned left=lo>x*3?lo:x*3,right=hi<(x+1)*3?hi:(x+1)*3;
 return right-left;
}
int tri_a2_frame_prep(const uint8_t *src,size_t sn,uint8_t *arena,size_t n,
                     struct tri_a2_prep_stats *stats) {
 unsigned i,oy,ox;
 uint32_t nz,threshold;
 uint8_t *gray,*closed,*candidate;uint16_t *input;uint32_t *mag,*hist;
 int err=frame_args(src,sn,arena,n);if(err)return err;
 if(stats) {
  if(!span_valid(stats,sizeof(*stats)))return TRI_A2_MATH_SPAN;
  if(overlaps(stats,sizeof(*stats),src,TRI_A2_FRAME_BYTES)||
     overlaps(stats,sizeof(*stats),arena,TRI_A2_ARENA_BYTES))return TRI_A2_MATH_ALIAS;
 }
 gray=arena+TRI_A2_GRAY_OFFSET;mag=(uint32_t*)(arena+TRI_A2_MAG_OFFSET);
 hist=(uint32_t*)(arena+TRI_A2_HIST_OFFSET);closed=arena+TRI_A2_CLOSED_OFFSET;
 candidate=arena+TRI_A2_CANDIDATE_OFFSET;input=(uint16_t*)(arena+TRI_A2_INPUT_OFFSET);
 for(i=0;i<TRI_A2_PIXELS;i++)gray[i]=(uint8_t)((src[i*4]*9798u+src[i*4+1]*19235u+src[i*4+2]*3735u+16384u)>>15);
 scharr(gray,mag);threshold=tri_a2_mag_threshold(mag,TRI_A2_PIXELS,hist,&nz);
 dilate_mag(mag,threshold,arena+TRI_A2_DILATED_OFFSET);
 erode(arena+TRI_A2_DILATED_OFFSET,closed);
 for(oy=0;oy<120;oy++) {
  for(ox=0;ox<120;ox++) {
   unsigned lo=ox*16,hi=lo+16,x,y,sum[3]={0,0,0},mask=0,c;
   for(x=lo/3;x<(hi+2)/3;x++) {
    unsigned w=overlap_weight(lo,hi,x);
    for(y=oy*4;y<oy*4+4;y++) {
     unsigned at=y*640+x;
     for(c=0;c<3;c++)sum[c]+=src[at*4+c]*w;
     mask+=closed[at]*255u*w;
    }
   }
   for(c=0;c<8;c++)input[(oy*120+ox)*8+c]=(uint16_t)(c<3?rne64(sum[c])*257u:0);
   candidate[oy*128+ox]=(uint8_t)(rne64(mask)>20);
  }
  for(ox=120;ox<128;ox++)candidate[oy*128+ox]=0;
 }
 if(stats){stats->threshold_square=threshold;stats->nonzero_pixels=nz;}
 return 0;
}
int tri_a2_frame_render(const uint8_t *src,size_t sn,const uint8_t *palette,size_t pn,
                       uint8_t *arena,size_t n,uint8_t *dst,size_t dn) {
 unsigned i,y,x,oy,ox;uint32_t *luma,*mean;const uint8_t *index;
 int err=frame_args(src,sn,arena,n);if(err)return err;
 if(!palette||!dst)return TRI_A2_MATH_ARGUMENT;
 if(pn<192||dn<TRI_A2_FRAME_BYTES||!span_valid(palette,192)||!span_valid(dst,TRI_A2_FRAME_BYTES))return TRI_A2_MATH_SPAN;
 if(overlaps(dst,TRI_A2_FRAME_BYTES,src,TRI_A2_FRAME_BYTES)||
    overlaps(dst,TRI_A2_FRAME_BYTES,arena,TRI_A2_ARENA_BYTES)||
    overlaps(palette,192,dst,TRI_A2_FRAME_BYTES)||overlaps(palette,192,arena,TRI_A2_ARENA_BYTES))return TRI_A2_MATH_ALIAS;
 index=arena+TRI_A2_FUSED_OFFSET;
 for(y=0;y<120;y++)for(x=0;x<120;x++)if(index[y*128+x]>=64)return TRI_A2_MATH_CLASS;
 luma=(uint32_t*)(arena+TRI_A2_LUMA_OFFSET);mean=(uint32_t*)(arena+TRI_A2_MEAN_OFFSET);
 for(i=0;i<TRI_A2_PIXELS;i++)luma[i]=src[i*4]*222927u+src[i*4+1]*749942u+src[i*4+2]*75707u;
 /* Sum four rows first (<=1069547520), then horizontal weights.
  * The total still uses 64 bits (<=17112760320), with one final RNE. */
 for(oy=0;oy<120;oy++) {
  const uint32_t *a=luma+oy*2560,*b=a+640,*c=b+640,*d=c+640;
  unsigned sx=0,phase=0;
  for(ox=0;ox<120;ox++) {
   uint32_t col[6];
   for(unsigned k=0;k<6;k++)col[k]=a[sx+k]+b[sx+k]+c[sx+k]+d[sx+k];
   uint64_t sum=(uint64_t)col[0]*(3u-phase)+3ull*((uint64_t)col[1]+col[2]+col[3]+col[4])+(uint64_t)col[5]*(1u+phase);
   mean[oy*120+ox]=rne64(sum);
   sx+=phase==2?6u:5u;if(++phase==3)phase=0;
  }
 }
 static const int8_t detail_offset[129]={-90,-88,-87,-85,-84,-83,-81,-80,-78,-77,-76,-74,-73,-71,-70,-69,-67,-66,-64,-63,-62,-60,-59,-57,-56,-55,-53,-52,-50,-49,-48,-46,-45,-43,-42,-41,-39,-38,-36,-35,-34,-32,-31,-29,-28,-27,-25,-24,-22,-21,-20,-18,-17,-15,-14,-13,-11,-10,-8,-7,-6,-4,-3,-1,0,1,3,4,6,7,8,10,11,13,14,15,17,18,20,21,22,24,25,27,28,29,31,32,34,35,36,38,39,41,42,43,45,46,48,49,50,52,53,55,56,57,59,60,62,63,64,66,67,69,70,71,73,74,76,77,78,80,81,83,84,85,87,88,90};
 /* After NN, magnitude storage is dead. Reuse only the33024 bytes
  * immediately after mean; class validation above precedes every write.
  * Move palette offsets/clamps from307200 pixels to64*129 exact entries. */
 uint32_t *colors=(uint32_t*)(arena+TRI_A2_COLOR_LUT_OFFSET);
 for(unsigned id=0;id<64;id++)for(unsigned k=0;k<129;k++){
  int offset=detail_offset[k];int r=palette[id*3]+offset,g=palette[id*3+1]+offset,b=palette[id*3+2]+offset;
  uint32_t red=(uint8_t)(r<0?0:r>255?255:r),green=(uint8_t)(g<0?0:g>255?255:g),blue=(uint8_t)(b<0?0:b>255?255:b);
  colors[id*129+k]=red|(green<<8)|(blue<<16);
 }
 for(y=0;y<480;y++) {
  const uint32_t *l=luma+y*640,*m=mean+(y/4)*120;
  const uint8_t *ids=index+(y/4)*128;
  uint8_t *out=dst+y*2560;unsigned x=0,phase=0;
  for(unsigned xx=0;xx<120;xx++) {
   const uint32_t *rgb=colors+129u*ids[xx];uint32_t avg=m[xx];
   unsigned end=x+(phase==0?6u:5u);
   for(;x<end;x++) {
    int detail=detail_rne((int32_t)l[x]-(int32_t)avg);
    /* luma and mean each lie in [0,267386880]; RNE detail is [-64,64]. */
    uint32_t color=rgb[detail+64];
    if(((uintptr_t)dst&3u)==0)__builtin_memcpy(__builtin_assume_aligned(out+x*4,4),&color,4);
    else{out[x*4]=(uint8_t)color;out[x*4+1]=(uint8_t)(color>>8);out[x*4+2]=(uint8_t)(color>>16);out[x*4+3]=0;}
   }
   if(++phase==3)phase=0;
  }
 }
 return 0;
}

/* Histogram is dead after threshold selection and both morphology ops.
 * Reuse its first 10240 bytes for one four-row vertical sum. Gray, mag,
 * closed, both graph inputs and all other arena spans remain unchanged. */
static uint32_t rne32(uint32_t n) {
 uint32_t q=n>>6,r=n&63u;return q+(r>32u||(r==32u&&(q&1u)));
}
static void phase_area_input(const uint8_t *src,uint8_t *arena) {
 const uint8_t *closed=arena+TRI_A2_CLOSED_OFFSET;
 uint8_t *candidate=arena+TRI_A2_CANDIDATE_OFFSET;
 uint16_t *input=(uint16_t*)(arena+TRI_A2_INPUT_OFFSET);
 uint32_t *vertical=(uint32_t*)(arena+TRI_A2_HIST_OFFSET);
 for(unsigned oy=0;oy<120;oy++) {
  const uint8_t *a=src+oy*4u*2560u,*b=a+2560,*c=b+2560,*d=c+2560;
  const uint8_t *m=closed+oy*4u*640u;
  for(unsigned x=0;x<640;x++) {
   unsigned at=x*4;
   vertical[at]=a[at]+b[at]+c[at]+d[at];
   vertical[at+1]=a[at+1]+b[at+1]+c[at+1]+d[at+1];
   vertical[at+2]=a[at+2]+b[at+2]+c[at+2]+d[at+2];
   vertical[at+3]=(m[x]+m[640+x]+m[1280+x]+m[1920+x])*255u;
  }
  /* Three output columns cover 16 source columns. Each uses six columns;
   * edge weights are (3,1), (2,2), (1,3), interior weights are always 3. */
  unsigned sx=0,phase=0;
  for(unsigned ox=0;ox<120;ox++) {
   const uint32_t *v=vertical+sx*4;uint32_t sums[4];
   unsigned left=3-phase,right=1+phase;
   for(unsigned k=0;k<4;k++)
    sums[k]=v[k]*left+3u*(v[4+k]+v[8+k]+v[12+k]+v[16+k])+v[20+k]*right;
   uint16_t *q=input+(oy*120+ox)*8;
   q[0]=(uint16_t)(rne32(sums[0])*257u);q[1]=(uint16_t)(rne32(sums[1])*257u);
   q[2]=(uint16_t)(rne32(sums[2])*257u);q[3]=q[4]=q[5]=q[6]=q[7]=0;
   candidate[oy*128+ox]=(uint8_t)(rne32(sums[3])>20);
   sx+=phase==2?6u:5u;if(++phase==3)phase=0;
  }
  for(unsigned ox=120;ox<128;ox++)candidate[oy*128+ox]=0;
 }
}

/* Exact Scharr factorization: u=3*a+10*b+3*c, v=c-a.
 * gx=u[right]-u[left], gy=3*v[left]+10*v[x]+3*v[right].
 * Slide columns, handle both reflected edges explicitly, and build the
 * coarse histogram at the same time as the unchanged mag^2 output. */
static uint32_t phase_scharr_hist(const uint8_t *gray,uint32_t *mag,uint32_t *hist) {
 uint32_t nonzero=0;
 for(unsigned i=0;i<8192;i++)hist[i]=0;
 for(unsigned y=0;y<480;y++) {
  const uint8_t *a=gray+reflect((int)y-1,480)*640;
  const uint8_t *b=gray+y*640,*c=gray+reflect((int)y+1,480)*640;
  int prev_u=3*a[1]+10*b[1]+3*c[1],prev_v=(int)c[1]-a[1];
  int cur_u=3*a[0]+10*b[0]+3*c[0],cur_v=(int)c[0]-a[0];
  for(unsigned x=0;x<639;x++) {
   int next_u=3*a[x+1]+10*b[x+1]+3*c[x+1],next_v=(int)c[x+1]-a[x+1];
   int gx=next_u-prev_u,gy=3*(prev_v+next_v)+10*cur_v;
   uint32_t value=(uint32_t)(gx*gx+gy*gy);mag[y*640+x]=value;
   if(value){++hist[value>>12];++nonzero;}
   prev_u=cur_u;cur_u=next_u;prev_v=cur_v;cur_v=next_v;
  }
  /* Reflect-exclude-edge at x=639 gives equal left/right columns. */
  int gy=6*prev_v+10*cur_v;uint32_t value=(uint32_t)(gy*gy);mag[y*640+639]=value;
  if(value){++hist[value>>12];++nonzero;}
 }
 return nonzero;
}
static uint32_t phase_refine_threshold(const uint32_t *mag,uint32_t *hist,uint32_t n) {
 if(!n)return 48400;
 /* n<=307200: n*9<=2764800, so 32-bit division is exact and safe. */
 uint32_t k=n*9u/10u,bin=0,below=0;
 while(hist[bin]<=k-below){below+=hist[bin];++bin;}
 for(unsigned i=0;i<4096;i++)hist[i]=0;
 for(unsigned i=0;i<TRI_A2_PIXELS;i++)if(mag[i]&&(mag[i]>>12)==bin)++hist[mag[i]&4095u];
 k-=below;unsigned i=0;while(hist[i]<=k){k-=hist[i];++i;}
 uint32_t value=(bin<<12)|i;return value<48400?48400:value;
}

int tri_a2_frame_prep_begin(const uint8_t *src,size_t sn,uint8_t *arena,size_t n,
                          struct tri_a2_prep_stats *stats) {
 unsigned i;uint32_t nz,threshold;uint8_t *gray;uint32_t *mag,*hist;
 int err=frame_args(src,sn,arena,n);if(err)return err;
 if(!stats)return TRI_A2_MATH_ARGUMENT;
 if(!span_valid(stats,sizeof(*stats)))return TRI_A2_MATH_SPAN;
 if(overlaps(stats,sizeof(*stats),src,TRI_A2_FRAME_BYTES)||
    overlaps(stats,sizeof(*stats),arena,TRI_A2_ARENA_BYTES))return TRI_A2_MATH_ALIAS;
 gray=arena+TRI_A2_GRAY_OFFSET;mag=(uint32_t*)(arena+TRI_A2_MAG_OFFSET);
 hist=(uint32_t*)(arena+TRI_A2_HIST_OFFSET);
 for(i=0;i<TRI_A2_PIXELS;i++)gray[i]=(uint8_t)((src[i*4]*9798u+src[i*4+1]*19235u+src[i*4+2]*3735u+16384u)>>15);
 nz=phase_scharr_hist(gray,mag,hist);threshold=phase_refine_threshold(mag,hist,nz);
 stats->threshold_square=threshold;stats->nonzero_pixels=nz;
 return 0;
}
int tri_a2_frame_prep_finish(const uint8_t *src,size_t sn,uint8_t *arena,size_t n) {
 unsigned i;int err=frame_args(src,sn,arena,n);if(err)return err;
 // Fail before writing either live network input on corrupt DMA contents.
 // Aligned arena, byte values0/1: a word mask checks four samples
 // without losing late corrupt-byte rejection before any output write.
 for(i=0;i<TRI_A2_PIXELS;i+=4){uint32_t word;
  __builtin_memcpy(&word,__builtin_assume_aligned(arena+TRI_A2_CLOSED_OFFSET+i,4),4);
  if(word&0xfefefefeu)return -5;
 }
 phase_area_input(src,arena);return 0;
}
