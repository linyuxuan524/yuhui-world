#include "tri_comic_clean.h"
#include <string.h>

static unsigned difference(unsigned a,unsigned b){return a>b?a-b:b-a;}
static unsigned colour(const uint8_t *p,unsigned id){p+=3*id;return p[0]|((unsigned)p[1]<<8)|((unsigned)p[2]<<16);}
void comic_clean_reset(struct comic_clean_context *c){c->valid=0;}
static void mark(struct comic_clean_context *c,unsigned i){
 c->dirty[i]=1;
 if(i>=120)c->dirty[i-120]=1;
 if(i<COMIC_CELLS-120)c->dirty[i+120]=1;
 if(i%120)c->dirty[i-1]=1;
 if(i%120!=119)c->dirty[i+1]=1;
}
static unsigned selected(const uint8_t *a,unsigned i,unsigned x,unsigned y,unsigned corner){
 unsigned col=i%120,row=i/120,c=a[i];
 unsigned b=a[row?i-120:i],h=a[row<119?i+120:i];
 unsigned l=a[col?i-1:i],r=a[col<119?i+1:i];
 unsigned sx=((x*3)&15)>=8?r:l,sy=y%3==2?h:b;
 return corner&&y%3!=1&&b!=h&&l!=r&&sx==sy?sx:c;
}
static uint32_t render_pixel(uint32_t source,uint32_t mean,unsigned base){
 unsigned r=source&255,g=(source>>8)&255,b=(source>>16)&255;
 int delta=(int)(r*222927u+g*749942u+b*75707u)-(int)mean;
 unsigned mag=delta<0?(unsigned)-delta:(unsigned)delta;
 unsigned q=mag>>22,rem=mag&0x3fffffu;
 q+=(rem>0x200000u||(rem==0x200000u&&(q&1)));
 int off=(int)((q*7+2)/5);if(delta<0)off=-off;
 uint32_t result=0;
 for(unsigned lane=0;lane<3;lane++){
  int value=(int)((base>>(lane*8))&255)+off;
  result|=(unsigned)(value<0?0:value>255?255:value)<<(lane*8);
 }
 return result;
}
static unsigned antialias_base(const uint8_t *a,const uint8_t *palette,unsigned i,unsigned x,unsigned y){
 unsigned col=i%120,row=i/120,c=a[i],u=a[row?i-120:i],d=a[row<119?i+120:i];
 unsigned l=a[col?i-1:i],r=a[col<119?i+1:i],base=colour(palette,c);
 if(u==d||l==r)return base;
 unsigned phase=x*3&15,neighbor=phase<8?l:r,distance=phase<8?phase*2+3:32-(phase*2+3);
 int w=0;
 if(neighbor==u)w=24-(int)distance-(int)(16*(2*(y%3)+1)/3);
 else if(neighbor==d)w=24-(int)distance-(int)(16*(5-2*(y%3))/3);
 if(w<=0)return base;
 if(w>16)w=16;
 unsigned other=colour(palette,neighbor),rgb=0;
 for(unsigned k=0;k<3;k++)rgb|=((((base>>(k*8))&255)*(16-(unsigned)w)+((other>>(k*8))&255)*(unsigned)w+8)>>4)<<(k*8);
 return rgb;
}
/* Small connected islands are removed only when their luma resembles a clear
 * surrounding class. Long thin components and source-supported contrast survive.
 * The bounded FIFO visits each categorical cell once; no 640x360 filter pass. */
