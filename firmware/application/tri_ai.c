#include "tri_ai.h"
#include <string.h>
#include <stdio.h>
uint32_t tri_ai_crc(const uint8_t*p,unsigned n){uint32_t c=0xffffffffu;unsigned i,b;for(i=0;i<n;i++){c^=p[i];for(b=0;b<8;b++)c=(c>>1)^(0xedb88320u&(0u-(c&1u)));}return ~c;}
static uint32_t le32(const uint8_t*p){return (uint32_t)p[0]|((uint32_t)p[1]<<8)|((uint32_t)p[2]<<16)|((uint32_t)p[3]<<24);}
static int hex(char c){return c>='0'&&c<='9'?c-'0':c>='a'&&c<='f'?c-'a'+10:c>='A'&&c<='F'?c-'A'+10:-1;}
static unsigned bytes(unsigned m){return m==0?256:m==1?160:196;}
static uint8_t* active_data(struct tri_ai*a,unsigned m){return m==0?a->ink:m==1?a->grid:a->a2;}
static int valid(unsigned m,const uint8_t*p){unsigned i,axis,start,end,groups;
 if(m==0){for(i=0;i<256;i++)if((i&&p[i]<p[i-1])||(int)p[i]-(int)i>64||(int)i-(int)p[i]>64)return 0;return 1;}
 if(m==1){for(axis=0;axis<2;axis++){start=groups=0;while(start<80){end=start+1;while(end<80&&p[axis*80+end]==p[axis*80+start])end++;if(end-start>16||p[axis*80+start]!=start+(end-start-1)/2)return 0;start=end;groups++;}if(groups<5||groups>80)return 0;}return 1;}
 {int n=(int16_t)((unsigned)p[192]|((unsigned)p[193]<<8)),s=(int16_t)((unsigned)p[194]|((unsigned)p[195]<<8)),delta=n-1935;return delta>=-1024&&delta<=1024&&delta%512==0&&s-5635==delta;}
}
void tri_ai_init(struct tri_ai*a,const uint8_t*palette,const uint8_t*thresholds){unsigned i;memset(a,0,sizeof(*a));for(i=0;i<160;i++)a->grid[i]=i%80;for(i=0;i<256;i++)a->ink[i]=i;memcpy(a->a2,palette,192);memcpy(a->a2+192,thresholds,4);for(i=0;i<3;i++){a->active[i].crc=tri_ai_crc(active_data(a,i),bytes(i));a->active[i].epoch=0xffffffffu;}}
static void event(tri_ai_emit emit,void*ctx,unsigned m,const char*stage,uint32_t id,uint32_t epoch,uint32_t crc,uint32_t source){char s[160];const char*prefix=m==0?"INK_":m==1?"CONFIG_":"A2_";if(m==1&&!strcmp(stage,"FRAME_PUBLISHED"))prefix="";snprintf(s,sizeof(s),"%s%s id=%lu epoch=%lu crc=%08lx source=%lu",prefix,stage,(unsigned long)id,(unsigned long)epoch,(unsigned long)crc,(unsigned long)source);if(emit)emit(ctx,s);}
int tri_ai_receive(struct tri_ai*a,unsigned char ch,uint32_t epoch,int busy,uint32_t source,tri_ai_emit emit,void*ctx){
 uint8_t p[264];uint32_t checksum=0;unsigned m,n,i;int x,y;
 if(!a->receiving){if(ch!='@')return 0;a->receiving=1;a->discard=0;a->length=0;return 1;}
 if(ch=='@'){a->discard=0;a->length=0;return 1;}if(ch=='\r')return 1;
 if(ch!='\n'){if(a->length<sizeof(a->line))a->line[a->length++]=(char)ch;else a->discard=1;return 1;}
 a->receiving=0;
 if(a->discard||a->length<2)return -1;
 if(a->line[0]=='I')m=0;else if(a->line[0]=='G')m=1;else if(a->line[0]=='A')m=2;else return -1;
 n=bytes(m)+8;if(a->length!=2*n+11||a->line[1]!=' '||a->line[2+2*n]!=' ')return -1;
 for(i=0;i<n;i++){x=hex(a->line[2+2*i]);y=hex(a->line[3+2*i]);if(x<0||y<0)return -1;p[i]=(uint8_t)((x<<4)|y);}
 for(i=3+2*n;i<11+2*n;i++){x=hex(a->line[i]);if(x<0)return -1;checksum=(checksum<<4)|(unsigned)x;}
 if(checksum!=tri_ai_crc(p,n))return -2;if(!le32(p)||!valid(m,p+8))return -3;
 if(a->pending||busy)return -5;if(le32(p+4)!=epoch)return -4;
 memcpy(a->packet,p+8,n-8);a->packet_model=m;a->packet_length=n-8;a->packet_id=le32(p);a->packet_epoch=le32(p+4);a->packet_crc=tri_ai_crc(p+8,n-8);a->pending=1;
 event(emit,ctx,m,"ACK",a->packet_id,epoch,a->packet_crc,source);return (int)m+2;
}
int tri_ai_activate(struct tri_ai*a,unsigned m,uint32_t epoch,int owned,tri_ai_apply apply,void*ctx,tri_ai_emit emit,void*ec){
 const uint8_t*p;int installing;
 if(m>2||!apply)return -7;if(!owned)return -5;
 if(a->pending&&(a->packet_model!=m||epoch!=a->packet_epoch+1u))return -4;
 installing=a->pending!=0;p=installing?a->packet:active_data(a,m);
 if(apply(ctx,m,p,bytes(m)))return -7;
 if(installing){memcpy(active_data(a,m),p,bytes(m));a->active[m].id=a->packet_id;a->active[m].crc=a->packet_crc;a->pending=0;}
 a->active[m].epoch=epoch;a->active[m].reported=0;
 if(installing)event(emit,ec,m,"APPLIED",a->active[m].id,epoch,a->active[m].crc,0);
 return 0;
}
void tri_ai_published(struct tri_ai*a,unsigned m,uint32_t epoch,uint32_t source,tri_ai_emit emit,void*ec){if(m>2||a->active[m].reported||a->active[m].epoch!=epoch)return;event(emit,ec,m,"FRAME_PUBLISHED",a->active[m].id,epoch,a->active[m].crc,source);a->active[m].reported=1;}
void tri_ai_status(const struct tri_ai*a,unsigned m,tri_ai_emit emit,void*ec){char s[100];if(m>2)return;snprintf(s,sizeof(s),"%s_STATUS cfg=%lu crc=%08lx",m==0?"INK":m==1?"GRID":"A2",(unsigned long)a->active[m].id,(unsigned long)a->active[m].crc);if(emit)emit(ec,s);}
void tri_ai_cancel(struct tri_ai*a,tri_ai_emit emit,void*ec){if(a->pending){a->pending=0;if(emit)emit(ec,"CONFIG_ERR code=-5");}}
