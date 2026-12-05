// Hard palette reconstruction, scalar guidance, packed weak/strong ink masks.
module a2_render_external #(parameter integer FROM_AREA_MEAN=1,FAST_FIXED_PALETTE=1)(
 input wire clk,reset,start,corner_enable,input wire [31:0] input_base,output_base,index_base,palette_base,mean_base,
 input wire [79:0] scratch_q,input wire [127:0] result_q,
 output wire scratch_re,output wire [8:0] scratch_ra0,scratch_ra1,scratch_wa,output wire [3:0] scratch_we,output wire [79:0] scratch_wd,
 output wire result_we,output wire [7:0] result_wa,result_ra,output wire [127:0] result_wd,
 output reg done,output reg [7:0] error,output wire [5:0] debug_state,
 output wire cmd_valid,input wire cmd_ready,output wire cmd_write,output wire [31:0] cmd_addr,output wire [19:0] cmd_beats,
 input wire dma_done,input wire [3:0] dma_error,input wire [127:0] read_data,input wire read_valid,output wire read_ready,
 output wire [127:0] write_data,output wire write_valid,input wire write_ready
);
 localparam IDLE=0,VALID_CMD=1,VALIDATE=2,PAL_CMD=3,PAL_READ=4,PAL_BYTE=5,
 I_CMD=6,I_READ=7,I_ADDR=8,I_STORE=9,M_CMD=10,M_READ=11,M_ADDR=12,M_STORE=13,
 C_START=14,C_TAPS=15,C_DRAIN=16,C_WAIT=17,P_CMD=18,P_STREAM=19,P_DRAIN=20,
 W_CMD=21,W_WRITE=22,FINISH=23,FAIL=24,CW_CMD=25,CW_WRITE=26,DR_CMD=27,DR_READ=28,
 F_START=29,F_TAPS=30,F_DRAIN=31,F_MEAN=32,F_STORE=33,FW_CMD=34,FW_WRITE=35,
 V_INIT=36,V_TOP=37,V_BOTTOM=38,V_DONE=39,F_MEAN_WAIT=40,V_BLEND=41,V_STORE=42,
 CAN_CUR=43,CAN_SAVE=44,CAN_SCAN=45,CAN_CMP=46,CAN_NEXT=47,
 C2_START=48,C2_TAPS=49,C2_DRAIN=50,C3_START=51,C3_TAPS=52,C3_DRAIN=53,C_STORE=54,
 DR_UPPER=55,DR_DONE=56,MKW_CMD=57,MKW_WRITE=58,INV_START=59,INV_WAIT=60;
 reg[5:0]state;assign debug_state=state;reg[1:0]phase;
 reg[127:0]held;reg have;reg[3:0]byte_index;reg[1:0]word_index,palette_lane;
 reg[7:0]load_x;reg[6:0]load_y,semantic_y,cell_x;reg[2:0]load_slot,center_slot;
 reg[8:0]y;reg[1:0]sub_y;reg[9:0]validation_beat,input_x,output_x;reg[7:0]write_index;
 reg[15:0]pal_low;reg[5:0]palette_id,canon_scan;
 (* ram_style="block" *)reg[39:0]palettes[0:63];reg[39:0]palette_q;
 wire[31:0]mean_word=held[word_index*32+:32];wire[8:0]mean_rounded={1'b0,mean_word[27:20]}+mean_word[19];
 wire[9:0]sample_full=load_slot*10'd120+load_x;wire[8:0]sample_address=sample_full[9:1];
 function[2:0]next5(input[2:0]s);begin next5=s==4?0:s+1'b1;end endfunction
 function[2:0]next3(input[2:0]s);begin next3=s==2?0:s+1'b1;end endfunction
 reg[2:0]tap_dx,tap_dy;reg tap_valid,scan_valid,tap_half,tap_center,filter_valid,filter_center;
 reg[1:0]scan_kind;reg[2:0]tap_slot;reg[6:0]tap_x;reg signed[8:0]rx,ry;reg[4:0]rs;
 always @*begin
  rx=$signed({1'b0,cell_x})+$signed({1'b0,tap_dx})-2;
  ry=$signed({1'b0,semantic_y})+$signed({1'b0,tap_dy})-2;
  tap_x=rx<0?0:rx>119?119:rx;rs=center_slot+tap_dy+3;
  if(rs>=5)rs=rs-5;if(rs>=5)rs=rs-5;
  tap_slot=ry<0?0:ry>119?4:rs;
 end
 wire[9:0]tap_full=tap_slot*10'd120+tap_x;wire[8:0]tap_address=tap_full[9:1];
 wire[39:0]tap_sample=tap_half?scratch_q[79:40]:scratch_q[39:0];
 wire raw_scan=state==C_TAPS||state==C2_TAPS||state==C3_TAPS;
 wire[7:0]target_luma=tap_sample[31:24];
 wire[31:0]luma_rgb=state==PAL_BYTE?{8'd0,held[byte_index*8+:8],pal_low}:held[word_index*32+:32];
 wire[15:0]luma_full=luma_rgb[7:0]*16'd54+luma_rgb[15:8]*16'd183+luma_rgb[23:16]*16'd19+16'd128;
 wire[7:0]computed_luma=luma_full[15:8];
 wire coeff_valid,coeff_ready,post_valid;wire[16:0]coefficient;wire[10:0]post_quotient;wire[14:0]mean_numerator;
 wire[15:0]local_means;
 comic_local_mean core(.clk(clk),.reset(reset),.start(state==C_START),.sample_valid(tap_valid),.sample_ready(coeff_ready),.guide(tap_sample[39:32]),.target_luma(target_luma),.valid(coeff_valid),.means(local_means));
 reg coeff_seen;reg[7:0]min_y,max_y,mid_y,center_y,center_g;reg[5:0]min_id,max_id,mid_id,center_id;
 reg[4:0]mid_votes,mid_count;
 wire[7:0]palette_span=max_y-min_y;
 wire middle_eligible=({2'd0,target_luma-min_y}<<2)>{2'd0,palette_span}&&({2'd0,max_y-target_luma}<<2)>{2'd0,palette_span}&&target_luma>=min_y&&target_luma<=max_y;
 wire middle_used=mid_count>=4,quiet=palette_span<16;
 wire[8:0]mid_low_sum={1'b0,min_y}+mid_y+9'd1,mid_high_sum={1'b0,max_y}+mid_y+9'd1,binary_sum={1'b0,min_y}+max_y+9'd1;
 wire[7:0]low_threshold=middle_used?mid_low_sum[8:1]:binary_sum[8:1],high_threshold=middle_used?mid_high_sum[8:1]:binary_sum[8:1];
 wire[17:0]anchor_ids=quiet?{center_id,center_id,center_id}:{max_id,(middle_used?mid_id:min_id),min_id};
 wire[39:0]raw_descriptor;wire inverse_valid;
 comic_local_cut inverse(.clk(clk),.reset(reset),.start(state==INV_START),.means(local_means),.target_low(low_threshold),.target_high(high_threshold),.guide_center(center_g),.anchors(anchor_ids),.confidence(palette_span>=32),.valid(inverse_valid),.coefficient(raw_descriptor));
 reg[8:0]sa;reg[3:0]sw;reg[79:0]sd;
 always @*begin
  sa=0;sw=0;sd=0;
  if(state==I_STORE&&load_x<120)begin sa=sample_address;sw=load_x[0]?12:3;sd={8'd0,palette_q[37:30],18'd0,palette_q[29:24],8'd0,palette_q[37:30],18'd0,palette_q[29:24]};end
  if(state==M_STORE)begin sa=sample_address;sw=load_x[0]?8:2;sd[39:20]={mean_rounded[7:0],scratch_q[31:20]};sd[79:60]={mean_rounded[7:0],scratch_q[71:60]};end
  if(state==DR_READ&&read_valid)begin sa=load_slot*9'd60+load_x;sw=15;sd=read_data[79:0];end
 end
 assign scratch_wa=sa;assign scratch_we=sw;assign scratch_wd=sd;
 reg[6:0]fetch_column;reg fetch_initial;reg[39:0]top_coefficient,left_coefficient,right_coefficient,filtered_coefficient;reg coefficient_half;
 wire[2:0]top_slot=sub_y==0&&semantic_y!=0?(center_slot==0?2:center_slot-1'b1):center_slot;
 wire[2:0]bottom_slot=sub_y==2&&semantic_y!=119?next3(center_slot):center_slot;
 wire[9:0]vertical_full=10'd120*(state==V_TOP?top_slot:bottom_slot)+fetch_column;wire[8:0]vertical_address=vertical_full[9:1];
 wire[8:0]ra=state==M_ADDR?sample_address:raw_scan?tap_address:vertical_address;
 assign scratch_re=state==M_ADDR||raw_scan||state==V_TOP||state==V_BOTTOM;
 assign scratch_ra0=ra;assign scratch_ra1=ra;
 wire[39:0]cache_sample=coefficient_half?scratch_q[79:40]:scratch_q[39:0];
 reg[1:0]mean_field;
 wire[8:0]vertical_a=mean_field==0?top_coefficient[26:18]:top_coefficient[35:27];
 wire[8:0]vertical_b=mean_field==0?cache_sample[26:18]:cache_sample[35:27];
 wire signed[9:0]vertical_delta=$signed({1'b0,vertical_b})-$signed({1'b0,vertical_a});
 wire signed[11:0]vertical_weighted=sub_y==0?$signed(vertical_delta)+($signed(vertical_delta)<<<1):$signed(vertical_delta);
 wire signed[10:0]vertical_step=($signed(vertical_weighted)+12'sd2)>>>2;
 wire signed[10:0]vertical_value=sub_y==1?$signed({1'b0,vertical_a}):$signed({1'b0,vertical_a})+vertical_step;
 wire vertical_compatible=top_coefficient[17:0]==cache_sample[17:0];
 function[39:0]horizontal_mix(input[39:0]a,b,input[4:0]fraction);
  integer j;reg signed[9:0]av,bv,difference;reg signed[15:0]product,base,z;
  begin
   horizontal_mix=fraction>=16?b:a;
   if(a[17:0]==b[17:0])for(j=0;j<2;j=j+1)begin
    if(j==0)begin av=$signed({1'b0,a[26:18]});bv=$signed({1'b0,b[26:18]});end else begin av=$signed({1'b0,a[35:27]});bv=$signed({1'b0,b[35:27]});end
    difference=bv-av;product=difference*$signed({1'b0,fraction});base=$signed({av,5'b10000});z=(product+base)>>>5;
    if(j==0)horizontal_mix[26:18]=z[8:0];else horizontal_mix[35:27]=z[8:0];
   end
  end
 endfunction
 reg[4:0]horizontal_fraction;wire next_cell=horizontal_fraction>=26;
 reg signed[8:0]left_cell;wire signed[8:0]next_left=left_cell+9'sd1;
 wire row_clear=state==P_CMD&&cmd_ready;wire input_accept=state==P_STREAM&&have;
 reg valid0,last0,current_valid,flush_last,pixel_fire;reg[39:0]current_coefficient,pixel_coefficient;reg[4:0]fraction0;
 reg[7:0]luma0,previous_luma,current_luma,pixel_guide;
 wire[9:0]horizontal_sum={2'd0,previous_luma}+{1'b0,current_luma,1'b0}+{2'd0,luma0}+10'd2;
 wire[9:0]last_sum={2'd0,previous_luma}+{1'b0,current_luma,1'b0}+{2'd0,current_luma}+10'd2;
 always @(posedge clk)begin
  if(reset||row_clear)begin valid0<=0;current_valid<=0;pixel_fire<=0;flush_last<=0;last0<=0;end else begin
   valid0<=input_accept;pixel_fire<=0;
   if(input_accept)begin luma0<=computed_luma;last0<=input_x==639;fraction0<=horizontal_fraction;end
   if(valid0)begin
    if(current_valid)begin pixel_fire<=1;pixel_guide<=horizontal_sum[9:2];pixel_coefficient<=current_coefficient;end
    previous_luma<=current_valid?current_luma:luma0;current_luma<=luma0;current_coefficient<=horizontal_mix(left_coefficient,right_coefficient,fraction0);current_valid<=1;if(last0)flush_last<=1;
   end else if(flush_last)begin pixel_fire<=1;pixel_guide<=last_sum[9:2];pixel_coefficient<=current_coefficient;current_valid<=0;flush_last<=0;end
  end
 end
 wire pixel_valid,pixel_weak,pixel_strong;wire[5:0]pixel_class;reg pixel_done,weak_q,strong_q;
 comic_inverse_pixel pixels(.clk(clk),.reset(reset||row_clear),.valid_in(pixel_fire),.guide(pixel_guide),.coefficient(pixel_coefficient),.valid_out(pixel_valid),.class_id(pixel_class),.weak_ink(pixel_weak),.strong_ink(pixel_strong));
 wire[31:0]pixel_rgb={8'd0,palette_q[23:0]};reg[95:0]packed_rgb;
 reg[63:0]weak_shift,strong_shift;reg[3:0]mask_address;reg mask_pending;
 
 always @(posedge clk)begin
  if(reset||row_clear)begin pixel_done<=0;mask_pending<=0;weak_shift<=0;strong_shift<=0;end else begin
   pixel_done<=pixel_valid;mask_pending<=0;
   if(pixel_valid)begin weak_q<=pixel_weak;strong_q<=pixel_strong;end
   if(pixel_done)begin
    weak_shift<={weak_q,weak_shift[63:1]};strong_shift<={strong_q,strong_shift[63:1]};
    if(output_x[1:0]!=3)packed_rgb[output_x[1:0]*32+:32]<=pixel_rgb;
    if(output_x[5:0]==63)begin mask_address<=output_x[9:6];mask_pending<=1;end
   end
  end
 end
 wire store_raw=state==C_STORE;
 assign result_we=mask_pending||(store_raw&&cell_x[0])||(pixel_done&&output_x[1:0]==3);
 assign result_wa=mask_pending?8'd160+mask_address:store_raw?{2'd0,cell_x[6:1]}:output_x[9:2];
 assign result_wd=mask_pending?{strong_shift,weak_shift}:store_raw?{48'd0,raw_descriptor,top_coefficient}:{pixel_rgb,packed_rgb};
 assign write_valid=state==W_WRITE||state==CW_WRITE||state==MKW_WRITE;assign write_data=result_q;
 assign result_ra=(state==MKW_CMD||state==MKW_WRITE?8'd160:8'd0)+(write_valid?write_index+{7'd0,write_valid&&write_ready}:8'd0);
 assign cmd_valid=state==VALID_CMD||state==PAL_CMD||state==I_CMD||state==M_CMD||state==P_CMD||state==W_CMD||state==CW_CMD||state==DR_CMD||state==MKW_CMD;
 assign cmd_write=state==W_CMD||state==CW_CMD||state==MKW_CMD;
 wire temporary_command=state==DR_CMD||state==CW_CMD;
 wire[6:0]temporary_row=state==DR_CMD?load_y:semantic_y;
 wire[18:0]temporary_offset=temporary_row*19'd960+19'h48400;
 wire[31:0]address_base=state==PAL_CMD?palette_base:state==M_CMD?mean_base:state==P_CMD?input_base:state==W_CMD?output_base:index_base;
 wire[19:0]address_offset=(state==VALID_CMD||state==PAL_CMD)?20'd0:state==I_CMD?{6'd0,load_y,7'd0}:state==M_CMD?load_y*20'd480:temporary_command?{1'b0,temporary_offset}:state==MKW_CMD?20'h68000+y*20'd160:y*20'd2560;
 assign cmd_addr=address_base+{12'd0,address_offset};
 assign cmd_beats=state==VALID_CMD?20'd960:state==PAL_CMD?20'd12:state==I_CMD?20'd8:state==M_CMD?20'd30:(state==DR_CMD||state==CW_CMD)?20'd60:state==MKW_CMD?20'd10:20'd160;
 assign read_ready=state==VALIDATE||state==DR_READ||((state==PAL_READ||state==I_READ||state==M_READ||state==P_STREAM)&&!have);
 reg dr_done_seen;integer k;
 wire palette_write=(state==PAL_BYTE&&palette_lane==2)||(state==CAN_CMP&&palette_q[23:0]==held[23:0]);
 wire[39:0]palette_wd=state==PAL_BYTE?{2'd0,computed_luma,palette_id,held[byte_index*8+:8],pal_low}:{2'd0,held[37:30],palette_q[29:24],held[23:0]};
 wire palette_read=state==I_ADDR||state==CAN_CUR||state==CAN_SCAN||pixel_valid;
 wire[5:0]palette_ra=state==I_ADDR?held[byte_index*8+:6]:state==CAN_CUR?palette_id:state==CAN_SCAN?canon_scan:pixel_class;
 always @(posedge clk)begin
  if(palette_write)palettes[palette_id]<=palette_wd;
  if(palette_read)palette_q<=palettes[palette_ra];
  if(reset)begin state<=IDLE;done<=0;error<=0;have<=0;tap_valid<=0;scan_valid<=0;filter_valid<=0;coeff_seen<=0;dr_done_seen<=0;end else begin
   done<=0;tap_valid<=state==C_TAPS;scan_valid<=raw_scan;filter_valid<=state==F_TAPS;
   if(raw_scan)begin tap_half<=tap_x[0];tap_center<=tap_dx==2&&tap_dy==2;scan_kind<=state==C_TAPS?0:state==C2_TAPS?1:2;end
   if(state==V_TOP||state==V_BOTTOM)coefficient_half<=vertical_full[0];
   if(coeff_valid)coeff_seen<=1;
   if(scan_valid)begin
    if(scan_kind==0)begin
     if(target_luma<min_y||(tap_center&&target_luma==min_y))begin min_y<=target_luma;min_id<=tap_sample[5:0];end
     if(target_luma>max_y||(tap_center&&target_luma==max_y))begin max_y<=target_luma;max_id<=tap_sample[5:0];end
     if(tap_center)begin center_id<=tap_sample[5:0];center_g<=tap_sample[39:32];center_y<=target_luma;end
    end else if(scan_kind==1&&middle_eligible)begin
     if(mid_votes==0)begin mid_id<=tap_sample[5:0];mid_y<=target_luma;mid_votes<=1;end else if(mid_id==tap_sample[5:0])mid_votes<=mid_votes+1'b1;else mid_votes<=mid_votes-1'b1;
    end else if(scan_kind==2&&middle_eligible&&mid_id==tap_sample[5:0])mid_count<=mid_count+1'b1;
   end
   if(store_raw&&!cell_x[0])top_coefficient<=raw_descriptor;
   if(read_valid&&read_ready&&state!=VALIDATE)begin held<=read_data;have<=1;end
   if(dma_done&&(state==DR_READ||state==DR_UPPER))dr_done_seen<=1;
   if(pixel_done)output_x<=output_x+1'b1;
`ifdef VERILATOR
   if(mask_pending&&pixel_done&&output_x[1:0]==3)$fatal(1,"mask/RGB RAM write collision");
`endif
   case(state)
    IDLE:if(start)begin error<=0;have<=0;validation_beat<=0;y<=0;sub_y<=0;semantic_y<=0;center_slot<=0;load_y<=0;load_slot<=0;phase<=0;if(|{input_base[3:0],output_base[3:0],index_base[3:0],palette_base[3:0],mean_base[3:0]})begin error<=8'hd1;state<=FAIL;end else state<=VALID_CMD;end
    VALID_CMD:if(cmd_ready)state<=VALIDATE;
    VALIDATE:begin if(read_valid)begin for(k=0;k<16;k=k+1)if((validation_beat[2:0]!=7||k<8)&&read_data[k*8+6+:2]!=0)error<=8'hd2;validation_beat<=validation_beat+1'b1;end if(dma_done)if(error!=0)state<=FAIL;else begin palette_lane<=0;palette_id<=0;state<=PAL_CMD;end end
    PAL_CMD:if(cmd_ready)begin have<=0;state<=PAL_READ;end
    PAL_READ:if(have)begin byte_index<=0;state<=PAL_BYTE;end
    PAL_BYTE:begin
     if(palette_lane==2)begin palette_lane<=0;palette_id<=palette_id+1'b1;end else begin pal_low[palette_lane*8+:8]<=held[byte_index*8+:8];palette_lane<=palette_lane+1'b1;end
     if(byte_index==15)begin have<=0;if(palette_id==63&&palette_lane==2)begin palette_id<=1;state<=CAN_CUR;end else state<=PAL_READ;end else byte_index<=byte_index+1'b1;
    end
    CAN_CUR:state<=CAN_SAVE;
    CAN_SAVE:begin held[39:0]<=palette_q;canon_scan<=0;state<=CAN_SCAN;end
    CAN_SCAN:state<=CAN_CMP;
    CAN_CMP:if(palette_q[23:0]==held[23:0]||canon_scan==palette_id-1'b1)state<=CAN_NEXT;else begin canon_scan<=canon_scan+1'b1;state<=CAN_SCAN;end
    CAN_NEXT:if(palette_id==63)state<=I_CMD;else begin palette_id<=palette_id+1'b1;state<=CAN_CUR;end
    I_CMD:if(cmd_ready)begin load_x<=0;have<=0;state<=I_READ;end
    I_READ:if(have)begin byte_index<=0;state<=I_ADDR;end
    I_ADDR:state<=I_STORE;
    I_STORE:begin load_x<=load_x+1'b1;if(byte_index==15)begin have<=0;state<=load_x==127?M_CMD:I_READ;end else begin byte_index<=byte_index+1'b1;state<=I_ADDR;end end
    M_CMD:if(cmd_ready)begin load_x<=0;have<=0;state<=M_READ;end
    M_READ:if(have)begin word_index<=0;state<=M_ADDR;end
    M_ADDR:state<=M_STORE;
    M_STORE:if(mean_word>32'd267386880)begin error<=8'hd4;state<=FAIL;end else begin
     load_x<=load_x+1'b1;if(word_index==3)begin have<=0;if(load_x==119)begin if(load_y<2)begin load_y<=load_y+1'b1;load_slot<=next5(load_slot);state<=I_CMD;end else begin cell_x<=0;state<=C_START;end end else state<=M_READ;end else begin word_index<=word_index+1'b1;state<=M_ADDR;end
    end
    C_START:begin tap_dx<=0;tap_dy<=0;min_y<=255;max_y<=0;min_id<=0;max_id<=0;coeff_seen<=0;state<=C_TAPS;end
    C_TAPS,C2_TAPS,C3_TAPS:begin
     if(tap_dx==4)begin tap_dx<=0;if(tap_dy==4)state<=state==C_TAPS?C_DRAIN:state==C2_TAPS?C2_DRAIN:C3_DRAIN;else tap_dy<=tap_dy+1'b1;end else tap_dx<=tap_dx+1'b1;
    end
    C_DRAIN:state<=C2_START;
    C2_START:begin tap_dx<=0;tap_dy<=0;mid_votes<=0;mid_id<=center_id;mid_y<=center_y;state<=C2_TAPS;end
    C2_DRAIN:state<=C3_START;
    C3_START:begin tap_dx<=0;tap_dy<=0;mid_count<=0;state<=C3_TAPS;end
    C3_DRAIN:state<=C_WAIT;
    C_WAIT:if(coeff_seen||coeff_valid)state<=INV_START;
    INV_START:state<=INV_WAIT;
    INV_WAIT:if(inverse_valid)state<=C_STORE;
    C_STORE:if(cell_x==119)state<=CW_CMD;else begin cell_x<=cell_x+1'b1;state<=C_START;end
    CW_CMD:if(cmd_ready)begin write_index<=0;state<=CW_WRITE;end
    CW_WRITE:if(write_valid&&write_ready)write_index<=write_index+1'b1;
    DR_CMD:if(cmd_ready)begin load_x<=0;dr_done_seen<=0;state<=DR_READ;end
    DR_READ:begin
     if(read_valid)load_x<=load_x+1'b1;
     if(dma_done)begin if(load_y<1)begin load_y<=load_y+1'b1;load_slot<=load_slot+1'b1;state<=DR_CMD;end else state<=V_INIT;end
    end
    V_INIT:begin fetch_column<=0;fetch_initial<=1;left_cell<=-9'sd1;state<=V_TOP;end
    V_TOP:state<=V_BOTTOM;
    V_BOTTOM:begin top_coefficient<=cache_sample;state<=V_DONE;end
    V_DONE:begin filtered_coefficient<=sub_y==0?cache_sample:top_coefficient;mean_field<=0;state<=V_BLEND;end
    V_BLEND:begin
     if(vertical_compatible)begin if(mean_field==0)filtered_coefficient[26:18]<=vertical_value[8:0];else filtered_coefficient[35:27]<=vertical_value[8:0];end
     if(mean_field==1)state<=V_STORE;else mean_field<=1;
    end
    V_STORE:begin right_coefficient<=filtered_coefficient;if(fetch_initial)left_coefficient<=filtered_coefficient;else left_coefficient<=right_coefficient;state<=fetch_initial?P_CMD:P_STREAM;end
    P_CMD:if(cmd_ready)begin horizontal_fraction<=19;have<=0;input_x<=0;output_x<=0;word_index<=0;state<=P_STREAM;end
    P_STREAM:if(input_accept)begin
     horizontal_fraction<=horizontal_fraction+5'd6;input_x<=input_x+1'b1;
     if(word_index==3)begin have<=0;word_index<=0;end else word_index<=word_index+1'b1;
     if(input_x==639)state<=P_DRAIN;else if(next_cell)begin left_cell<=next_left;fetch_column<=next_left>=118?119:next_left+1'b1;fetch_initial<=0;state<=V_TOP;end
    end
    P_DRAIN:if(pixel_done&&output_x==639)state<=W_CMD;
    W_CMD:if(cmd_ready)begin write_index<=0;state<=W_WRITE;end
    W_WRITE:begin if(write_valid&&write_ready)write_index<=write_index+1'b1;if(dma_done)state<=MKW_CMD;end
    MKW_CMD:if(cmd_ready)begin write_index<=0;state<=MKW_WRITE;end
    MKW_WRITE:if(write_valid&&write_ready)write_index<=write_index+1'b1;
    FINISH:begin done<=1;state<=IDLE;end
    FAIL:begin done<=1;state<=IDLE;end
    default:begin error<=8'hdf;state<=FAIL;end
   endcase
   if(dma_done&&state==CW_WRITE)begin
    if(semantic_y==119)begin phase<=1;semantic_y<=0;center_slot<=0;load_y<=0;load_slot<=0;state<=DR_CMD;end else begin
     semantic_y<=semantic_y+1'b1;center_slot<=next5(center_slot);cell_x<=0;
     if(semantic_y<117)begin load_y<=semantic_y+3;load_slot<=next5(load_slot);state<=I_CMD;end else state<=C_START;
    end
   end
   if(dma_done&&state==MKW_WRITE)begin
    if(y==359)state<=FINISH;else begin y<=y+1'b1;if(sub_y!=2)begin sub_y<=sub_y+1'b1;state<=V_INIT;end else begin sub_y<=0;semantic_y<=semantic_y+1'b1;center_slot<=next3(center_slot);cell_x<=0;if(semantic_y<118)begin load_y<=semantic_y+2;load_slot<=next3(load_slot);state<=DR_CMD;end else state<=V_INIT;end end
   end
   if(dma_done&&dma_error!=0)begin error<=8'hd3;state<=FAIL;end
  end
 end
endmodule