static unsigned spatial_filter(struct comic_clean_context *c){
 unsigned changed=0;memset(c->visited,0,sizeof(c->visited));
 memcpy(c->spatial,c->current,sizeof(c->spatial));
 /* A full3x3 interior already proves this component has >=9 cells, so it can
  * never be removed by the <=8-cell rule. Skip flooding its flat interior;
  * boundary fragments touching such an interior inherit the large flag.
  * This reduces queue/DDR traffic without changing any selected colours. */
 for(unsigned y=1;y<119;y++)for(unsigned x=1;x<119;x++){
  unsigned i=y*120+x,v=c->current[i];
  if(c->current[i-1]==v&&c->current[i+1]==v&&c->current[i-120]==v&&c->current[i+120]==v&&
     c->current[i-121]==v&&c->current[i-119]==v&&c->current[i+119]==v&&c->current[i+121]==v)c->visited[i]=2;
 }
 for(unsigned seed=0;seed<COMIC_CELLS;seed++){
  if(c->visited[seed])continue;
  unsigned id=c->current[seed],head=0,tail=1,minx=seed%120,maxx=minx,miny=seed/120,maxy=miny;
  unsigned sum=0,large=0;c->queue[0]=(uint16_t)seed;c->visited[seed]=1;
  while(head<tail){
   unsigned i=c->queue[head++],x=i%120,y=i/120;
   sum+=c->guide[i];if(x<minx)minx=x;if(x>maxx)maxx=x;if(y<miny)miny=y;if(y>maxy)maxy=y;
   unsigned ns[4]={y?i-120:i,y<119?i+120:i,x?i-1:i,x<119?i+1:i};
   for(unsigned j=0;j<4;j++){unsigned n=ns[j];if(c->current[n]==id){if(c->visited[n]==2)large=1;else if(!c->visited[n]){c->visited[n]=1;c->queue[tail++]=(uint16_t)n;}}}
  }
  if(large||tail>8||minx==0||maxx==119||miny==0||maxy==119)continue;
  unsigned w=maxx-minx+1,h=maxy-miny+1;
  if((w>=4&&w>=3*h)||(h>=4&&h>=3*w))continue;
  uint16_t votes[64]={0};uint32_t guide_sum[64]={0};unsigned total=0;
  for(unsigned n=0;n<tail;n++){
   unsigned i=c->queue[n],x=i%120,y=i/120;
   for(int dy=-1;dy<=1;dy++)for(int dx=-1;dx<=1;dx++){
    unsigned p=(unsigned)((int)i+dy*120+dx);
    if((!dx&&!dy)||c->current[p]==id)continue;
    unsigned other=c->current[p];++votes[other];guide_sum[other]+=c->guide[p];++total;
   }
   (void)x;(void)y;
  }
  unsigned winner=0;for(unsigned j=1;j<64;j++)if(votes[j]>votes[winner])winner=j;
  if(!votes[winner]||votes[winner]*2<=total)continue; // A tie cannot depend on class numbering.
  unsigned mean=(sum+tail/2)/tail,neighbor_mean=(guide_sum[winner]+votes[winner]/2)/votes[winner];
  if(difference(mean,neighbor_mean)>8)continue;
  for(unsigned n=0;n<tail;n++)c->spatial[c->queue[n]]=(uint8_t)winner;
  changed+=tail;
 }
 return changed;
}

int comic_clean_apply(struct comic_clean_context *c,const uint32_t *source,uint32_t *result,
 const uint8_t *row128,const uint32_t *means,const uint8_t *palette,
 uint32_t source_id,uint32_t epoch,uint32_t mode,uint32_t corner,
 struct comic_clean_stats *st,struct comic_trace_frame *trace){
 if(!c||!source||!result||!row128||!means||!palette||!st||mode>7)return -1;
 memset(st,0,sizeof(*st));
 if(!mode&&!trace){comic_clean_reset(c);return 0;}
 /* Complete validation precedes every output write. */
 for(unsigned y=0;y<120;y++)for(unsigned x=0;x<120;x++)if(row128[y*128+x]>=64||means[y*120+x]>267386880u)return -2;
 uint32_t hash=2166136261u;for(unsigned i=0;i<192;i++)hash=(hash^palette[i])*16777619u;
 for(unsigned i=0;i<64;i++){
  unsigned j=0;for(;j<i;j++)if(colour(palette,j)==colour(palette,i))break;c->canonical[i]=(uint8_t)j;
 }
 unsigned motion=0;
 for(unsigned y=0;y<120;y++)for(unsigned x=0;x<120;x++){
  unsigned i=y*120+x;
  c->current[i]=c->canonical[row128[y*128+x]];
  c->guide[i]=(uint8_t)((means[i]+524288u)>>20);
  motion+=difference(c->guide[i],c->previous_guide[i])>8;
 }
 unsigned reset=!c->valid||hash!=c->palette_hash||epoch!=c->epoch||mode!=c->last_mode||
  source_id==c->last_source||(uint32_t)(source_id-c->last_source)>6||motion>COMIC_CELLS/4;
 st->reset=reset;st->motion_cells=motion;
 if(mode&1)st->spatial_cells=spatial_filter(c);else memcpy(c->spatial,c->current,sizeof(c->spatial));
 memset(c->dirty,0,sizeof(c->dirty));
 /* A changed class needs a second consecutive observation only while the
  * source's local guide is stable. This is deliberately bounded to one frame
  * of delay; no permanent latch and no claim of optical-flow compensation. */
 for(unsigned i=0;i<COMIC_CELLS;i++){
  unsigned v=c->spatial[i],accepted=v;
  unsigned sample=0,colour_motion=0;
  if(mode&2){
   unsigned y=i/120,x=i%120;sample=source[(y*3+1)*640+(x*16+8)/3]&0xffffffu;
   for(unsigned k=0;k<3;k++)colour_motion|=difference((sample>>(k*8))&255,(c->previous_rgb[i]>>(k*8))&255)>8;
  }
  if((mode&2)&&!reset&&!colour_motion&&difference(c->guide[i],c->previous_guide[i])<=3&&
     v!=c->accepted[i]&&v!=c->previous_raw[i]){accepted=c->accepted[i];++st->temporal_cells;}
  c->previous_raw[i]=(uint8_t)v;c->previous_guide[i]=c->guide[i];c->previous_rgb[i]=sample;c->accepted[i]=(uint8_t)accepted;
  if(accepted!=c->current[i])mark(c,i);
 }
 if(mode){
  if(mode&4)for(unsigned i=0;i<COMIC_CELLS;i++){
   unsigned x=i%120,y=i/120,u=c->accepted[y?i-120:i],d=c->accepted[y<119?i+120:i];
   unsigned l=c->accepted[x?i-1:i],r=c->accepted[x<119?i+1:i];
   if(u!=d&&l!=r&&(l==u||l==d||r==u||r==d))c->dirty[i]=1;
  }
  for(unsigned i=0;i<COMIC_CELLS;i++)if(c->dirty[i]){
   ++st->dirty_cells;unsigned cy=i/120,cx=i%120,x0=(cx*16+2)/3,x1=((cx+1)*16+2)/3;
   for(unsigned y=cy*3;y<cy*3+3;y++)for(unsigned x=x0;x<x1;x++){
    unsigned before=colour(palette,selected(c->current,i,x,y,corner));
    unsigned after=(mode&4)?antialias_base(c->accepted,palette,i,x,y):colour(palette,selected(c->accepted,i,x,y,corner));
    if(before!=after){result[y*640+x]=render_pixel(source[y*640+x],means[i],after);++st->written_pixels;}
   }
  }
 }
 if(trace){
  trace->source=source_id;trace->epoch=epoch;trace->mode=mode;
  trace->changed=st->spatial_cells+st->temporal_cells;trace->pixels=st->written_pixels;
  memcpy(trace->raw,c->current,COMIC_CELLS);memcpy(trace->clean,c->accepted,COMIC_CELLS);memcpy(trace->guide,c->guide,COMIC_CELLS);
 }
 c->palette_hash=hash;c->epoch=epoch;c->last_source=source_id;c->last_mode=mode;c->valid=mode!=0;
 return 0;
}
