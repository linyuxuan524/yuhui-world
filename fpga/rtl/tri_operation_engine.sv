// Scheme-B owned scheduler. Parameter kinds: 1 Grid Conv, 2 Grid Add,
// 3 Ink Conv, 4 Ink Q31 Add, 5 native A2 A16/Q34 Conv,
// 6/7 native Add, 8 logical12+24 concat, 9 signed64-class argmax (OP_CLIP).
// Native INT8 grid80 operation scheduler.
//
// Convolution rows are fetched once into the three-row cache.  A layer-local
// weight cache then feeds the shared 64-MAC standard/depthwise tile while a
// 128-beat output FIFO coalesces C8 vectors into 64-beat DDR writes. Clip and
// Resize descriptors folded by the runtime compiler complete without traffic.
module v8_operation_engine_int8 #(parameter integer DEPTHWISE_ROWS=3, DEPTHWISE_COLUMNS=2,
 parameter integer ADD_CHUNK_BEATS=320, CONV_FIFO_BEATS=128, CONV_WRITE_BEATS=64)(
 input wire clk,reset,
 input wire tone_enable,output wire tone_live_enable,output wire [23:0] tone_live_rgb,input wire [23:0] tone_live_output,input wire [6:0] operation,
 input wire descriptor_valid,output wire descriptor_ready,
 input wire [127:0] descriptor_data,input wire [3:0] descriptor_beat,
 input wire descriptor_first,descriptor_last,
 input wire [31:0] active_input_base,active_scratch_base,active_weights_base,
 input wire [31:0] active_biases_base,active_parameters_base,active_result_base,
 output reg operation_done,output reg [7:0] operation_error,
 output wire [5:0] debug_state,output wire [7:0] phase_debug,
 output wire cmd_valid,input wire cmd_ready,output wire cmd_write,
 output wire [31:0] cmd_addr,output wire [19:0] cmd_beats,
 input wire dma_done,input wire [3:0] dma_error,
 input wire [127:0] read_data,input wire read_valid,output wire read_ready,
 output wire [127:0] write_data,output wire write_valid,input wire write_ready
);
 localparam OP_CONV=4'd1,OP_CLIP=4'd2,OP_ADD=4'd3,OP_RESIZE=4'd6,OP_INK_INPUT=4'd7,OP_DILATE=4'd8,OP_ERODE=4'd9,OP_AREA=4'd12,OP_BEGIN=4'd13;
 localparam S_IDLE=6'd0,S_DESC=6'd1,S_CHECK=6'd2,
  S_PARAM_CMD=6'd3,S_PARAM_READ=6'd4,S_DISPATCH=6'd5,
  S_WEIGHT_CMD=6'd6,S_WEIGHT_READ=6'd7,S_BIAS_CMD=6'd8,S_BIAS_READ=6'd9,
  S_LAYER_INIT=6'd10,S_ROW_CHECK=6'd11,S_ROW_START=6'd12,S_ROW_CMD=6'd13,
  S_ROW_READ=6'd14,S_RUN=6'd15,S_ROW_DRAIN=6'd16,
  S_ADD_A_CMD=6'd17,S_ADD_A_READ=6'd18,S_ADD_B_CMD=6'd19,S_ADD_B_READ=6'd20,
  S_ADD_CALC=6'd21,S_ADD_W_CMD=6'd22,S_ADD_WRITE=6'd23,
  S_FINISH=6'd24,S_FAIL=6'd25,S_ADD_DRAIN=6'd26,
  S_STEM_READ=6'd27,S_STEM_APPEND=6'd28,S_STEM_WRITE=6'd29,
  S_ARG_RUN=6'd30,S_ARG_DRAIN=6'd31,S_ARG_PACK=6'd32,
  S_SEM_START=6'd33,S_SEM_RUN=6'd34,S_FUSE_START=6'd35,S_FUSE_RUN=6'd36,S_MORPH_START=6'd37,S_MORPH_RUN=6'd38,S_AREA_START=6'd39,S_AREA_RUN=6'd40,S_BEGIN_START=6'd41,S_BEGIN_RUN=6'd42,S_RES_START=6'd43,S_RES_RUN=6'd44,S_RENDER_START=6'd45,S_RENDER_RUN=6'd46,S_ROW_GEOMETRY=6'd47;
 localparam W_IDLE=2'd0,W_CMD=2'd1,W_DATA=2'd2;

 reg [5:0] state;reg [1:0] writer_state;
 assign debug_state=state;
reg [31:0] desc[0:51];
wire [3:0] opcode=desc[3][3:0];
wire native_a16=desc[12][6];
reg [2:0] slice_block,row_load_block;
wire [2:0] coefficient_read_block;
reg add_fetch_valid,add_fetch_high;
wire begin_active=state==S_BEGIN_RUN;
wire [7:0] begin_result_waddr,begin_result_raddr;
wire [7:0] area_cache_waddr,area_cache_araddr,area_cache_braddr,area_result_waddr,area_result_raddr;
 wire area_active;assign area_active=state==S_AREA_RUN;

 reg [31:0] leased_render_destination;reg leased_render_destination_known;
 always @*begin
  leased_render_destination=0;leased_render_destination_known=1;
  case(desc[5])
   32'h00600000:leased_render_destination=32'h00600000;
   32'h01600000:leased_render_destination=32'h01600000;
   32'h02800000:leased_render_destination=32'h02800000;
   32'h02a00000:leased_render_destination=32'h02a00000;
   32'h02c00000:leased_render_destination=32'h02c00000;
   default:leased_render_destination_known=0;
  endcase
 end
 wire render_active=state==S_RENDER_START||state==S_RENDER_RUN;
 wire render_done,render_cv,render_cw,render_rr,render_wv,render_sre,render_result_we;wire [7:0] render_error,render_result_ra,render_result_wa;wire [31:0] render_ca;wire [19:0] render_cb;wire [127:0] render_wd,render_result_wd;wire [79:0] render_sq,render_swd;wire [8:0] render_sra0,render_sra1,render_swa;wire [3:0] render_swe;
 wire native_bias_bad;wire [24:0] frame_threshold;reg frame_begin_valid;reg frame_mean_valid;
 wire [24:0] selected_morph_threshold=desc[48]==0?frame_threshold:desc[48][24:0];
 wire res_add_low;reg res_add_high;wire [127:0] res_add_skip;
 wire res_profile_load;wire [2:0] res_profile_beat;wire [127:0] res_profile_data;
 wire [127:0] coefficient_write_data=res_profile_load?res_profile_data:read_data;
 wire res_active=state==S_RES_START||state==S_RES_RUN;
 wire res_done,res_cv,res_cw,res_rr,res_wv,res_row_re,res_row_we,res_dw_re,res_dw_we,res_weight_re,res_weight_we,res_out_we;
 wire [7:0] res_error,res_out_ra;wire [31:0] res_ca;wire [19:0] res_cb;wire [127:0] res_wd,res_row_wd,res_dw_wd,res_weight_wd,res_out_wd,res_rowq0,res_rowq1,res_rowq2;
 wire [8:0] res_row_ra,res_row_wa,res_dw_ra,res_dw_wa;wire [1:0] res_row_slot;wire [5:0] res_weight_ra;wire [7:0] res_weight_wa;wire [7:0] res_out_wa;reg res_dw_bank;
 wire res_mac_valid,res_mac_first,res_mac_last,res_mac_pw;wire [127:0] res_mac_a,res_mac_a1,res_mac_a2;wire [511:0] res_mac_weight,res_mac_bias;wire [255:0] res_mac_multiplier;wire [63:0] res_mac_shift;wire [7:0] res_mac_mask;
 assign res_out_we=1'b0;
 always @(posedge clk)if(reset)res_add_high<=0;else res_add_high<=res_add_low;
 always @(posedge clk)if(res_dw_re)res_dw_bank<=res_dw_ra[8];

 wire certificate_ready,certificate_valid,certificate_pass;
 a2_program_certificate certificate(.clk(clk),.reset(reset),.valid(descriptor_valid),.first(descriptor_first),.last(descriptor_last),.beat(descriptor_beat),.data(descriptor_data),.ready(certificate_ready),.result_valid(certificate_valid),.result_pass(certificate_pass));
 // Wire format remains 64 words; only the first 52 are subsequently used.
 // The sequencer supplies each beat once, in order, with first/last markers.
 
 reg descriptor_upper_nonzero;
 reg descriptor_common_bad,geometry0_upper_bad,geometry1_upper_bad;
 wire geometry0_beat_bad=
  (descriptor_beat==2&&(|{descriptor_data[31:11],descriptor_data[63:42],descriptor_data[95:75]}))||
  (descriptor_beat==7&&(|descriptor_data[95:70]))||
  (descriptor_beat==8&&(|{descriptor_data[95:75],descriptor_data[127:106]}))||
  (descriptor_beat==9&&(|descriptor_data[31:11]));
 wire geometry1_beat_bad=
  (descriptor_beat==10&&(|{descriptor_data[95:75],descriptor_data[127:106]}))||
  (descriptor_beat==11&&(|descriptor_data[31:11]));
 genvar descriptor_word;
 generate for(descriptor_word=0;descriptor_word<52;descriptor_word=descriptor_word+1)begin: held_descriptor_words
  // OR domain is exhaustive over the frozen allowlist. CRC remains raw.
  localparam [31:0] WORD_MASK=descriptor_word==0?32'h384f3756:descriptor_word==1?32'h00000002:descriptor_word==2?32'h0000007f:descriptor_word==3?32'h0000000f:descriptor_word==4?32'h5b777277:descriptor_word==5?32'hffffffff:descriptor_word==6?32'h003fff80:descriptor_word==7?32'h00000001:descriptor_word==8?32'h0000007f:descriptor_word==9?32'h000001ff:descriptor_word==10?32'h000003fc:descriptor_word==11?32'h00000000:descriptor_word==12?32'h00000fff:descriptor_word==13?32'h0000007b:descriptor_word==14?32'h00000003:descriptor_word==15?32'h00000003:descriptor_word==16?32'h00000003:descriptor_word==17?32'h00000003:descriptor_word==18?32'h00000001:descriptor_word==19?32'h00000001:descriptor_word==20?32'h0001fff0:descriptor_word==21?32'h00003ff0:descriptor_word==22?32'h00001fe0:descriptor_word==23?32'h000003e0:descriptor_word==24?32'h00003fff:descriptor_word==25?32'h000003ef:descriptor_word==26?32'h003fff80:descriptor_word==27?32'h00fffe80:descriptor_word==28?32'h00000000:descriptor_word==29?32'h00000002:descriptor_word==30?32'h0000000f:descriptor_word==31?32'h002fffc0:descriptor_word==32?32'h003fff80:descriptor_word==33?32'h001fff80:descriptor_word==34?32'h0000007f:descriptor_word==35?32'h000001ff:descriptor_word==36?32'h000003fc:descriptor_word==37?32'h00003fe0:descriptor_word==38?32'h00000000:descriptor_word==39?32'h00000f02:descriptor_word==40?32'h003fff80:descriptor_word==41?32'h000fff80:descriptor_word==42?32'h0000007f:descriptor_word==43?32'h000000ff:descriptor_word==44?32'h000001fc:descriptor_word==45?32'h00001fc0:descriptor_word==46?32'h00000000:descriptor_word==47?32'h00000402:descriptor_word==48?32'hffffffff:descriptor_word==49?32'h00003c00:descriptor_word==50?32'h00000100:descriptor_word==51?32'h00003c00:32'hffffffff;
  always @(posedge clk)
   if(descriptor_valid&&descriptor_ready&&descriptor_beat==descriptor_word/4)
    desc[descriptor_word]<=descriptor_data[(descriptor_word%4)*32+:32]&WORD_MASK;
 end endgenerate
 reg area_reserved_nonzero;
 wire area_reserved_beat_nonzero=
  (descriptor_beat==1&&(|{descriptor_data[127:96],descriptor_data[31:0]}))||
  (descriptor_beat==2&&(|descriptor_data[127:96]))||
  ((descriptor_beat==3||descriptor_beat==4||descriptor_beat==5||descriptor_beat==6||
    descriptor_beat==11||descriptor_beat==12)&&(|descriptor_data))||
  (descriptor_beat==7&&(|{descriptor_data[127:96],descriptor_data[31:0]}))||
  (descriptor_beat==9&&(|descriptor_data[95:64]))||
  (descriptor_beat==10&&(|descriptor_data[127:64]));
 reg morph_reserved_nonzero;
 wire morph_reserved_beat_nonzero=
  (descriptor_beat==1&&(|{descriptor_data[127:96],descriptor_data[31:0]}))||
  (descriptor_beat==2&&(|descriptor_data[127:96]))||
  ((descriptor_beat==3||descriptor_beat==4||descriptor_beat==5||descriptor_beat==6||
    descriptor_beat==10||descriptor_beat==11)&&(|descriptor_data))||
  (descriptor_beat==7&&(|{descriptor_data[127:96],descriptor_data[31:0]}))||
  (descriptor_beat==9&&(|descriptor_data[95:64]))||
  (descriptor_beat==12&&(|descriptor_data[127:32]));
 reg [9:0] parameter_beat,weight_beat,bias_beat;
 reg [3:0] parameter_kind;reg [7:0] parameter_item;
 reg parameter_bad;

 // At most eight output C8 blocks and 64 standard 8x8 tiles occur in grid80.
 reg [63:0] depthwise_tiles[0:71];
 // Three independent synchronous weight banks avoid synthesizing three
 // dynamic read ports on one small array into thousands of LUTs/FFs.
 reg [2:0] dw_load_block;reg [1:0] dw_load_y,dw_load_x;
 // Shared parallel RAM bias storage:one synchronous bank per lane.
 // Multipliers share one packed synchronous RAM, avoiding lane padding.
 reg [127:0] multiplier_high;
 reg [127:0] multiplier_low;
 reg signed [8:0] conv_input_zero[0:7],conv_output_zero[0:7];
 reg [7:0] conv_lane_mask[0:7];
 reg signed [7:0] conv_clip_min[0:7],conv_clip_max[0:7];

 reg [30:0] add_multiplier_a,add_multiplier_b;
 reg [5:0] add_shift;
 reg signed [7:0] add_zero_a,add_zero_b,add_zero_output;
 reg signed [7:0] add_clip_min,add_clip_max;
 reg [31:0] ink_multiplier_a,ink_multiplier_b,ink_multiplier_o;
 reg signed [7:0] ink_shift_a,ink_shift_b,ink_shift_o;
 reg [7:0] ink_left_shift;
 wire ink_add=opcode==OP_ADD&&parameter_kind==4;
 wire a2_add=opcode==OP_ADD&&native_a16&&(parameter_kind==6||parameter_kind==7);
 wire a2_concat=1'b0; // Frozen logical concat is a1x1 input view.
 wire gather_pw_next=opcode==OP_CONV&&desc[4]==32'h43475057;
 reg gather_pw;
 // Descriptor beats settle before S_CHECK and every DMA consumer.
 always @(posedge clk)if(reset)gather_pw<=0;else gather_pw<=gather_pw_next;
 wire a2_argmax=1'b0; // ABI2 consumes the64-class head directly.
 wire fused_head,head_take;
 wire a2_semantic=opcode==OP_CLIP&&native_a16&&parameter_kind==10;
 wire a2_fusion=opcode==OP_CLIP&&native_a16&&parameter_kind==11;
 reg [31:0] fusion_thresholds;
 wire concat_needs_b=slice_block!=0&&slice_block!=4;
 localparam I_IDLE=3'd0,I_SEND_A=3'd1,I_WAIT_A=3'd2,I_SEND_B=3'd3,
            I_WAIT_B=3'd4,I_SEND_O=3'd5,I_WAIT_O=3'd6,I_FAST_O=3'd7;
 reg [2:0] ink_state;
 reg [255:0] ink_a,ink_b,ink_scaled_a,ink_sum;
 reg [7:0] ink_mask;
 // Frozen Add has one exact half-scale input branch in every layer.
 // SRDHM(INT8*2^20, 2^30) = INT8*2^19; no rounding is discarded.
 wire ink_fast_a=ink_multiplier_a==32'h40000000&&ink_shift_a==0;
 wire ink_fast_b=ink_multiplier_b==32'h40000000&&ink_shift_b==0;
 wire ink_fast_o=ink_multiplier_o==32'h40000000&&ink_shift_o==8'hee;
 wire ink_qvalid=ink_state==I_SEND_A||ink_state==I_SEND_B||(ink_state==I_SEND_O&&!ink_fast_o);
 wire ink_qready,ink_qout_valid,ink_qerror;
 wire [255:0] ink_qout;
 wire ink_qout_ready=ink_state==I_WAIT_A||ink_state==I_WAIT_B||ink_state==I_WAIT_O;
 wire [255:0] ink_qacc=(ink_state==I_SEND_A||ink_state==I_WAIT_A)?ink_a:(ink_state==I_SEND_B||ink_state==I_WAIT_B)?ink_b:ink_sum;
 wire [31:0] ink_qmul=(ink_state==I_SEND_A||ink_state==I_WAIT_A)?ink_multiplier_a:(ink_state==I_SEND_B||ink_state==I_WAIT_B)?ink_multiplier_b:ink_multiplier_o;
 wire [7:0] ink_qshift=(ink_state==I_SEND_A||ink_state==I_WAIT_A)?ink_shift_a:(ink_state==I_SEND_B||ink_state==I_WAIT_B)?ink_shift_b:ink_shift_o;

 
 wire [4:0] flags=desc[12][4:0];
 wire has_bias=flags[0],depthwise=flags[1],fused_clip=flags[2],nop=flags[4];
 // Opt-in Q31 format: [O8 block][y][x][lane]. Grid stays NHWC8.
 wire output_c8_major=desc[12][5];
 
 wire native_input_unsigned=desc[12][7],native_output_unsigned=desc[12][8];
 wire native_reflect=desc[12][9];
 wire input_c8_major=desc[39][10];
 // Explicit nearest 2x C8 Resize shares the Add DMA and its RAM banks.
 // Each source vector becomes one 128-bit output beat (x duplicated), and
 // the source row is read twice for y duplication. No second frame cache.
 wire resize_copy_next=opcode==OP_RESIZE&&!nop;
 reg resize_copy;
 // Descriptor beats settle before S_CHECK and every DMA consumer.
 always @(posedge clk)if(reset)resize_copy<=0;else resize_copy<=resize_copy_next;
 wire input_convert=1'b0; // Retired legacy Ink descriptors fail CRC.
 
 reg [31:0] slice_weight_offset,row_plane_offset;
 wire ink_dw_rows=parameter_kind==3&&!native_a16&&depthwise;
 wire input_rgbx=desc[39][11];wire head_rgbx=desc[12][10];wire head_polyphase=desc[12][11];
 wire [31:0] output_offset=head_rgbx?32'd0:(desc[5]&32'h00fffff0),output_bytes=desc[6];
 wire [9:0] output_channels=desc[8][9:0];
 wire [9:0] output_height=desc[9][9:0];wire [10:0] output_width=desc[10][10:0];
 wire [5:0] output_blocks=desc[30][5:0];
 wire [2:0] kernel_h=desc[14][2:0],kernel_w=desc[15][2:0];
 wire [2:0] stride_h=desc[16][2:0],stride_w=desc[17][2:0];
 wire [2:0] pad_top=desc[18][2:0],pad_left=desc[19][2:0];
 wire [31:0] input0_offset=desc[32],input1_offset=desc[40];
 wire [9:0] input0_channels=desc[34][9:0];
 wire [9:0] input0_height=desc[35][9:0];wire [10:0] input0_width=desc[36][10:0];
 wire [31:0] input0_row_bytes=desc[37];
 wire [5:0] input0_blocks_next=(input0_channels+7)>>3;
 reg [5:0] input0_blocks;
 // Descriptor beat 8 owns the channels; final beat 15 precedes use.
 always @(posedge clk)begin
  if(reset)input0_blocks<=0;
  else input0_blocks<=input0_blocks_next;
 end
 // Repack all 27 RGB terms into four groups (8+8+8+3) of input lanes.
 // Restrict this fast path to the shipped 3x3 RGB stem; all other Conv
 // descriptors retain their original weight layout and issue sequence.
 wire rgb27=native_a16&&!depthwise&&input0_channels==3&&kernel_h==3&&kernel_w==3;
 wire ink_stem27=parameter_kind==3&&!native_a16&&!depthwise&&input0_channels==3&&output_channels==12&&kernel_h==3&&kernel_w==3;
 localparam integer ADD_AW=$clog2(ADD_CHUNK_BEATS);
 reg [ADD_AW:0] add_read_index;
 localparam integer LEGACY_STEM_ENABLED=DEPTHWISE_ROWS==3&&DEPTHWISE_COLUMNS==2;
 wire stem_pair=LEGACY_STEM_ENABLED!=0&&!depthwise&&!native_a16&&
                input0_channels==3&&kernel_h==3&&kernel_w==3;
 reg [2:0] stem_output_block;reg [1:0] stem_x,stem_y;
 reg [5:0] stem_write_tile;reg [3:0] stem_terms;
 reg [79:0] stem_buffer[0:7];wire [79:0] stem_appended[0:7];
 reg [511:0] stem_emit_weights;reg stem_emit_last;
 wire stem_source_last=stem_x==2&&stem_y==2;
 wire input0_graph=desc[39][8];
 wire input0_virtual=desc[39][9];
 wire input1_graph=desc[47][8];
 wire [31:0] input0_base=input0_graph?active_input_base:active_scratch_base+input0_offset;
 wire [31:0] input1_base=input1_graph?active_input_base:active_scratch_base+input1_offset;
 wire [19:0] output_ddr_beats=output_bytes>>4;
 wire [20:0] row_vectors=output_width*(output_c8_major?1:output_blocks);
 wire packed_dw=1'b0; // New execution format uses the resident controller; legacy144-byte DW stays supported.

 // All operands arrive by descriptor beat 8, before final beat 15.
 // Descriptor-owned geometry stays fixed until the operation drains.
 reg [31:0] slice_weight_bytes;
 always @(posedge clk)begin
  if(reset)slice_weight_bytes<=0;
  else slice_weight_bytes<=packed_dw?32'd192:kernel_h*kernel_w*(depthwise?32'd16:({26'd0,input0_blocks}<<6));
 end
 wire [10:0] physical_input_width=input0_virtual?(({1'b0,input0_width}+12'd1)>>1):input0_width;
 wire [9:0] physical_input_height=input0_virtual?(({1'b0,input0_height}+11'd1)>>1):input0_height;
 wire [14:0] plane_row_bytes_next=native_a16?{physical_input_width,4'b0}:{1'b0,physical_input_width,3'b0};
 reg [14:0] plane_row_bytes;
 // Descriptor geometry has settled before command issue; no schedule change.
 always @(posedge clk)begin
  if(reset)plane_row_bytes<=0;
  else plane_row_bytes<=plane_row_bytes_next;
 end
 wire [24:0] plane_bytes=physical_input_height*plane_row_bytes;

 reg [9:0] output_y;reg [10:0] issue_x;reg [5:0] issue_block,active_output_block;
 reg [5:0] result_output_block;
 reg [9:0] next_load_row;reg row_all_issued;
 reg [20:0] row_output_count;
 reg signed [12:0] logical_max_row,physical_max_row_next;
 reg signed [12:0] physical_max_row;
 always @(posedge clk)begin
  if(reset)physical_max_row<=0;
  else physical_max_row<=physical_max_row_next;
 end
 always @* begin
  logical_max_row=head_polyphase?((output_y>>1)+output_y[0]):(stride_h==2?{2'd0,output_y,1'b0}:{3'd0,output_y})+13'({1'b0,kernel_h})-13'd1-13'({1'b0,pad_top});
  if(logical_max_row>=input0_height)logical_max_row=input0_height-1;
  physical_max_row_next=input0_virtual?((logical_max_row+(logical_max_row<0?13'sd1:13'sd0))>>>1):logical_max_row;
 end

 // Native depthwise has one-to-one input/output C8 planes. Retain
 // the real slice_block for weights/bias/masks; local cache plane is zero.
 wire depthwise_plane=native_a16&&depthwise&&input_c8_major&&output_c8_major;
 // All native1x1 weights fit the existing64x512-bit weight RAM.
 // Keep each input row across output groups; the existing single bias slice
 // is reloaded per group. No second bias bank or output-row RAM is added.
 wire ink_reuse_rows=!native_a16&&output_c8_major&&output_blocks>1;
 wire pointwise_rows_next=ink_reuse_rows||(native_a16&&!depthwise&&kernel_h==1&&kernel_w==1&&
                     output_c8_major&&input_c8_major&&output_blocks>1);
 // This decision depends only on the owned layer descriptor. Its fields
 // arrive before the final descriptor beat and parameter/weight loading.
 // Register the decision before it selects the per-window weight address;
 // no stream stage, operation schedule or numeric arithmetic is changed.
 reg pointwise_rows;
 always @(posedge clk)begin
  if(reset)pointwise_rows<=0;
  else pointwise_rows<=pointwise_rows_next;
 end
 wire [19:0] output_row_beats=native_a16?{9'd0,output_width}:({9'd0,output_width}>>1);
 wire [19:0] output_plane_beats=output_height*output_row_beats;
 reg pointwise_started;
 wire cache_start_row=state==S_ROW_START;
 wire cache_write_valid=state==S_ROW_READ&&read_valid;
 wire cache_write_ready;
 wire cache_request_valid=state==S_RUN&&!row_all_issued;
 wire cache_request_ready,cache_window_valid,cache_window_ready;
 wire [127:0] cache_window_data;wire [3:0] cache_window_kernel;wire [1:0] cache_window_phase;wire [639:0] polyphase_weights_q;
 wire [127:0] cache_window_data_row1,cache_window_data_row2;
 wire [127:0] cache_window_data_col1,cache_window_data_row1_col1,cache_window_data_row2_col1;
 wire cache_config_error;
 wire [5:0] cache_window_block,cache_window_output_block;wire cache_window_first,cache_window_last;
 grid80_line_cache3_int8_nhwc8 #(.MAX_ROW_VECTORS(480),.DEPTHWISE_ROWS(DEPTHWISE_ROWS),.DEPTHWISE_COLUMNS(DEPTHWISE_COLUMNS),.STEM_PAIR(1),.NATIVE_DEPTHWISE_PLANE(1)) line_cache(
  .clk(clk),.reset(reset),.config_width(input0_width),.config_height(input0_height),
  .config_polyphase(head_polyphase),.config_ink_rows(ink_dw_rows||head_polyphase),.window_phase(cache_window_phase),.config_rgbx(input_rgbx),.config_blocks(input0_blocks),.config_c8_major(input_c8_major),.config_a16(native_a16),.config_reflect(native_reflect),.config_packed_dw(packed_dw),.config_error(cache_config_error),
  .config_kernel_h(kernel_h),.config_kernel_w(kernel_w),
  .config_stride_h(stride_h),.config_stride_w(stride_w),.config_pad_top(pad_top),
  .config_pad_left(pad_left),.config_virtual_resize(input0_virtual),
  .config_depthwise(depthwise),.config_output_block(issue_block),.config_stem_pair(stem_pair||rgb27||ink_stem27),.config_ink_stem(ink_stem27),
  .gather_mode(gather_pw),.gather_block(row_load_block),.gather_index(add_read_index[7:0]),.resident_mode(res_active),.resident_re(res_row_re),.resident_we(res_row_we),.resident_slot(res_row_slot),.resident_ra(res_row_ra),.resident_wa(res_row_wa),.resident_wd(res_row_wd),.resident_q0(res_rowq0),.resident_q1(res_rowq1),.resident_q2(res_rowq2),
  .start_row(cache_start_row),.start_row_index(next_load_row),
  .write_valid(cache_write_valid),.write_ready(cache_write_ready),.write_data(read_data),
  .request_valid(cache_request_valid),.request_ready(cache_request_ready),
  .request_y(output_y),.request_x(issue_x),.window_valid(cache_window_valid),
  .window_ready(cache_window_ready),.window_data(cache_window_data),
  .window_data_row1(cache_window_data_row1),.window_data_row2(cache_window_data_row2),
  .window_data_col1(cache_window_data_col1),.window_data_row1_col1(cache_window_data_row1_col1),.window_data_row2_col1(cache_window_data_row2_col1),
  .window_kernel(cache_window_kernel),.window_block(cache_window_block),
  .window_output_block(cache_window_output_block),
  .window_first(cache_window_first),.window_last(cache_window_last));

 // Values depend only on an owned descriptor, never on a pixel window.
 // Low6 bits are exact modulo64 for the64-entry standard weight RAM.
 // DW keeps the full6-bit kernel count (<=49) and7-bit tile address.
 reg [5:0] standard_output_stride,depthwise_output_stride;
 wire [5:0] descriptor_kernel_tiles=kernel_h*kernel_w;
 integer selected_tile;
 reg [63:0] selected_depthwise_weights;
 reg [511:0] standard_weight_q;reg [63:0] depthwise_weight_q;
 reg [63:0] depthwise_weight1_q,depthwise_weight2_q;
 reg [127:0] window_pipe_data1,window_pipe_data2;
 reg [63:0] depthwise_weight_col1_q,depthwise_weight1_col1_q,depthwise_weight2_col1_q;
 reg [127:0] window_pipe_col1,window_pipe_row1_col1,window_pipe_row2_col1;
 wire [255:0] biases_q,raw_biases;wire [255:0] multipliers_q=256'd0;wire [63:0] shifts_q=64'd0;
 assign biases_q=raw_biases; // Every certified ordinary Conv has bias; A8 port remains signed17.
 reg [127:0] window_pipe_data;reg [5:0] window_pipe_output_block;
 // Only one output-block bias slice is resident. It remains unchanged until
 // all outputs have been quantized and written, then S_BIAS_READ replaces it.
 wire [511:0] q34_biases_q=512'd0;
 // Declare before the instance:avoid an implicit undriven port connection
 // in the Efinity SV frontend when the driven net is declared later.
 wire cache_accept;
 ink_polyphase_head_coeff folded_coeff(.clk(clk),.enable(cache_accept),.address({cache_window_phase,cache_window_kernel[1:0],cache_window_block[0]}),.data(polyphase_weights_q));
 tri_bias_bank_gated #(.NATIVE_HIGH_BITS(16)) bias_storage(
  .clk(clk),.reset(reset),.native_q34(native_a16||res_active),
  .write_enable((state==S_BIAS_READ&&read_valid)||(res_profile_load&&res_profile_beat<4)),.write_beat(res_active?{1'b0,res_profile_beat}:bias_beat[3:0]),.write_data(coefficient_write_data),
  .read_enable(cache_accept),.read_block(cache_window_output_block[2:0]),
  .int32_biases(raw_biases),.q34_biases(),.native_data_bad(native_bias_bad));
 reg window_pipe_first,window_pipe_last,window_pipe_valid;
 always @* begin
  selected_tile=ink_stem27?((cache_window_output_block[0]?6'd9:6'd0)+cache_window_kernel):rgb27?cache_window_kernel:stem_pair?((output_c8_major?0:cache_window_output_block)*4+cache_window_kernel):
   depthwise?((output_c8_major&&!ink_reuse_rows?0:cache_window_output_block)*depthwise_output_stride+cache_window_kernel):
   ((output_c8_major&&!pointwise_rows?0:cache_window_output_block)*standard_output_stride+
     cache_window_kernel*input0_blocks+cache_window_block);
  selected_depthwise_weights=depthwise_tiles[selected_tile];
 end

 wire coefficient_setup_busy;wire [63:0] coefficient_multipliers;wire [15:0] coefficient_shifts;wire [95:0] coefficient_biases;
 wire [1:0] coefficient_read_group,coefficient_current_group;wire coefficient_consume;wire [2:0] coefficient_active_block;
 wire parameter_take=state==S_PARAM_READ&&read_valid&&read_ready;
 wire conv_parameter_kind=parameter_kind==1||parameter_kind==3||parameter_kind==5;
 wire coefficient_setup_start=(parameter_take&&conv_parameter_kind&&parameter_beat[1:0]==3)||(res_profile_load&&res_profile_beat==6);
 always @(posedge clk)begin
  if((parameter_take&&conv_parameter_kind&&parameter_beat[1:0]==1)||(res_profile_load&&res_profile_beat==4))multiplier_low<=coefficient_write_data;
  if((parameter_take&&conv_parameter_kind&&parameter_beat[1:0]==2)||(res_profile_load&&res_profile_beat==5))multiplier_high<=coefficient_write_data;
 end
 tri_serial_coefficients coefficient_storage(.clk(clk),.reset(reset),.write_start(coefficient_setup_start),
  .write_block(res_active?3'd0:parameter_item[2:0]),.write_multipliers({multiplier_high,multiplier_low}),.write_shifts(coefficient_write_data[63:0]),.write_busy(coefficient_setup_busy),
  .bias_write((native_a16&&state==S_BIAS_READ&&read_valid)||(res_profile_load&&res_profile_beat<4)),
  .bias_group(res_active?res_profile_beat[1:0]:bias_beat[1:0]),.bias_data(coefficient_write_data),
  .read_block(coefficient_read_block),.read_group(coefficient_read_group),.multipliers(coefficient_multipliers),.shifts(coefficient_shifts),.biases(coefficient_biases),
  .consume(coefficient_consume),.consume_block(coefficient_active_block),.consume_group(coefficient_current_group));
 reg conv_relu;
 wire [7:0] window_lane_mask=(window_pipe_output_block+1==output_blocks)?
  (output_channels==1?8'h01:output_channels==3?8'h07:output_channels==12?8'h0f:8'hff):8'hff;
 wire [7:0] parameter_lane_mask=(parameter_item+1==output_blocks)?
  (output_channels==1?8'h01:output_channels==3?8'h07:output_channels==12?8'h0f:8'hff):8'hff;


 // Block RAM has a synchronous read port.  The one-entry elastic input pipe
 // keeps data, output-block tag and the selected weight tile aligned while
 // preserving one input beat per clock after startup.
 wire conv_input_ready;
 
 wire window_pipe_ready=!window_pipe_valid||conv_input_ready;
 assign cache_accept=cache_window_valid&&cache_window_ready;
 // In-place stem rearrangement reads original tiles in column-major order.
 // Packed writes never overwrite an original tile still needed by this or
 // later output blocks. Four explicit 128-bit banks keep both write modes
 // fixed-width and preserve synchronous RAM inference.
 localparam integer UNIFIED_DW=DEPTHWISE_ROWS==1;
 localparam integer WEIGHT_AW=UNIFIED_DW!=0?7:6;
 wire [WEIGHT_AW-1:0] standard_read_tile=packed_dw?{4'd0,cache_window_kernel[1:0]}:(LEGACY_STEM_ENABLED!=0&&state==S_STEM_READ)?
  (stem_output_block*9+stem_y*3+stem_x):selected_tile;
 wire [WEIGHT_AW-1:0] standard_write_tile=(LEGACY_STEM_ENABLED!=0&&state==S_STEM_WRITE)?stem_write_tile:
  (UNIFIED_DW!=0&&depthwise)?weight_beat[6:0]:weight_beat[8:2];
 wire [127:0] standard_weight_data=packed_dw?(read_data&128'h0000000000ffffff0000000000ffffff):read_data;
 genvar sb;
 generate for(sb=0;sb<4;sb=sb+1)begin: standard_weight_banks
  // Native resident/standard tiles and legacy DW execute exclusively.
  // Two output lanes per bank; diagonal expansion is exact signed8 data.
  wire [127:0] diagonal_dw_data;
  for(genvar byte_index=0;byte_index<16;byte_index=byte_index+1)begin: diagonal_bytes
   if(byte_index==sb*2)assign diagonal_dw_data[byte_index*8+:8]=read_data[sb*16+:8];
   else if(byte_index==8+sb*2+1)assign diagonal_dw_data[byte_index*8+:8]=read_data[sb*16+8+:8];
   else assign diagonal_dw_data[byte_index*8+:8]=8'd0;
  end
  wire [127:0] loaded_weight_data=ink_dw_rows?{64'd0,read_data[63:0]}:UNIFIED_DW!=0&&depthwise?diagonal_dw_data:standard_weight_data;
  (* ram_style="block" *) reg [127:0] bank[0:(1<<WEIGHT_AW)-1];
  always @(posedge clk)begin
   if((res_weight_we&&res_weight_wa[1:0]==sb)||(state==S_WEIGHT_READ&&read_valid&&((UNIFIED_DW!=0&&depthwise&&(!ink_dw_rows||dw_load_y==sb))||((!depthwise||packed_dw)&&weight_beat[1:0]==sb)))||(LEGACY_STEM_ENABLED!=0&&state==S_STEM_WRITE))
    bank[res_weight_we?res_weight_wa[7:2]:ink_dw_rows?(dw_load_block*kernel_w+dw_load_x):standard_write_tile]<=res_weight_we?res_weight_wd:(LEGACY_STEM_ENABLED!=0&&state==S_STEM_WRITE)?stem_emit_weights[sb*128+:128]:loaded_weight_data;
   if(res_weight_re||(cache_accept&&(!depthwise||packed_dw||UNIFIED_DW!=0))||(LEGACY_STEM_ENABLED!=0&&state==S_STEM_READ))
    standard_weight_q[sb*128+:128]<=bank[res_active?res_weight_ra:standard_read_tile];
  end
 end
 for(sb=0;sb<8;sb=sb+1)begin: stem_append_lanes
  assign stem_appended[sb]=LEGACY_STEM_ENABLED!=0?(stem_buffer[sb]|
   ({56'd0,standard_weight_q[sb*64+:24]}<<(stem_terms*8))):80'd0;
 end endgenerate
 generate if(DEPTHWISE_ROWS==3)begin: dw_row_banks
  (* ram_style="block" *) reg [63:0] weight0[0:31],weight1[0:31],weight2[0:31];
  wire [4:0] load_address=dw_load_block*5'd3+dw_load_x;
  wire [4:0] read_address=(output_c8_major?3'd0:cache_window_output_block[2:0])*5'd3+cache_window_kernel[1:0];
  always @(posedge clk)begin
   if(state==S_WEIGHT_READ&&read_valid&&depthwise)begin
    if(dw_load_y==0)weight0[load_address]<=read_data[63:0];
    if(dw_load_y==1)weight1[load_address]<=read_data[63:0];
    if(dw_load_y==2)weight2[load_address]<=read_data[63:0];
   end
   if(cache_accept&&depthwise)begin
    depthwise_weight_q<=weight0[read_address];
    depthwise_weight1_q<=kernel_h>1?weight1[read_address]:64'd0;
    depthwise_weight2_q<=kernel_h>2?weight2[read_address]:64'd0;
   end
  end
  if(DEPTHWISE_COLUMNS==2)begin:second_column
   (* ram_style="block" *) reg [63:0] weight0[0:31],weight1[0:31],weight2[0:31];
   wire [4:0] next_read_address=read_address+5'd1;
   always @(posedge clk)begin
    if(state==S_WEIGHT_READ&&read_valid&&depthwise)begin
     if(dw_load_y==0)weight0[load_address]<=read_data[63:0];
     if(dw_load_y==1)weight1[load_address]<=read_data[63:0];
     if(dw_load_y==2)weight2[load_address]<=read_data[63:0];
    end
    if(cache_accept&&depthwise)begin
     depthwise_weight_col1_q<=cache_window_kernel+1<kernel_w?weight0[next_read_address]:64'd0;
     depthwise_weight1_col1_q<=cache_window_kernel+1<kernel_w&&kernel_h>1?weight1[next_read_address]:64'd0;
     depthwise_weight2_col1_q<=cache_window_kernel+1<kernel_w&&kernel_h>2?weight2[next_read_address]:64'd0;
    end
   end
  end else begin:no_second_column
   always @(posedge clk)begin depthwise_weight_col1_q<=0;depthwise_weight1_col1_q<=0;depthwise_weight2_col1_q<=0;end
  end
 end else begin: dw_legacy_bank
  always @(posedge clk)if(cache_accept&&depthwise)begin
   depthwise_weight_q<=depthwise_tiles[selected_tile];
   depthwise_weight1_q<=0;depthwise_weight2_q<=0;
   depthwise_weight_col1_q<=0;depthwise_weight1_col1_q<=0;depthwise_weight2_col1_q<=0;
  end
 end endgenerate
 always @(posedge clk)begin
  if(reset||state==S_WEIGHT_CMD)begin dw_load_block<=0;dw_load_y<=0;dw_load_x<=0;end
  else if(state==S_WEIGHT_READ&&read_valid&&depthwise)begin
   if(dw_load_x+1<kernel_w)dw_load_x<=dw_load_x+1'b1;
   else begin
    dw_load_x<=0;
    if(dw_load_y+1<kernel_h)dw_load_y<=dw_load_y+1'b1;
    else begin dw_load_y<=0;dw_load_block<=dw_load_block+1'b1;end
   end
  end
 end
 always @(posedge clk)begin
  if(reset)begin
   window_pipe_output_block<=0;window_pipe_first<=0;window_pipe_last<=0;window_pipe_valid<=0;
  end else begin
   if(window_pipe_ready)window_pipe_valid<=cache_window_valid;
   if(cache_accept)begin
    if(ink_stem27)window_pipe_data<={64'd0,cache_window_data[112+:8],cache_window_data[96+:8],cache_window_data[80+:8],cache_window_data[64+:8],cache_window_data[48+:8],cache_window_data[32+:8],cache_window_data[16+:8],cache_window_data[0+:8]};
    else if(!stem_pair)window_pipe_data<=cache_window_data;
    else case(cache_window_kernel)
     0:window_pipe_data<={cache_window_data_row2[15:0],cache_window_data_row1[23:0],cache_window_data[23:0]};
     1:window_pipe_data<={cache_window_data_row2_col1[7:0],cache_window_data_row1_col1[23:0],cache_window_data_col1[23:0],cache_window_data_row2[23:16]};
     2:window_pipe_data<={cache_window_data_row1_col1[23:0],cache_window_data_col1[23:0],cache_window_data_row2[23:8]};
     3:window_pipe_data<={40'd0,cache_window_data_row2[23:0]};
     default:window_pipe_data<=0;
    endcase
    window_pipe_data1<=cache_window_data_row1;window_pipe_data2<=cache_window_data_row2;
    window_pipe_col1<=cache_window_data_col1;window_pipe_row1_col1<=cache_window_data_row1_col1;window_pipe_row2_col1<=cache_window_data_row2_col1;
    window_pipe_output_block<=cache_window_output_block;
    window_pipe_first<=cache_window_first;window_pipe_last<=cache_window_last;
   end
  end
 end


wire [23:0] rgbx_value;
wire ink_result_write=1'b0;
wire resize_result_write=resize_copy&&add_fetch_valid;
wire input_result_write=input_convert&&add_fetch_valid;
 wire conv_output_valid,conv_output_ready;wire [63:0] conv_output_codes;
 wire [127:0] conv_output_codes_a16;
 wire conv_output_error,conv_accumulator_overflow;
 assign fused_head=opcode==OP_CONV&&desc[4]==32'h48415247;assign head_take=fused_head&&conv_output_valid&&conv_output_ready;
 grid80_conv_tile8_unified_int8_stream #(.CHECK_ACCUMULATOR_OVERFLOW(0),.DEPTHWISE_ROWS(DEPTHWISE_ROWS),.DEPTHWISE_COLUMNS(DEPTHWISE_COLUMNS),.EXTERNAL_Q31(0),.LAYER_CONSTANT_Q34_BIAS(1),.INDEXED_MULTIPLIERS(1),.ZERO_OUTPUT_POINT(1),.DIRECT_ACCUM_HANDOFF(1),.FAST_Q34_ROUND(1),.BIAS_IN_FIRST_MAC(1),.UNIFIED_DEPTHWISE_WEIGHTS(UNIFIED_DW),.STREAMED_COEFFICIENTS(1)) conv_core(
  .streamed_multipliers(coefficient_multipliers),.streamed_shifts(coefficient_shifts),.streamed_biases(coefficient_biases),
  .coefficient_read_group(coefficient_read_group),.coefficient_current_group(coefficient_current_group),.coefficient_consume(coefficient_consume),.coefficient_active_block(coefficient_active_block),
  .clk(clk),.reset(reset),.depthwise_mode(res_active?!res_mac_pw:(depthwise)),.numeric_q31(res_active?1'b0:(parameter_kind==3)),
  .parallel_dw(ink_dw_rows),.polyphase_mode(head_polyphase),.polyphase_weights(polyphase_weights_q),.packed_dw(res_active?!res_mac_pw:(packed_dw)),
  .input_block(res_active?3'd0:window_pipe_output_block[2:0]),.coefficient_read_block(coefficient_read_block),
  .numeric_a16(res_active?1'b1:(native_a16)),.input_unsigned(1'b1),.output_unsigned(res_active?!res_mac_pw:(native_output_unsigned)),.q34_biases(res_active?res_mac_bias:(q34_biases_q)),
  .input_valid(res_active?res_mac_valid:(window_pipe_valid)),.input_ready(conv_input_ready),
  .pixel_first(res_active?res_mac_first:(window_pipe_first)),.pixel_last(res_active?res_mac_last:(window_pipe_last)),
  .input_codes(res_active?res_mac_a:(window_pipe_data)),.input_zero(9'sd0),
  .weight_tile(res_active?res_mac_weight:(standard_weight_q)),.depthwise_weights(depthwise_weight_q),
  .input_codes_row1(res_active?res_mac_a1:(window_pipe_data1)),.input_codes_row2(res_active?res_mac_a2:(window_pipe_data2)),
  .depthwise_weights_row1(depthwise_weight1_q),.depthwise_weights_row2(depthwise_weight2_q),
  .input_codes_col1(window_pipe_col1),.input_codes_row1_col1(window_pipe_row1_col1),.input_codes_row2_col1(window_pipe_row2_col1),
  .depthwise_weights_col1(depthwise_weight_col1_q),.depthwise_weights_row1_col1(depthwise_weight1_col1_q),.depthwise_weights_row2_col1(depthwise_weight2_col1_q),
  .biases(biases_q),.multipliers(res_active?res_mac_multiplier:(multipliers_q)),.shifts(res_active?res_mac_shift:(shifts_q)),
  .output_zero(9'sd0),
  .lane_mask(res_active?res_mac_mask:window_lane_mask),.output_valid(conv_output_valid),
  .output_ready(res_active?1'b1:(conv_output_ready)),.output_codes(conv_output_codes),.output_codes_a16(conv_output_codes_a16),
  .output_error(conv_output_error),.accumulator_overflow(conv_accumulator_overflow),
  .external_mode(1'b0),.external_valid(ink_qvalid),.external_ready(ink_qready),
  .external_accumulators(ink_qacc),.external_multipliers({8{ink_qmul}}),.external_shifts({8{ink_qshift}}),
  .external_mask(ink_mask),.external_output_valid(ink_qout_valid),.external_output_ready(ink_qout_ready),
  .external_scaled(ink_qout),.external_error(ink_qerror));

 reg [63:0] clipped_conv_codes;integer ci;reg signed [7:0] clip_code;
 always @* begin
  clipped_conv_codes=conv_output_codes;
  for(ci=0;ci<8;ci=ci+1)if(fused_clip&&conv_relu&&conv_output_codes[ci*8+7])clipped_conv_codes[ci*8+:8]=0;
 end

 localparam integer FIFO_AW=$clog2(CONV_FIFO_BEATS);
 (* ram_style="block" *) reg [127:0] output_fifo[0:CONV_FIFO_BEATS-1];
 reg [127:0] output_fifo_q;
 reg [FIFO_AW-1:0] fifo_read_pointer,fifo_write_pointer;
 reg [FIFO_AW:0] fifo_count;reg pack_half;reg [63:0] pack_low;
 reg [1:0] rgbx_count;
 reg head_pending;reg [23:0] head_raw_q;
 wire head_input=head_rgbx&&!res_active&&conv_output_valid&&conv_output_ready;
 wire head_emit=head_pending&&(rgbx_count!=3||fifo_count<CONV_FIFO_BEATS);
 wire [23:0] head_pixel=tone_enable?tone_live_output:head_raw_q;
 assign tone_live_enable=head_rgbx;
 assign tone_live_rgb=head_input?rgbx_value:head_raw_q;
 always @(posedge clk)begin
  if(reset)begin head_pending<=0;head_raw_q<=0;end
  else begin
   if(head_emit)head_pending<=0;
   if(head_input)begin head_pending<=1;head_raw_q<=rgbx_value;end
  end
 end
 reg [95:0] rgbx_partial;
 genvar ol;generate for(ol=0;ol<3;ol=ol+1)begin: head_display_lut
 tri_ink_lut #(.OUTPUT_LUT(1)) lut(.code(clipped_conv_codes[8*ol+:8]^8'h80),.value(rgbx_value[8*ol+:8]));
 end endgenerate
 reg [19:0] output_write_beat;reg [FIFO_AW:0] writer_beats,writer_sent;
 wire fifo_push=!fused_head&&!res_active&&(head_rgbx?(head_emit&&rgbx_count==3):(conv_output_valid&&conv_output_ready&&(native_a16||pack_half)));
 (* syn_keep="true" *) wire write_handshake=write_valid&&write_ready;
 wire fifo_pop=writer_state==W_DATA&&write_handshake;
 // Compare both possible counts before the late handshake arrives.
 // The extra bit preserves the original non-wrapping 8-bit count + 1.
 (* syn_keep="true" *) wire writer_mismatch_idle=writer_sent!=writer_beats;
 (* syn_keep="true" *) wire writer_mismatch_take=({1'b0,writer_sent}+1'b1)!={1'b0,writer_beats};
 wire writer_finish_mismatch=fifo_pop?writer_mismatch_take:writer_mismatch_idle;
 wire [FIFO_AW-1:0] fifo_read_address=fifo_read_pointer+fifo_pop;
 // Synchronous look-ahead read sustains one payload/clock. A writer only
 // starts for an already committed batch, so its head is prefetched before
 // W_DATA and cannot collide with a new FIFO write. Keep these ports free
 // of reset to infer block RAM, not a large asynchronous register mux.
 always @(posedge clk)begin
  if(fifo_push)output_fifo[fifo_write_pointer]<=head_rgbx?{8'd0,head_pixel,rgbx_partial}:native_a16?conv_output_codes_a16:{clipped_conv_codes,pack_low};
  output_fifo_q<=output_fifo[fifo_read_address];
 end
 assign conv_output_ready=fused_head?1'b1:(state==S_RUN||state==S_ROW_DRAIN)&&(head_rgbx?(!head_pending||head_emit):((!native_a16&&!pack_half)||fifo_count<CONV_FIFO_BEATS));
 assign cache_window_ready=window_pipe_ready;

 wire row_outputs_complete=row_all_issued&&row_output_count==row_vectors&&(head_rgbx?(rgbx_count==0&&!head_pending):!pack_half);
 wire writer_flush=(state==S_ROW_DRAIN)&&row_outputs_complete;
 wire writer_may_start=(state==S_RUN||state==S_ROW_DRAIN)&&
                       (fifo_count>=CONV_WRITE_BEATS||(writer_flush&&fifo_count!=0));

 
 reg [ADD_AW:0] add_chunk_beats,add_calc_beat,add_write_index;
 // Both counts settle before the late DMA handshake selects the result.
 // One extra bit retains the original non-wrapping, unsized-add semantics.
 wire [ADD_AW:0] add_finish_expected=(a2_argmax||fused_head)?9'd8:add_chunk_beats;
 (* syn_keep="true" *) wire add_mismatch_idle=add_write_index!=add_finish_expected;
 (* syn_keep="true" *) wire add_mismatch_take=({1'b0,add_write_index}+1'b1)!={1'b0,add_finish_expected};
 wire add_finish_mismatch=write_handshake?add_mismatch_take:add_mismatch_idle;
`ifdef VERILATOR
 always @(posedge clk)if(!reset&&state==S_ADD_WRITE)begin
  if(add_finish_mismatch!==((add_write_index+(write_handshake?1:0))!=((a2_argmax||fused_head)?9'd8:add_chunk_beats)))$fatal(1,"Add finish predicate changed");
 end
`endif

 reg add_calc_high;reg [19:0] add_offset_beats;
 // Concat never treats the padded boundary lanes12..15 as real channels.
 // Reuse slice_block and the Conv plane offsets as source plane cursors;
 // only the within-plane beat cursor needs additional storage.
 reg [19:0] concat_position;
 wire [19:0] concat_plane_beats_next=output_height*output_width;
 // Width/height are descriptor-owned and settled before any consumer state.
 // Keep the original 20-bit product truncation and the operation schedule.
 reg [19:0] concat_plane_beats;
 always @(posedge clk)begin
  if(reset)concat_plane_beats<=0;
  else concat_plane_beats<=concat_plane_beats_next;
 end
 wire [23:0] concat_plane_bytes={concat_plane_beats,4'b0};
 wire [19:0] concat_remaining=concat_plane_beats-concat_position-add_chunk_beats;
 // Consume only B beats committed on a PREVIOUS edge. This overlaps the
 // two-half calculation with the B DMA without relying on RAM collision
 // semantics, and tolerates arbitrary gaps in the read stream.
 reg use_fast_ink;
 wire use_fast_ink_next;
 wire add_calc_issue=!a2_argmax&&(state==S_ADD_B_READ||state==S_ADD_CALC)&&
                     (resize_copy||add_calc_beat<add_read_index)&&add_calc_beat<add_chunk_beats&&
                     (!ink_add||use_fast_ink||(ink_state==I_IDLE&&!add_fetch_valid));
 // Independent synchronous half-word banks keep larger DMA batches in RAM.
 (* ram_style="block" *) reg [63:0] add_a_lo[0:ADD_CHUNK_BEATS-1],add_a_hi[0:ADD_CHUNK_BEATS-1];
 (* ram_style="block" *) reg [63:0] add_b_lo[0:ADD_CHUNK_BEATS-1],add_b_hi[0:ADD_CHUNK_BEATS-1];
 reg [63:0] add_a_lo_q,add_a_hi_q,add_b_lo_q,add_b_hi_q;
 reg [ADD_AW:0] add_fetch_beat;
 wire arg_issue=1'b0;
 wire arg_pack_issue=state==S_ARG_PACK&&add_calc_beat<128;
 reg arg_fetch_valid,arg_pack_valid;
 reg ink_high;reg [ADD_AW:0] ink_beat;
 wire [31:0] ink_vector_index=((add_offset_beats+add_fetch_beat)<<1)+add_fetch_high;
 wire [31:0] ink_tail_start={12'd0,concat_plane_beats};
 wire [63:0] add_a_vector=add_fetch_high?add_a_hi_q:add_a_lo_q;
 wire [63:0] add_b_vector=add_fetch_high?add_b_hi_q:add_b_lo_q;
 // A16 uses one C8 vector per beat, four lanes per existing64-bit bank.
 // Output is always accepted into the shared result RAM, so this client
 // has a fixed two-stage latency. Carry the RAM address/half beside it.
 reg a2_pending,a2_high1,a2_high2;
 reg [ADD_AW:0] a2_beat1,a2_beat2;
 wire a2_input_ready,a2_result_write;
 wire [63:0] a2_result_vector;
 wire [31:0] a2_tail_start=output_height*output_width*(output_blocks-1);
 wire a2_tail_block=({12'd0,add_offset_beats}+add_fetch_beat)>=a2_tail_start;
 wire [3:0] a2_lane_mask;
 genvar a2l;
 generate for(a2l=0;a2l<4;a2l=a2l+1)begin: a2_tail_lanes
  assign a2_lane_mask[a2l]=!a2_tail_block||output_channels[2:0]==0||
      ({add_fetch_high,2'b00}+a2l)<output_channels[2:0];
 end endgenerate
 tri_a2_add4 native_add(.clk(clk),.reset(reset),.input_valid((a2_add&&add_fetch_valid)||res_add_low||res_add_high),
  .input_ready(a2_input_ready),.residual(res_active),.input_a(res_active?(res_add_high?res_add_skip[127:64]:res_add_skip[63:0]):add_a_vector),.input_b(res_active?(res_add_high?res_out_wd[127:64]:res_out_wd[63:0]):add_b_vector),
  .lane_mask(res_active?(res_add_high?res_mac_mask[7:4]:res_mac_mask[3:0]):4'hf),.output_valid(a2_result_write),.output_ready(1'b1),.output_data(a2_result_vector));
 always @(posedge clk)begin
  if(reset)begin a2_pending<=0;a2_high1<=0;a2_high2<=0;a2_beat1<=0;a2_beat2<=0;end
  else begin
   a2_pending<=(a2_add&&add_fetch_valid)||arg_fetch_valid||res_add_low||res_add_high;
   if((a2_add&&add_fetch_valid)||arg_fetch_valid||res_add_low||res_add_high)begin a2_high1<=res_active?res_add_high:add_fetch_high;a2_beat1<=res_active?{1'd0,res_out_wa}:add_fetch_beat;end
   if(a2_pending)begin a2_high2<=a2_high1;a2_beat2<=a2_beat1;end
  end
 end
 wire arg_result_write,arg_input_ready;
 wire [15:0] arg_score;wire [5:0] arg_index;
 tri_a2_argmax8 native_argmax(.clk(clk),.reset(reset),.input_valid(arg_fetch_valid),.input_ready(arg_input_ready),
  .input_logits(ink_b[127:0]),.class_block(result_output_block),
  .previous_score(add_b_lo_q[15:0]),.previous_index(add_b_lo_q[21:16]),
  .output_valid(arg_result_write),.output_ready(1'b1),.output_score(arg_score),.output_index(arg_index));
 // Palette rows are always128 U8 bytes. Reuse the Conv pack register and
 // Add result banks; eight fixed shifts commit one64-bit half-word.
 // The padded positions are explicit zeros, never stale winner RAM data.
 wire [7:0] arg_pack_index=add_fetch_beat<output_width?{2'b0,add_b_lo_q[21:16]}:8'd0;
 wire [63:0] arg_pack_word={arg_pack_index,pack_low[63:8]};
 wire arg_pack_write=arg_pack_valid&&add_fetch_beat[2:0]==7;
 wire concat_result_write,concat_input_ready,concat_error;
 wire [63:0] concat_result_vector;
 reg concat_high;reg [ADD_AW:0] concat_beat;
 tri_a2_concat4 native_concat(.clk(clk),.reset(reset),.input_valid(a2_concat&&add_fetch_valid),
  .input_ready(concat_input_ready),.output_block(slice_block),.high_half(add_fetch_high),
  .input_a({add_a_hi_q,add_a_lo_q}),.input_b({add_b_hi_q,add_b_lo_q}),
  .output_valid(concat_result_write),.output_ready(1'b1),.output_data(concat_result_vector),.output_error(concat_error));
 always @(posedge clk)begin
  if(reset)begin concat_high<=0;concat_beat<=0;end
  else if(a2_concat&&add_fetch_valid)begin concat_high<=add_fetch_high;concat_beat<=add_fetch_beat;end
 end
 (* ram_style="block" *) reg [63:0] add_result_lo[0:ADD_CHUNK_BEATS-1],add_result_hi[0:ADD_CHUNK_BEATS-1];
 reg [63:0] add_result_lo_q,add_result_hi_q;
 // Keep the two handshake cones independent during COMB4 packing.
 // Functional expressions and cycle timing are unchanged.
 (* syn_keep="true" *) wire add_write_accept=state==S_ADD_WRITE&&write_handshake;
 wire [ADD_AW-1:0] add_result_read_address=render_active?render_result_ra:res_active?res_out_ra:begin_active?begin_result_raddr:area_active?area_result_raddr:state==S_ADD_WRITE?
       (add_write_index[ADD_AW-1:0]+add_write_accept):{ADD_AW{1'b0}};

 // Grid-only four-lane arithmetic. Other arithmetic clients keep their
 // existing schedules and share the same result RAM exactly as before.
 reg [127:0] expected_add_coeff,expected_add_clip;reg add_profile_known;
 always @*begin expected_add_coeff=0;expected_add_clip=0;add_profile_known=1;
  case(operation)
7'd6:begin expected_add_coeff=128'h14ed00ff732a8bfa4000000055cc593f;expected_add_clip=128'h00007f00000000000000000000000000;end
7'd9:begin expected_add_coeff=128'h14edff006d07699f635d9cc840000000;expected_add_clip=128'h00007f00000000000000000000000000;end
7'd12:begin expected_add_coeff=128'h14edff007657eb9745b7c00340000000;expected_add_clip=128'h00007f00000000000000000000000000;end
7'd15:begin expected_add_coeff=128'h14edfe0070ce9aeb65d3887240000000;expected_add_clip=128'h00007f00000000000000000000000000;end
7'd18:begin expected_add_coeff=128'h14ed00ff5fd1bfc0400000007f2afcca;expected_add_clip=128'h00007f80000000000000000000000000;end
7'd22:begin expected_add_coeff=128'h14eefe00400000007a361efb40000000;expected_add_clip=128'h00007f80000000000000000000000000;end
   default:add_profile_known=0;
  endcase
 end
 reg [30:0] frozen_rne_a_next,frozen_rne_b_next;
 always @*begin frozen_rne_a_next=0;frozen_rne_b_next=0;case(operation)
7'd6:begin frozen_rne_a_next=31'd647564936;frozen_rne_b_next=31'd966084093;end
7'd9:begin frozen_rne_a_next=31'd914601168;frozen_rne_b_next=31'd709999696;end
7'd12:begin frozen_rne_a_next=31'd992736716;frozen_rne_b_next=31'd540714012;end
7'd15:begin frozen_rne_a_next=31'd946294134;frozen_rne_b_next=31'd376396996;end
7'd18:begin frozen_rne_a_next=31'd798565672;frozen_rne_b_next=31'd803790816;end
7'd22:begin frozen_rne_a_next=31'd1073741824;frozen_rne_b_next=31'd512591807;end
default:begin end
 endcase end

 reg [30:0] frozen_rne_a,frozen_rne_b;
 always @(posedge clk)begin
  if(reset)begin frozen_rne_a<=0;frozen_rne_b<=0;end
  else begin frozen_rne_a<=frozen_rne_a_next;frozen_rne_b<=frozen_rne_b_next;end
 end

 // Exhaustive393216-pair proof binds this Q30 RNE re-expression to the
 // complete original Q31 parameter tuple, including clip and left shift.
 assign use_fast_ink_next=ink_add&&output_c8_major&&add_profile_known&&
  {ink_left_shift,ink_shift_o,ink_shift_b,ink_shift_a,ink_multiplier_o,ink_multiplier_b,ink_multiplier_a}==expected_add_coeff&&
  {16'd0,add_clip_max,add_clip_min,96'd0}==expected_add_clip;
 // Decode only the immutable per-operation tuple, before arithmetic issue.
 always @(posedge clk)begin
  if(reset)use_fast_ink<=0;
  else use_fast_ink<=use_fast_ink_next;
 end
 wire grid_add=(opcode==OP_ADD&&parameter_kind==2)||use_fast_ink;
 reg grid_calc_quarter,grid_fetch_quarter;
 wire [4:0] grid_valid;reg [4:0] grid_quarter,grid_high;
 reg [ADD_AW:0] grid_beat[0:4];reg [31:0] grid_low;
 wire [31:0] grid_codes;
 tri_grid_add4 grid_math(.clk(clk),.reset(reset),.input_valid(add_fetch_valid&&grid_add),
  .input_a(grid_fetch_quarter?add_a_vector[63:32]:add_a_vector[31:0]),
  .input_b(grid_fetch_quarter?add_b_vector[63:32]:add_b_vector[31:0]),
  .zero_a(8'sd0),.zero_b(8'sd0),.zero_out(8'sd0),
  .clip_min(use_fast_ink?add_clip_min:8'sd0),.clip_max(8'sd127),.multiplier_a(use_fast_ink?frozen_rne_a:add_multiplier_a),.multiplier_b(use_fast_ink?frozen_rne_b:add_multiplier_b),
  .shift31(!use_fast_ink&&add_shift==31),.fused_clip(use_fast_ink||fused_clip),.valid(grid_valid),.output_data(grid_codes));
 wire add_pipe_valid1=grid_valid[0],add_pipe_valid2=grid_valid[1],add_pipe_valid3=grid_valid[2],add_pipe_valid4=grid_valid[3];
 wire add_pipe_valid5=grid_valid[4]&&grid_quarter[4];
 wire add_pipe_high5=grid_high[4];wire [ADD_AW:0] add_pipe_beat5=grid_beat[4];
 integer gm;
 always @(posedge clk)begin
  if(reset)begin
   grid_calc_quarter<=0;grid_fetch_quarter<=0;grid_quarter<=0;grid_high<=0;grid_low<=0;
   for(gm=0;gm<5;gm=gm+1)grid_beat[gm]<=0;
  end else begin
   if(add_calc_issue)begin
    grid_fetch_quarter<=grid_calc_quarter;
    if(grid_add)grid_calc_quarter<=~grid_calc_quarter;
   end
   grid_quarter<={grid_quarter[3:0],grid_fetch_quarter};
   grid_high<={grid_high[3:0],add_fetch_high};grid_beat[0]<=add_fetch_beat;
   for(gm=1;gm<5;gm=gm+1)grid_beat[gm]<=grid_beat[gm-1];
   if(grid_valid[4]&&!grid_quarter[4])grid_low<=grid_codes;
  end
 end

 function automatic [7:0] add_finalize;
  input signed [12:0] rounded;
  input signed [7:0] zero_point,clip_min,clip_max;
  input fused_clip;
  reg signed [13:0] with_zero;
  reg signed [7:0] saturated;
  begin
   with_zero=rounded+$signed(zero_point);
   if(with_zero>14'sd127)saturated=8'sd127;
   else if(with_zero< -14'sd128)saturated=-8'sd128;
   else saturated=with_zero[7:0];
   if(fused_clip&&clip_min==0&&saturated[7])add_finalize=0;
   else add_finalize=saturated;
  end
 endfunction

 wire fuse_active=state==S_FUSE_RUN;
 wire fuse_cmd_valid,fuse_read_ready,fuse_row_done;
 wire [31:0] fuse_cmd_addr;wire [19:0] fuse_cmd_beats;
 wire fuse_cache_write,fuse_cache_b,fuse_cache_read,fuse_result_write,fuse_result_high;
 wire [7:0] fuse_cache_waddr,fuse_cache_raddr,fuse_cache_braddr;
 wire [2:0] fuse_result_address;wire [63:0] fuse_result_data;
 wire [7:0] fuse_error;
 wire sem_lut_write,fuse_lut_write;
 wire [1:0] sem_lut_beat,fuse_lut_beat;
 wire [5:0] sem_lut_index,fuse_lut_index;
 wire outline_load_bad;
 wire [5:0] outline_value;
 a2_outline_rom outline(.index(fuse_active?fuse_lut_index:sem_lut_index),.beat(fuse_active?fuse_lut_beat:sem_lut_beat),.data(read_data),.value(outline_value),.load_bad(outline_load_bad));
 tri_a2_fusion_rows fusion_rows(
  .clk(clk),.reset(reset||state==S_IDLE||state==S_FAIL),.start(state==S_FUSE_START),
  .next_row(a2_fusion&&state==S_ADD_WRITE&&dma_done&&dma_error==0),
  .width(output_width),.height(output_height),.row_y(output_y),
  .index_base(input0_base),.boundary_base(input1_base),
  .near_base(active_scratch_base+desc[48]),.candidate_base(active_scratch_base+desc[50]),
  .outline_base(active_weights_base+desc[20]),
  .threshold_near(fusion_thresholds[15:0]),.threshold_strong(fusion_thresholds[31:16]),
  .cmd_valid(fuse_cmd_valid),.cmd_ready(cmd_ready&&fuse_active),
  .cmd_addr(fuse_cmd_addr),.cmd_beats(fuse_cmd_beats),
  .dma_done(dma_done&&fuse_active),.dma_error(dma_error),
  .read_data(read_data),.read_valid(read_valid&&fuse_active),.lut_data_bad(outline_load_bad),.read_ready(fuse_read_ready),
  .lut_write(fuse_lut_write),.lut_beat(fuse_lut_beat),.lut_index(fuse_lut_index),.lut_value(outline_value),
  .cache_write(fuse_cache_write),.cache_bank_b(fuse_cache_b),.cache_write_addr(fuse_cache_waddr),
  .cache_read(fuse_cache_read),.cache_read_addr(fuse_cache_raddr),.cache_b_read_addr(fuse_cache_braddr),
  .cache_data({add_a_hi_q,add_a_lo_q}),.boundary_data(add_b_lo_q[15:0]),
  .result_write(fuse_result_write),.result_address(fuse_result_address),
  .result_high(fuse_result_high),.result_data(fuse_result_data),
  .row_done(fuse_row_done),.error(fuse_error));
 wire sem_active=state==S_SEM_RUN;
 wire sem_cmd_valid,sem_read_ready,sem_row_done;
 wire [31:0] sem_cmd_addr;wire [19:0] sem_cmd_beats;
 wire sem_cache_write,sem_cache_read,sem_result_write,sem_result_high;
 wire [5:0] sem_cache_waddr,sem_cache_raddr;
 wire [2:0] sem_result_address;wire [63:0] sem_result_data;
 wire [7:0] sem_error;
 tri_a2_semantic_rows semantic_rows(
  .clk(clk),.reset(reset||state==S_IDLE||state==S_FAIL),.start(state==S_SEM_START),
  .next_row(a2_semantic&&state==S_ADD_WRITE&&dma_done&&dma_error==0),
  .width(output_width),.height(output_height),.row_y(output_y),
  .source_base(input0_base),.outline_base(active_weights_base+desc[20]),
  .cmd_valid(sem_cmd_valid),.cmd_ready(cmd_ready&&sem_active),
  .cmd_addr(sem_cmd_addr),.cmd_beats(sem_cmd_beats),
  .dma_done(dma_done&&sem_active),.dma_error(dma_error),
  .read_data(read_data),.read_valid(read_valid&&sem_active),.lut_data_bad(outline_load_bad),.read_ready(sem_read_ready),
  .lut_write(sem_lut_write),.lut_beat(sem_lut_beat),.lut_index(sem_lut_index),.lut_value(outline_value),
  .cache_write(sem_cache_write),.cache_write_addr(sem_cache_waddr),
  .cache_read(sem_cache_read),.cache_read_addr(sem_cache_raddr),
  .cache_data({add_a_hi_q,add_a_lo_q}),
  .result_write(sem_result_write),.result_address(sem_result_address),
  .result_high(sem_result_high),.result_data(sem_result_data),
  .row_done(sem_row_done),.error(sem_error));
 // Full32-bit height range is checked before the narrowed geometry is
 // accepted. h<=480: h*640=(4*h+h)<<7, h*2560=(h*640)<<2.
 wire [11:0] morph_height_times5={1'b0,desc[9][8:0],2'b00}+{3'b0,desc[9][8:0]};
 wire [31:0] morph_output_bytes={13'd0,morph_height_times5,7'd0};
 wire [31:0] morph_input_bytes=opcode==OP_ERODE?morph_output_bytes:{morph_output_bytes[29:0],2'd0};
 wire morph_active=state==S_MORPH_RUN;
 wire morph_opcode=opcode==OP_DILATE||opcode==OP_ERODE;
 wire [32:0] morph_source=input0_graph?{1'b0,active_input_base}:
     {1'b0,active_scratch_base}+{1'b0,desc[32]};
 wire [32:0] morph_destination={1'b0,active_scratch_base}+{1'b0,desc[5]};
 wire morph_cmd_valid,morph_cmd_write,morph_read_ready,morph_write_valid,morph_done;
 wire [31:0] morph_cmd_addr;wire [19:0] morph_cmd_beats;
 wire [127:0] morph_write_data;
 wire morph_cache_write,morph_cache_read;
 wire [6:0] morph_cache_waddr,morph_cache_raddr;wire[1:0] morph_cache_bank;
 wire [15:0] morph_cache_wdata;wire [7:0] morph_error;
 // Descriptor and active bases remain owned through operation_done.
 tri_a2_morph_rows #(.BORROW_CONFIG(1),.PRECHECKED_CONFIG(1)) morphology(
  .clk(clk),.reset(reset||state==S_IDLE||state==S_FAIL),.start(state==S_MORPH_START),
  .erode_mode(opcode==OP_ERODE),.height(desc[9][8:0]),
  .source_base(morph_source[31:0]),.destination_base(morph_destination[31:0]),.threshold(selected_morph_threshold),
  .busy(),.done(morph_done),.error(morph_error),
  .cmd_valid(morph_cmd_valid),.cmd_ready(cmd_ready&&morph_active),.cmd_write(morph_cmd_write),
  .cmd_addr(morph_cmd_addr),.cmd_beats(morph_cmd_beats),
  .dma_done(dma_done&&morph_active),.dma_error(dma_error),
  .read_data(read_data),.read_valid(read_valid&&morph_active),.read_ready(morph_read_ready),
  .write_data(morph_write_data),.write_valid(morph_write_valid),.write_ready(write_ready&&morph_active),
  .cache_write(morph_cache_write),.cache_write_bank(morph_cache_bank),.cache_write_addr(morph_cache_waddr),.cache_write_data(morph_cache_wdata),
  .cache_read(morph_cache_read),.cache_read_addr(morph_cache_raddr),.cache_read_data({add_b_lo_q[15:0],add_a_hi_q[15:0],add_a_lo_q[15:0]}));
 // Fixed AREA owns Add A/B/result and DMA exclusively until both output
 // row write responses complete. Existing NN clients remain quiescent.

 
 wire begin_cmd_valid,begin_cmd_write,begin_read_ready,begin_write_valid,begin_done,begin_result_write;
 wire [31:0] begin_cmd_addr;wire [19:0] begin_cmd_beats;wire [7:0] begin_error;
 
 wire [127:0] begin_result_data,begin_write_data;
 wire scratch_row_read,scratch_row_write,scratch_hist_parallel,scratch_area_read,scratch_area_write;wire [3:0] scratch_hist_write;
 wire [9:0] scratch_row_raddr;
 wire [8:0] scratch_row_waddr;wire [35:0] scratch_hist_raddr,scratch_hist_waddr;
 wire [1:0] scratch_row_bank;wire [15:0] scratch_row_wdata;wire [23:0] scratch_row_q;
 wire [75:0] scratch_hist_wdata,scratch_hist_q;
 wire [9:0] scratch_area_raddr,scratch_area_waddr;wire [39:0] scratch_area_wdata,scratch_area_q;
 a2_shared_scratch scratch(.clk(clk),.reset(reset),.render_owner(render_active),.render_read(render_sre),.render_ra0(render_sra0),.render_ra1(render_sra1),.render_wa(render_swa),.render_we(render_swe),.render_wd(render_swd),.render_q(render_sq),.begin_owner(begin_active),.area_owner(area_active),
  .row_read(scratch_row_read),.row_raddr(scratch_row_raddr),.row_write(scratch_row_write),.row_bank(scratch_row_bank),
  .row_waddr(scratch_row_waddr),.row_wdata(scratch_row_wdata),.row_q(scratch_row_q),
  .hist_parallel(scratch_hist_parallel),.hist_raddr(scratch_hist_raddr),.hist_write(scratch_hist_write),.hist_waddr(scratch_hist_waddr),.hist_wdata(scratch_hist_wdata),.hist_q(scratch_hist_q),
  .area_read(scratch_area_read),.area_raddr(scratch_area_raddr),.area_write(scratch_area_write),.area_waddr(scratch_area_waddr),.area_wdata(scratch_area_wdata),.area_q(scratch_area_q));
 a2_begin_dma #(.EXTERNAL_STORAGE(1)) begin_service(.clk(clk),.reset(reset),.start(state==S_BEGIN_START),
  .source_base(active_input_base),.arena_base(active_scratch_base),.done(begin_done),.error(begin_error),.threshold_out(frame_threshold),
  .cmd_valid(begin_cmd_valid),.cmd_ready(cmd_ready&&begin_active),.cmd_write(begin_cmd_write),.cmd_addr(begin_cmd_addr),.cmd_beats(begin_cmd_beats),
  .dma_done(dma_done&&begin_active),.dma_error(dma_error),.read_data(read_data),.read_valid(read_valid&&begin_active),.read_ready(begin_read_ready),
  .write_data(begin_write_data),.write_valid(begin_write_valid),.write_ready(write_ready&&begin_active),
  .result_write(begin_result_write),.result_waddr(begin_result_waddr),.result_data(begin_result_data),
  .result_raddr(begin_result_raddr),.result_q({add_result_hi_q,add_result_lo_q}),
  .row_read(scratch_row_read),.row_raddr(scratch_row_raddr),.row_write(scratch_row_write),.row_bank(scratch_row_bank),.row_waddr(scratch_row_waddr),.row_wdata(scratch_row_wdata),.row_q(scratch_row_q),
  .hist_parallel(scratch_hist_parallel),.hist_raddr(scratch_hist_raddr),.hist_write(scratch_hist_write),.hist_waddr(scratch_hist_waddr),.hist_wdata(scratch_hist_wdata),.hist_q(scratch_hist_q));

 wire [32:0] area_rgb={1'b0,active_input_base};
 wire [32:0] area_mask={1'b0,active_scratch_base}+33'd2121984;
 wire [32:0] area_dst={1'b0,active_scratch_base}+33'd256;
 wire area_cmd_valid,area_cmd_write,area_read_ready,area_write_valid,area_done;
 wire [31:0] area_cmd_addr;wire [19:0] area_cmd_beats;wire [7:0] area_error;
 wire area_cache_write,area_cache_b,area_cache_read,area_result_write;
 
 wire [127:0] area_result_data;
 tri_a2_area_rows #(.EXTERNAL_STORAGE(1),.Q20_MEAN(1)) area_rows(
  .clk(clk),.reset(reset||!(state==S_AREA_START||state==S_AREA_RUN)),.start(state==S_AREA_START),
  .source_base(area_rgb[31:0]),.closed_base(area_mask[31:0]),.arena_base(active_scratch_base),
  .done(area_done),.error(area_error),.debug_state(phase_debug[3:0]),.debug_core_state(phase_debug[7:4]),
  .cmd_valid(area_cmd_valid),.cmd_ready(cmd_ready&&area_active),.cmd_write(area_cmd_write),
  .cmd_addr(area_cmd_addr),.cmd_beats(area_cmd_beats),
  .dma_done(dma_done&&area_active),.dma_error(dma_error),
  .read_data(read_data),.read_valid(read_valid&&area_active),.read_ready(area_read_ready),
  .write_data(),.write_valid(area_write_valid),.write_ready(write_ready&&area_active),
  .cache_write(area_cache_write),.cache_b(area_cache_b),.cache_waddr(area_cache_waddr),
  .cache_read(area_cache_read),.cache_araddr(area_cache_araddr),.cache_braddr(area_cache_braddr),
  .cache_a_data({add_a_hi_q,add_a_lo_q}),.cache_b_data({add_b_hi_q,add_b_lo_q}),
  .result_write(area_result_write),.result_waddr(area_result_waddr),.result_data(area_result_data),
  .result_raddr(area_result_raddr),
  .ram_read(scratch_area_read),.ram_write(scratch_area_write),.ram_raddr(scratch_area_raddr),.ram_waddr(scratch_area_waddr),.ram_wdata(scratch_area_wdata),.ram_q(scratch_area_q));

 wire [63:0] result_vector;
 // Shared one-hot decode removes serial data mux stages at the exclusive
 // graph/DMA/result-RAM boundaries. Priorities are identical for all flags.
 wire cmd_addr_sel0=(render_active);
 wire cmd_addr_sel1=(res_active) && !((render_active));
 wire cmd_addr_sel2=(begin_active) && !((render_active) || (res_active));
 wire cmd_addr_sel3=(area_active) && !((render_active) || (res_active) || (begin_active));
 wire cmd_addr_sel4=(morph_active) && !((render_active) || (res_active) || (begin_active) || (area_active));
 wire cmd_addr_sel5=(fuse_active) && !((render_active) || (res_active) || (begin_active) || (area_active) || (morph_active));
 wire cmd_addr_sel6=(sem_active) && !((render_active) || (res_active) || (begin_active) || (area_active) || (morph_active) || (fuse_active));
 wire cmd_addr_sel7=(1'b1) && !((render_active) || (res_active) || (begin_active) || (area_active) || (morph_active) || (fuse_active) || (sem_active));
 wire write_data_sel0=(render_active);
 wire write_data_sel1=(res_active) && !((render_active));
 wire write_data_sel2=(begin_active) && !((render_active) || (res_active));
 wire write_data_sel3=(area_active) && !((render_active) || (res_active) || (begin_active));
 wire write_data_sel4=(morph_active) && !((render_active) || (res_active) || (begin_active) || (area_active));
 wire write_data_sel5=(state==S_ADD_WRITE) && !((render_active) || (res_active) || (begin_active) || (area_active) || (morph_active));
 wire write_data_sel6=(1'b1) && !((render_active) || (res_active) || (begin_active) || (area_active) || (morph_active) || (state==S_ADD_WRITE));
 wire result_vector_sel0=(arg_pack_write);
 wire result_vector_sel1=(input_result_write) && !((arg_pack_write));
 wire result_vector_sel2=(resize_result_write) && !((arg_pack_write) || (input_result_write));
 wire result_vector_sel3=(concat_result_write) && !((arg_pack_write) || (input_result_write) || (resize_result_write));
 wire result_vector_sel4=(a2_result_write) && !((arg_pack_write) || (input_result_write) || (resize_result_write) || (concat_result_write));
 wire result_vector_sel5=(ink_result_write) && !((arg_pack_write) || (input_result_write) || (resize_result_write) || (concat_result_write) || (a2_result_write));
 wire result_vector_sel6=(1'b1) && !((arg_pack_write) || (input_result_write) || (resize_result_write) || (concat_result_write) || (a2_result_write) || (ink_result_write));
 wire result_wdata_sel0=(render_result_we);
 wire result_wdata_sel1=(res_out_we) && !((render_result_we));
 wire result_wdata_sel2=(begin_result_write) && !((render_result_we) || (res_out_we));
 wire result_wdata_sel3=(area_result_write) && !((render_result_we) || (res_out_we) || (begin_result_write));
 wire result_wdata_sel4=(fuse_result_write) && !((render_result_we) || (res_out_we) || (begin_result_write) || (area_result_write));
 wire result_wdata_sel5=(sem_result_write) && !((render_result_we) || (res_out_we) || (begin_result_write) || (area_result_write) || (fuse_result_write));
 wire result_wdata_sel6=(1'b1) && !((render_result_we) || (res_out_we) || (begin_result_write) || (area_result_write) || (fuse_result_write) || (sem_result_write));
 wire [127:0] result_wdata=({128{result_wdata_sel0}} & (render_result_wd)) |
  ({128{result_wdata_sel1}} & (res_out_wd)) |
  ({128{result_wdata_sel2}} & (begin_result_data)) |
  ({128{result_wdata_sel3}} & (area_result_data)) |
  ({128{result_wdata_sel4}} & ({fuse_result_data,fuse_result_data})) |
  ({128{result_wdata_sel5}} & ({sem_result_data,sem_result_data})) |
  ({128{result_wdata_sel6}} & ({result_vector,result_vector}));
 wire main_command=state==S_PARAM_CMD||state==S_WEIGHT_CMD||state==S_BIAS_CMD||
                   state==S_ROW_CMD||state==S_ADD_A_CMD||state==S_ADD_B_CMD||
                   state==S_ADD_W_CMD||(sem_active&&sem_cmd_valid)||(fuse_active&&fuse_cmd_valid)||(morph_active&&morph_cmd_valid)||(area_active&&area_cmd_valid)||(begin_active&&begin_cmd_valid);
 wire writer_command=writer_state==W_CMD;
 assign cmd_valid=render_active?render_cv:res_active?res_cv:main_command||writer_command;
 assign cmd_write=render_active?render_cw:res_active?res_cw:begin_active?begin_cmd_write:area_active?area_cmd_write:morph_active?morph_cmd_write:state==S_ADD_W_CMD||writer_command;
 wire [31:0] main_dma_address;
 tri_dma_address address_math(
  .param_cmd(state==S_PARAM_CMD),.weight_cmd(state==S_WEIGHT_CMD),.bias_cmd(state==S_BIAS_CMD),
  .row_cmd(state==S_ROW_CMD),.add_a_cmd(state==S_ADD_A_CMD),.add_b_cmd(state==S_ADD_B_CMD),.add_w_cmd(state==S_ADD_W_CMD),
  .native_a16(native_a16),.gather_pw(gather_pw),.input_c8_major(input_c8_major&&!input_rgbx),.a2_argmax(a2_argmax),.a2_concat(a2_concat),.input_convert(input_convert),.resize_copy(resize_copy),
  .parameters_base(active_parameters_base),.weights_base(active_weights_base),.biases_base(active_biases_base),.scratch_base(head_rgbx?active_result_base:active_scratch_base),
  .input0_base(input0_base),.input1_base(input1_base),.parameter_offset(desc[24]<<6),.weight_offset(desc[20]),
  .slice_weight_offset(slice_weight_offset),.bias_offset(desc[22]),.row_plane_offset(row_plane_offset),.input0_row_bytes(input0_row_bytes),.output_offset(output_offset),
  .concat_offset({8'd0,concat_position,4'b0}),.add_offset({8'd0,add_offset_beats,4'd0}),.write_offset({8'd0,output_write_beat,4'd0}),
  .slice_block(slice_block),.row_load_block(row_load_block),.plane_bytes(plane_bytes),.plane_row_bytes(plane_row_bytes),
  .next_load_row(next_load_row),.output_y(output_y),.address(main_dma_address));
 assign cmd_addr=({32{cmd_addr_sel0}} & (render_ca)) |
  ({32{cmd_addr_sel1}} & (res_ca)) |
  ({32{cmd_addr_sel2}} & (begin_cmd_addr)) |
  ({32{cmd_addr_sel3}} & (area_cmd_addr)) |
  ({32{cmd_addr_sel4}} & (morph_cmd_addr)) |
  ({32{cmd_addr_sel5}} & (fuse_cmd_addr)) |
  ({32{cmd_addr_sel6}} & (sem_cmd_addr)) |
  ({32{cmd_addr_sel7}} & (main_dma_address));
 assign cmd_beats=render_active?render_cb:res_active?res_cb:begin_active?begin_cmd_beats:area_active?area_cmd_beats:morph_active?morph_cmd_beats:fuse_active?fuse_cmd_beats:sem_active?sem_cmd_beats:state==S_PARAM_CMD?(desc[25]<<2):
  state==S_WEIGHT_CMD?((output_c8_major&&!pointwise_rows?slice_weight_bytes:desc[21])>>4):state==S_BIAS_CMD?(native_a16?20'd4:(desc[23]>>4)):
  state==S_ROW_CMD?((input_rgbx?input0_row_bytes:input_c8_major?plane_row_bytes:input0_row_bytes)>>4):
  state==S_ADD_W_CMD&&(a2_argmax||fused_head)?20'd8:
  state==S_ADD_A_CMD&&resize_copy?(plane_row_bytes>>4):
  (state==S_ADD_A_CMD||state==S_ADD_B_CMD||state==S_ADD_W_CMD)?add_chunk_beats:writer_beats;
 assign read_ready=render_active?render_rr:res_active?res_rr:begin_active?begin_read_ready:area_active?area_read_ready:morph_active?morph_read_ready:fuse_active?fuse_read_ready:sem_active?sem_read_ready:(state==S_PARAM_READ&&!coefficient_setup_busy)||state==S_WEIGHT_READ||state==S_BIAS_READ||
                   state==S_ADD_A_READ||state==S_ADD_B_READ||
                   (state==S_ROW_READ&&cache_write_ready);
 assign write_data=({128{write_data_sel0}} & (render_wd)) |
  ({128{write_data_sel1}} & (res_wd)) |
  ({128{write_data_sel2}} & (begin_write_data)) |
  ({128{write_data_sel3}} & ({add_result_hi_q,add_result_lo_q})) |
  ({128{write_data_sel4}} & (morph_write_data)) |
  ({128{write_data_sel5}} & ({add_result_hi_q,add_result_lo_q})) |
  ({128{write_data_sel6}} & (output_fifo_q));
 assign write_valid=render_active?render_wv:res_active?res_wv:begin_active?begin_write_valid:area_active?area_write_valid:morph_active?morph_write_valid:state==S_ADD_WRITE||(writer_state==W_DATA&&fifo_count!=0);
 assign descriptor_ready=certificate_ready&&(state==S_IDLE||state==S_DESC);

 // No reset on memory ports: infer true synchronous RAM instead of FF muxes.
 always @(posedge clk)begin
  if((res_dw_we&&!res_dw_wa[8])||(state==S_ADD_A_READ&&read_valid)||sem_cache_write||(fuse_cache_write&&!fuse_cache_b)||(morph_cache_write&&morph_cache_bank==0)||(area_cache_write&&!area_cache_b))begin
   add_a_lo[res_dw_we?res_dw_wa[7:0]:(area_cache_write?area_cache_waddr:morph_cache_write?morph_cache_waddr:fuse_cache_write?fuse_cache_waddr:sem_cache_write?sem_cache_waddr:add_read_index[ADD_AW-1:0])]<=res_dw_we?res_dw_wd[63:0]:({read_data[63:16],morph_cache_write?morph_cache_wdata:read_data[15:0]});

  end
  if((res_dw_we&&!res_dw_wa[8])||(state==S_ADD_A_READ&&read_valid)||sem_cache_write||(fuse_cache_write&&!fuse_cache_b)||(morph_cache_write&&morph_cache_bank==1)||(area_cache_write&&!area_cache_b))
   add_a_hi[res_dw_we?res_dw_wa[7:0]:(area_cache_write?area_cache_waddr:morph_cache_write?morph_cache_waddr:fuse_cache_write?fuse_cache_waddr:sem_cache_write?sem_cache_waddr:add_read_index[ADD_AW-1:0])]<=res_dw_we?res_dw_wd[127:64]:morph_cache_write?{48'd0,morph_cache_wdata}:(read_data[127:64]);
  if((res_dw_we&&res_dw_wa[8])||(state==S_ADD_B_READ&&read_valid)||arg_result_write||(fuse_cache_write&&fuse_cache_b)||(morph_cache_write&&morph_cache_bank==2)||(area_cache_write&&area_cache_b))begin
   add_b_lo[res_dw_we?res_dw_wa[7:0]:(area_cache_write?area_cache_waddr:morph_cache_write?morph_cache_waddr:fuse_cache_write?fuse_cache_waddr:arg_result_write?a2_beat2[ADD_AW-1:0]:add_read_index[ADD_AW-1:0])]<=res_dw_we?res_dw_wd[63:0]:morph_cache_write?{48'd0,morph_cache_wdata}:(arg_result_write?{42'd0,arg_index,arg_score}:read_data[63:0]);
  end
  if((res_dw_we&&res_dw_wa[8])||(state==S_ADD_B_READ&&read_valid)||(area_cache_write&&area_cache_b))begin
   add_b_hi[res_dw_we?res_dw_wa[7:0]:(area_cache_write?area_cache_waddr:add_read_index[ADD_AW-1:0])]<=res_dw_we?res_dw_wd[127:64]:(read_data[127:64]);
  end
  if(res_dw_re||add_calc_issue||arg_issue||sem_cache_read||fuse_cache_read||morph_cache_read||area_cache_read)begin
   add_a_lo_q<=add_a_lo[res_active?res_dw_ra[7:0]:area_cache_read?area_cache_araddr:morph_cache_read?morph_cache_raddr:fuse_cache_read?fuse_cache_raddr:sem_cache_read?sem_cache_raddr:resize_copy?(add_calc_beat>>1):add_calc_beat[ADD_AW-1:0]];


  end
  if(res_dw_re||add_calc_issue||arg_issue||sem_cache_read||fuse_cache_read||morph_cache_read||area_cache_read)begin
   add_a_hi_q<=add_a_hi[res_active?res_dw_ra[7:0]:area_cache_read?area_cache_araddr:morph_cache_read?morph_cache_raddr:fuse_cache_read?fuse_cache_raddr:sem_cache_read?sem_cache_raddr:resize_copy?(add_calc_beat>>1):add_calc_beat[ADD_AW-1:0]];
   add_b_hi_q<=add_b_hi[res_active?res_dw_ra[7:0]:area_cache_read?area_cache_braddr:add_calc_beat[ADD_AW-1:0]];
  end
  if(head_take||res_dw_re||add_calc_issue||arg_issue||arg_pack_issue||fuse_cache_read||morph_cache_read||area_cache_read)add_b_lo_q<=add_b_lo[head_take?row_output_count[ADD_AW-1:0]:res_active?res_dw_ra[7:0]:area_cache_read?area_cache_braddr:morph_cache_read?morph_cache_raddr:fuse_cache_read?fuse_cache_braddr:add_calc_beat[ADD_AW-1:0]];
  add_result_lo_q<=add_result_lo[add_result_read_address];
  add_result_hi_q<=add_result_hi[add_result_read_address];
 end
 wire [63:0] add_final_vector;
 wire [63:0] ink_final_vector;
 wire [255:0] ink_sum_value;
 
 
 wire [63:0] resize_vector;
 
 wire [63:0] input_vector;
 genvar il;
 generate for(il=0;il<3;il=il+1)begin: input_lut_lanes
  wire [9:0] sum={2'd0,add_a_vector[il*8+:8]}+{2'd0,add_a_vector[il*8+32+:8]}+
                 {2'd0,add_b_vector[il*8+:8]}+{2'd0,add_b_vector[il*8+32+:8]}+10'd2;
  tri_ink_lut #(.OUTPUT_LUT(0)) lut(.code(sum[9:2]),.value(input_vector[il*8+:8]));
 end endgenerate
 assign input_vector[63:24]=40'd0;
 // One write port per bank. The two arithmetic clients are exclusive;
 // separate procedural write addresses would prevent RAM inference.
 wire result_write=arg_pack_write||input_result_write||resize_result_write||ink_result_write||a2_result_write||concat_result_write||add_pipe_valid5;
 wire result_high=concat_result_write?concat_high:a2_result_write?a2_high2:ink_result_write?ink_high:add_pipe_high5;
 wire [ADD_AW-1:0] result_address=arg_pack_write?(add_fetch_beat>>4):(input_result_write||resize_result_write)?add_fetch_beat[ADD_AW-1:0]:
                                concat_result_write?concat_beat[ADD_AW-1:0]:a2_result_write?a2_beat2[ADD_AW-1:0]:ink_result_write?ink_beat[ADD_AW-1:0]:add_pipe_beat5[ADD_AW-1:0];
 assign result_vector=({64{result_vector_sel0}} & (arg_pack_word)) |
  ({64{result_vector_sel1}} & (input_vector)) |
  ({64{result_vector_sel2}} & (resize_vector)) |
  ({64{result_vector_sel3}} & (concat_result_vector)) |
  ({64{result_vector_sel4}} & (a2_result_vector)) |
  ({64{result_vector_sel5}} & (ink_final_vector)) |
  ({64{result_vector_sel6}} & (add_final_vector));
 wire selected_result_high=arg_pack_write?add_fetch_beat[3]:input_result_write?add_fetch_high:result_high;
 wire [31:0] grid_ink_vector_index=((add_offset_beats+grid_beat[4])<<1)+grid_high[4];
 wire grid_ink_tail=use_fast_ink&&output_channels[2:0]!=0&&grid_ink_vector_index>=ink_tail_start;
 genvar al;
 generate for(al=0;al<8;al=al+1)begin:add_final_lanes
  // All branch sums and the fast SRDHM-half step are exclusive. Mux their
  // operands before ONE adder per lane instead of duplicating wide adders.
  wire signed [31:0] sum_left=ink_state==I_SEND_O?($signed(ink_sum[al*32+:32])>>>1):
      ink_state==I_IDLE?($signed({{24{add_a_vector[al*8+7]}},add_a_vector[al*8+:8]})<<<19):$signed(ink_scaled_a[al*32+:32]);
  wire signed [31:0] sum_right=ink_state==I_SEND_O?$signed({31'd0,ink_sum[al*32]}):
      ink_state==I_IDLE?($signed({{24{add_b_vector[al*8+7]}},add_b_vector[al*8+:8]})<<<19):$signed(ink_qout[al*32+:32]);
  assign ink_sum_value[al*32+:32]=sum_left+sum_right;
  if(al<4)assign add_final_vector[al*8+:8]=grid_ink_tail&&al>=output_channels[2:0]?8'd0:grid_low[al*8+:8];
  else assign add_final_vector[al*8+:8]=grid_ink_tail&&al>=output_channels[2:0]?8'd0:grid_codes[(al-4)*8+:8];
  // I_FAST_O receives SRDHM(sum, 0.5) in ink_sum. Preserve the separate
  // RoundingDivideByPOT(18), including negative half ties away from zero.
  wire signed [31:0] fast_half=$signed(ink_sum[al*32+:32]);
  wire signed [31:0] fast_scaled=(fast_half>>>18)+
      ((fast_half[17:0]>(18'h1ffff+{17'd0,fast_half[31]}))?32'sd1:32'sd0);
  wire [31:0] final_scaled=ink_state==I_FAST_O?fast_scaled:ink_qout[al*32+:32];
  assign ink_final_vector[al*8+:8]=ink_mask[al]?add_finalize({{10{final_scaled[31]}},final_scaled},8'sd0,add_clip_min,add_clip_max,1'b1):8'd0;
  assign resize_vector[al*8+:8]=(slice_block+1<output_blocks||output_channels[2:0]==0||al<output_channels[2:0])?
                               add_a_vector[al*8+:8]:8'd0;
 end endgenerate
 always @(posedge clk)begin
  if(render_result_we||res_out_we||(result_write&&(resize_result_write||!selected_result_high))||(sem_result_write&&!sem_result_high)||(fuse_result_write&&!fuse_result_high)||area_result_write||begin_result_write)
   add_result_lo[render_result_we?render_result_wa:(res_out_we?res_out_wa:(begin_result_write?begin_result_waddr:area_result_write?area_result_waddr:fuse_result_write?fuse_result_address:sem_result_write?sem_result_address:result_address))]<=result_wdata[63:0];
  if(render_result_we||res_out_we||(result_write&&(resize_result_write||selected_result_high))||(sem_result_write&&sem_result_high)||(fuse_result_write&&fuse_result_high)||area_result_write||begin_result_write)
   add_result_hi[render_result_we?render_result_wa:(res_out_we?res_out_wa:(begin_result_write?begin_result_waddr:area_result_write?area_result_waddr:fuse_result_write?fuse_result_address:sem_result_write?sem_result_address:result_address))]<=result_wdata[127:64];
 end
 a2_resident_external resident(.clk(clk),.reset(reset),.start(state==S_RES_START),.width(output_width[7:0]),.height(output_height[7:0]),.blocks(output_blocks[2:0]),.channels(output_channels[5:0]),
 .input_base(active_scratch_base+input0_offset),.output_base(active_scratch_base+output_offset),.profiles_base(active_parameters_base+desc[24]),.weights_base(active_weights_base+desc[20]),
 .done(res_done),.error(res_error),.debug_state(),.cmd_valid(res_cv),.cmd_ready(cmd_ready&&res_active),.cmd_write(res_cw),.cmd_addr(res_ca),.cmd_beats(res_cb),.dma_done(dma_done&&res_active),.dma_error(dma_error),.read_data(read_data),.read_valid(read_valid&&res_active),.read_ready(res_rr),.write_data(res_wd),.write_valid(res_wv),.write_ready(write_ready&&res_active),
 .profile_bias_bad(native_bias_bad),.profile_coeff_busy(coefficient_setup_busy),.profile_bias_data(q34_biases_q),.profile_multiplier_data(multipliers_q),.profile_shift_data(shifts_q),.profile_load(res_profile_load),.profile_load_beat(res_profile_beat),.profile_load_data(res_profile_data),
 .rowq0(res_rowq0),.rowq1(res_rowq1),.rowq2(res_rowq2),.dwq(res_dw_bank?{add_b_hi_q,add_b_lo_q}:{add_a_hi_q,add_a_lo_q}),.outq({add_result_hi_q,add_result_lo_q}),.weightq(standard_weight_q),
 .row_re(res_row_re),.row_we(res_row_we),.row_slot(res_row_slot),.row_ra(res_row_ra),.row_wa(res_row_wa),.row_wd(res_row_wd),
 .dw_re(res_dw_re),.dw_we(res_dw_we),.dw_ra(res_dw_ra),.dw_wa(res_dw_wa),.dw_wd(res_dw_wd),
 .weight_re(res_weight_re),.weight_we(res_weight_we),.weight_ra(res_weight_ra),.weight_wa(res_weight_wa),.weight_wd(res_weight_wd),
 .add_skip(res_add_skip),.out_we(res_add_low),.out_ra(res_out_ra),.out_wa(res_out_wa),.out_wd(res_out_wd),
 .mac_valid(res_mac_valid),.mac_first(res_mac_first),.mac_last(res_mac_last),.mac_pw(res_mac_pw),.mac_ready(conv_input_ready),.mac_result_valid(conv_output_valid&&res_active),.mac_error(conv_output_error),.mac_overflow(conv_accumulator_overflow),.mac_result(conv_output_codes_a16),
 .mac_a(res_mac_a),.mac_a1(res_mac_a1),.mac_a2(res_mac_a2),.mac_weight(res_mac_weight),.mac_bias(res_mac_bias),.mac_multiplier(res_mac_multiplier),.mac_shift(res_mac_shift),.mac_mask(res_mac_mask),.dw_valid(),.pw_valid(),.dw_codes(),.pw_codes(),.result_y(),.result_x(),.result_block());
 a2_render_external #(.FROM_AREA_MEAN(1),.FAST_FIXED_PALETTE(1)) render(.clk(clk),.reset(reset),.start(state==S_RENDER_START),.corner_enable(1'b1),.input_base(active_input_base),.output_base(leased_render_destination),.index_base(active_scratch_base+32'd30976),.palette_base(active_parameters_base+desc[20]),.mean_base(32'h03a00000),
 .scratch_q(render_sq),.result_q({add_result_hi_q,add_result_lo_q}),.scratch_re(render_sre),.scratch_ra0(render_sra0),.scratch_ra1(render_sra1),.scratch_wa(render_swa),.scratch_we(render_swe),.scratch_wd(render_swd),
 .result_we(render_result_we),.result_wa(render_result_wa),.result_ra(render_result_ra),.result_wd(render_result_wd),
 .done(render_done),.error(render_error),.debug_state(),.cmd_valid(render_cv),.cmd_ready(cmd_ready&&render_active),.cmd_write(render_cw),.cmd_addr(render_ca),.cmd_beats(render_cb),.dma_done(dma_done&&render_active),.dma_error(dma_error),.read_data(read_data),.read_valid(read_valid&&render_active),.read_ready(render_rr),.write_data(render_wd),.write_valid(render_wv),.write_ready(write_ready&&render_active));

`ifdef VERILATOR
 always @(posedge clk)if(!reset&&main_command)begin
  if(gather_pw!==gather_pw_next||resize_copy!==resize_copy_next)$fatal(1,"stale address mode predecode");
 end
`endif
 `ifdef VERILATOR
 always @(posedge clk)if(!reset)begin
  if(state==S_WEIGHT_CMD&&opcode==OP_CONV&&!has_bias)$fatal(1,"certified Conv bias flag contract");
  if(coefficient_consume&&coefficient_setup_busy)$fatal(1,"coefficient write overlaps compute");
 end
 `endif
 integer i;
`ifdef VERILATOR
 // The storage optimization is valid only after every previous Q34 consumer
 // has drained. Exercise this at every bias replacement in the real APB test.
 always @(posedge clk)if(!reset&&native_a16&&state==S_BIAS_READ&&read_valid)begin
  if(window_pipe_valid||conv_output_valid||conv_core.requant_pending||conv_core.requant.state!=0)
   $fatal(1,"Q34 coefficient slice replaced while a consumer is pending");
 end
`endif
 always @(posedge clk)begin
  if(reset)begin
   standard_output_stride<=0;depthwise_output_stride<=0;state<=S_IDLE;writer_state<=W_IDLE;operation_done<=0;operation_error<=0;descriptor_upper_nonzero<=0;morph_reserved_nonzero<=0;area_reserved_nonzero<=0;descriptor_common_bad<=0;frame_mean_valid<=0;frame_begin_valid<=0;geometry0_upper_bad<=0;geometry1_upper_bad<=0;
   stem_output_block<=0;stem_x<=0;stem_y<=0;stem_write_tile<=0;
   stem_terms<=0;stem_emit_weights<=0;stem_emit_last<=0;
   for(i=0;i<8;i=i+1)stem_buffer[i]<=0;
   parameter_beat<=0;weight_beat<=0;bias_beat<=0;parameter_kind<=0;parameter_item<=0;parameter_bad<=0;fusion_thresholds<=0;
   output_y<=0;issue_x<=0;issue_block<=0;active_output_block<=0;result_output_block<=0;next_load_row<=0;
   slice_block<=0;row_load_block<=0;slice_weight_offset<=0;row_plane_offset<=0;pointwise_started<=0;
   row_all_issued<=0;row_output_count<=0;
   fifo_read_pointer<=0;fifo_write_pointer<=0;fifo_count<=0;pack_half<=0;pack_low<=0;rgbx_count<=0;rgbx_partial<=0;
   output_write_beat<=0;writer_beats<=0;writer_sent<=0;
   add_multiplier_a<=0;add_multiplier_b<=0;add_shift<=0;add_zero_a<=0;add_zero_b<=0;
   add_zero_output<=0;add_clip_min<=-8'sd128;add_clip_max<=8'sd127;
   ink_multiplier_a<=0;ink_multiplier_b<=0;ink_multiplier_o<=0;
   ink_shift_a<=0;ink_shift_b<=0;ink_shift_o<=0;ink_left_shift<=0;
   ink_state<=I_IDLE;ink_a<=0;ink_b<=0;ink_scaled_a<=0;ink_sum<=0;ink_mask<=0;ink_high<=0;ink_beat<=0;
   add_chunk_beats<=0;add_read_index<=0;add_calc_beat<=0;add_write_index<=0;
   add_calc_high<=0;add_offset_beats<=0;concat_position<=0;
   add_fetch_valid<=0;add_fetch_high<=0;add_fetch_beat<=0;arg_fetch_valid<=0;arg_pack_valid<=0;

   for(i=0;i<8;i=i+1)begin conv_input_zero[i]<=0;conv_output_zero[i]<=0;conv_lane_mask[i]<=0;conv_clip_min[i]<=-8'sd128;conv_clip_max[i]<=8'sd127;end
  end else begin
   operation_done<=0;

    add_fetch_valid<=add_calc_issue;
    arg_fetch_valid<=head_take;
    if(head_take)begin ink_b[127:0]<=conv_output_codes_a16;add_fetch_beat<=row_output_count[ADD_AW:0];end
    arg_pack_valid<=arg_pack_issue;
    if(arg_issue||arg_pack_issue)begin add_fetch_beat<=add_calc_beat;add_calc_beat<=add_calc_beat+1'b1;end
    if(arg_pack_valid)pack_low<=arg_pack_word;
    if(add_calc_issue)begin
     add_fetch_beat<=add_calc_beat;add_fetch_high<=resize_copy?add_calc_beat[0]:add_calc_high;
     if(resize_copy)add_calc_beat<=add_calc_beat+1'b1;
     else if(grid_add&&!grid_calc_quarter)begin end
     else if(add_calc_high)begin add_calc_high<=0;add_calc_beat<=add_calc_beat+1'b1;end
     else add_calc_high<=1;
    end
   // All six frozen640 Add profiles use the exhaustive-verified Grid RNE path.
   // Reject unexpected coefficients instead of silently using a different rule.
   if(state==S_ADD_A_CMD&&ink_add&&!use_fast_ink)begin operation_error<=8'h4e;state<=S_FAIL;end

   if(descriptor_valid&&descriptor_ready)begin
    if(descriptor_first)begin
     if(operation==0)begin frame_mean_valid<=0;frame_begin_valid<=0;end
     descriptor_common_bad<=descriptor_data[31:0]!=32'h384f3756||descriptor_data[63:32]!=2||descriptor_data[95:64]!={25'd0,operation};
     geometry0_upper_bad<=geometry0_beat_bad;geometry1_upper_bad<=geometry1_beat_bad;
    end else begin
     if(descriptor_beat==7)descriptor_common_bad<=descriptor_common_bad||descriptor_data[63:32]!=2;
     geometry0_upper_bad<=geometry0_upper_bad||geometry0_beat_bad;
     geometry1_upper_bad<=geometry1_upper_bad||geometry1_beat_bad;
    end
    // Include the final beat before S_CHECK; first clears a preceding job's
    // flag even when that preceding legacy job intentionally ignored it.
    if(descriptor_first)area_reserved_nonzero<=area_reserved_beat_nonzero;
    else area_reserved_nonzero<=area_reserved_nonzero||area_reserved_beat_nonzero;
    if(descriptor_first)morph_reserved_nonzero<=morph_reserved_beat_nonzero;
    else morph_reserved_nonzero<=morph_reserved_nonzero||morph_reserved_beat_nonzero;
    if(descriptor_first)descriptor_upper_nonzero<=descriptor_beat>=13&&(|descriptor_data);
    else if(descriptor_beat>=13)descriptor_upper_nonzero<=descriptor_upper_nonzero||(|descriptor_data);
    state<=S_DESC;
    if(descriptor_first)operation_error<=0;
    if(descriptor_last)state<=S_CHECK;
   end

   // The writer runs beside the convolution request scheduler.
   if(writer_state==W_IDLE&&writer_may_start)begin
    writer_beats<=fifo_count>=CONV_WRITE_BEATS?CONV_WRITE_BEATS:fifo_count;writer_state<=W_CMD;
   end else if(writer_state==W_CMD&&cmd_ready)begin
    writer_sent<=0;writer_state<=W_DATA;
   end else if(writer_state==W_DATA)begin
    if(fifo_pop)writer_sent<=writer_sent+1'b1;
    if(dma_done)begin
     if(dma_error!=0||writer_finish_mismatch)begin operation_error<=8'h48;state<=S_FAIL;end
     else begin output_write_beat<=output_write_beat+writer_beats;writer_state<=W_IDLE;end
    end
   end

   if(!res_active&&conv_output_valid&&conv_output_ready)begin
    row_output_count<=row_output_count+1'b1;
    if(conv_output_error||conv_accumulator_overflow)begin operation_error<=8'h47;state<=S_FAIL;end
    if(!head_rgbx)begin
     if(native_a16)begin fifo_write_pointer<=fifo_write_pointer+1'b1;pack_half<=0;end
     else if(!pack_half)begin pack_low<=clipped_conv_codes;pack_half<=1;end
     else begin fifo_write_pointer<=fifo_write_pointer+1'b1;pack_half<=0;end
    end
   end
   if(head_emit)begin
    rgbx_count<=rgbx_count+1'b1;
    if(rgbx_count==3)fifo_write_pointer<=fifo_write_pointer+1'b1;
    else rgbx_partial[rgbx_count*32+:32]<={8'd0,head_pixel};
   end
   if(window_pipe_valid&&conv_input_ready&&window_pipe_last)
    result_output_block<=window_pipe_output_block;
   if(fifo_pop)fifo_read_pointer<=fifo_read_pointer+1'b1;
   case({fifo_push,fifo_pop})
    2'b10:fifo_count<=fifo_count+1'b1;
    2'b01:fifo_count<=fifo_count-1'b1;
    default:begin end
   endcase

   if(gather_pw&&state==S_ROW_READ&&read_valid&&read_ready)add_read_index<=add_read_index+1'b1;
   case(state)
    S_RENDER_START:state<=S_RENDER_RUN;
    S_RENDER_RUN:if(render_done)begin operation_error<=render_error;state<=render_error!=0?S_FAIL:S_FINISH;end
    S_RES_START:state<=S_RES_RUN;
    S_RES_RUN:if(res_done)begin operation_error<=res_error;state<=res_error!=0?S_FAIL:S_FINISH;end
    S_IDLE:begin end
    S_DESC:begin end
    S_CHECK:if(certificate_valid)begin
     parameter_beat<=0;parameter_bad<=0;slice_block<=0;slice_weight_offset<=0;output_write_beat<=0;row_plane_offset<=0;pointwise_started<=0;add_offset_beats<=0;
     if(!certificate_pass)begin operation_error<=8'he4;state<=S_FAIL;end
     else begin
      if(opcode==4'd15)begin
      if(!frame_mean_valid||!leased_render_destination_known||desc[4]!=32'h51323032||desc[6]!=921600||desc[8]!=1||desc[9]!=360||desc[10]!=640||desc[12]!=0||desc[21]!=192||desc[25]!=0||desc[30]!=1||desc[32]!=30976||desc[33]!=15360||
       desc[5][3:0]!=0||desc[20][3:0]!=0||{1'b0,leased_render_destination}+33'd921600>33'h10000000||
       {1'b0,active_input_base}+33'd921600>33'h10000000||{1'b0,active_scratch_base}+33'd2795776>33'h10000000||
       {1'b0,active_parameters_base}+{1'b0,desc[20]}+33'd192>33'h10000000||
       ({1'b0,leased_render_destination}<{1'b0,active_input_base}+33'd921600&&{1'b0,active_input_base}<{1'b0,leased_render_destination}+33'd921600)||
       ({1'b0,leased_render_destination}<{1'b0,active_scratch_base}+33'd2795776&&{1'b0,active_scratch_base}<{1'b0,leased_render_destination}+33'd921600)||
       ({1'b0,leased_render_destination}<{1'b0,active_parameters_base}+{1'b0,desc[20]}+33'd192&&{1'b0,active_parameters_base}+{1'b0,desc[20]}<{1'b0,leased_render_destination}+33'd921600))begin operation_error<=8'hd1;state<=S_FAIL;end
      else state<=S_RENDER_START;
     end
      else if(opcode==14)state<=S_RES_START;
      else if(opcode==OP_BEGIN||opcode==OP_AREA)begin
       if({1'b0,active_input_base}+33'd921600>33'h10000000||{1'b0,active_scratch_base}+33'd2795776>33'h10000000||
        ({1'b0,active_input_base}<{1'b0,active_scratch_base}+33'd2795776&&{1'b0,active_scratch_base}<{1'b0,active_input_base}+33'd921600))begin operation_error<=8'h81;state<=S_FAIL;end
       else state<=opcode==OP_BEGIN?S_BEGIN_START:S_AREA_START;
      end else if(morph_opcode)begin
       if({1'b0,active_scratch_base}+33'd2795776>33'h10000000||(opcode==OP_DILATE&&(desc[48]==0?!frame_begin_valid:(desc[48]<48400||desc[48]>33292800))))begin operation_error<=8'h61;state<=S_FAIL;end else state<=S_MORPH_START;
      end else if(nop)state<=S_FINISH;
      else if(input_convert)begin output_y<=0;add_offset_beats<=0;add_chunk_beats<=160;state<=S_ADD_A_CMD;end
      else if(opcode==OP_RESIZE)begin output_y<=0;row_plane_offset<=0;add_offset_beats<=0;add_chunk_beats<=output_width>>1;state<=S_ADD_A_CMD;end
      else state<=S_PARAM_CMD;
     end
    end
    S_PARAM_CMD:if(cmd_ready)begin parameter_beat<=0;state<=S_PARAM_READ;end
    S_PARAM_READ:begin
     if(read_valid&&read_ready)begin
      case(parameter_beat[1:0])
       0:begin
        parameter_kind<=read_data[35:32];parameter_item<=read_data[103:96];
        if(opcode==OP_ADD&&native_a16&&read_data[63:32]!=7)parameter_bad<=1;
        if(read_data[31:0]!=32'h38523756||read_data[95:64]!=operation||
           read_data[103:96]>7||
           (opcode==OP_CONV&&read_data[127:96]!=(parameter_beat>>2))||
           (opcode==OP_CONV&&read_data[63:32]!=1&&read_data[63:32]!=3&&read_data[63:32]!=5)||
           (opcode==OP_CONV&&(read_data[63:32]==5)!=native_a16)||
           (opcode==OP_ADD&&read_data[63:32]!=2&&read_data[63:32]!=4&&read_data[63:32]!=6&&read_data[63:32]!=7)||
           (opcode==OP_ADD&&((read_data[63:32]==6||read_data[63:32]==7)!=native_a16))||
           (opcode==OP_ADD&&native_a16&&read_data[127:96]!=0)||
           (opcode==OP_CLIP&&(!native_a16||(read_data[63:32]!=8&&read_data[63:32]!=9&&read_data[63:32]!=10&&read_data[63:32]!=11)||read_data[127:96]!=0))||
           (opcode==OP_ADD&&read_data[63:32]==4&&read_data[127:96]!=0)||
           (parameter_beat!=0&&read_data[35:32]!=parameter_kind))parameter_bad<=1;
       end
       1:begin
        if(parameter_kind==11)fusion_thresholds<=read_data[31:0];
        if(parameter_kind==2)begin
         if(read_data[119:96]!=0)parameter_bad<=1;
         add_multiplier_a<=read_data[31:0];add_multiplier_b<=read_data[63:32];
         add_shift<=read_data[69:64];
         add_zero_a<=read_data[103:96];add_zero_b<=read_data[111:104];add_zero_output<=read_data[119:112];
        end else if(parameter_kind==4)begin
         ink_multiplier_a<=read_data[31:0];ink_multiplier_b<=read_data[63:32];ink_multiplier_o<=read_data[95:64];
         ink_shift_a<=read_data[103:96];ink_shift_b<=read_data[111:104];ink_shift_o<=read_data[119:112];ink_left_shift<=read_data[127:120];
         if(read_data[31]||read_data[63]||read_data[95])parameter_bad<=1;
        end
       end
       2:if(parameter_kind==4&&read_data!=0)parameter_bad<=1; // Frozen Add offsets and reserved word are zero.
       3:begin
        if(parameter_kind==1||parameter_kind==3||parameter_kind==5)begin
         if(read_data[89:82]!=parameter_lane_mask)parameter_bad<=1;
         if(parameter_item==0)conv_relu<=read_data[103:96]==0;
         else if(fused_clip&&conv_relu!=(read_data[103:96]==0))parameter_bad<=1;
         if(read_data[81:64]!=0||(fused_clip&&(read_data[111:104]!=127||(read_data[103:96]!=0&&read_data[103:96]!=128))))parameter_bad<=1;
         conv_input_zero[parameter_item]<=read_data[72:64];conv_output_zero[parameter_item]<=read_data[81:73];
         conv_lane_mask[parameter_item]<=read_data[89:82];
         conv_clip_min[parameter_item]<=read_data[103:96];conv_clip_max[parameter_item]<=read_data[111:104];
         if(parameter_kind==5&&(read_data[63:0]!=0||read_data[81:64]!=0||read_data[127:90]!=0))parameter_bad<=1;
        end else if(parameter_kind==2||parameter_kind==4)begin
         if(fused_clip&&(read_data[111:104]!=127||(read_data[103:96]!=0&&read_data[103:96]!=128)))parameter_bad<=1;
         add_clip_min<=read_data[103:96];add_clip_max<=read_data[111:104];
         if(parameter_kind==4&&(read_data[95:0]!=0||read_data[127:112]!=0))parameter_bad<=1;
        end
       end
      endcase
      // Native Add has no coefficients or zero points. All payload words
      // are reserved zero; the kind alone selects residual/context math.
      if((opcode==OP_ADD||opcode==OP_CLIP)&&native_a16&&parameter_beat[1:0]!=0&&
         ((parameter_kind==11&&parameter_beat[1:0]==1)?(read_data[127:32]!=0):(read_data!=0)))parameter_bad<=1;
      parameter_beat<=parameter_beat+1'b1;
     end
     if(dma_done)begin
      if(dma_error!=0||parameter_bad)begin operation_error<=8'h42;state<=S_FAIL;end
      else state<=S_DISPATCH;
     end
    end
    S_DISPATCH:if(!coefficient_setup_busy)begin
     standard_output_stride<=descriptor_kernel_tiles*input0_blocks;depthwise_output_stride<=ink_dw_rows?kernel_w:descriptor_kernel_tiles;
     if(opcode==OP_CONV)begin weight_beat<=0;state<=S_WEIGHT_CMD;end
     else if(a2_fusion)begin output_y<=0;add_offset_beats<=0;add_chunk_beats<=8;state<=S_FUSE_START;end
     else if(a2_semantic)begin output_y<=0;add_offset_beats<=0;add_chunk_beats<=8;state<=S_SEM_START;end
     else if(a2_argmax)begin output_y<=0;slice_block<=0;row_plane_offset<=0;add_offset_beats<=0;add_chunk_beats<=output_width;state<=S_ADD_A_CMD;end
     else if(a2_concat)begin concat_position<=0;row_plane_offset<=0;slice_weight_offset<=0;add_offset_beats<=0;add_chunk_beats<=concat_plane_beats>=ADD_CHUNK_BEATS?ADD_CHUNK_BEATS:concat_plane_beats;state<=S_ADD_A_CMD;end
     else if(opcode==OP_ADD)begin ink_state<=I_IDLE;add_offset_beats<=0;add_chunk_beats<=output_ddr_beats>=ADD_CHUNK_BEATS?ADD_CHUNK_BEATS:output_ddr_beats;state<=S_ADD_A_CMD;end
     else begin operation_error<=8'h44;state<=S_FAIL;end
    end
    S_WEIGHT_CMD:if(cmd_ready)begin weight_beat<=0;state<=S_WEIGHT_READ;end
    S_WEIGHT_READ:begin
     if(read_valid)begin
      if(depthwise)begin
       if(DEPTHWISE_ROWS!=3&&UNIFIED_DW==0)depthwise_tiles[weight_beat][63:0]<=read_data[63:0];
      end
      weight_beat<=weight_beat+1'b1;
     end
     if(dma_done)begin
      if(dma_error!=0)begin operation_error<=8'h45;state<=S_FAIL;end
      else if(stem_pair)begin
       stem_output_block<=0;stem_x<=0;stem_y<=0;stem_write_tile<=0;stem_terms<=0;
       for(i=0;i<8;i=i+1)stem_buffer[i]<=0;
       state<=S_STEM_READ;
      end else if(has_bias)begin bias_beat<=0;state<=S_BIAS_CMD;end
      else state<=S_LAYER_INIT;
     end
    end
    S_STEM_READ:if(LEGACY_STEM_ENABLED!=0)state<=S_STEM_APPEND;else begin operation_error<=8'h44;state<=S_FAIL;end
    S_STEM_APPEND:if(LEGACY_STEM_ENABLED!=0)begin
     if(stem_terms>=5||stem_source_last)begin
      for(i=0;i<8;i=i+1)begin
       stem_emit_weights[i*64+:64]<=stem_appended[i][63:0];
       stem_buffer[i]<=stem_appended[i]>>64;
      end
      stem_terms<=stem_source_last?0:stem_terms+3-8;
      stem_emit_last<=stem_source_last;state<=S_STEM_WRITE;
     end else begin
      for(i=0;i<8;i=i+1)stem_buffer[i]<=stem_appended[i];
      stem_terms<=stem_terms+3;state<=S_STEM_READ;
     end
     if(!stem_source_last)begin
      if(stem_y==2)begin stem_y<=0;stem_x<=stem_x+1'b1;end
      else stem_y<=stem_y+1'b1;
     end
    end else begin operation_error<=8'h44;state<=S_FAIL;end
    S_STEM_WRITE:if(LEGACY_STEM_ENABLED!=0)begin
     stem_write_tile<=stem_write_tile+1'b1;
     if(stem_emit_last)begin
      if(!output_c8_major&&stem_output_block+1<output_blocks)begin
       stem_output_block<=stem_output_block+1'b1;stem_x<=0;stem_y<=0;state<=S_STEM_READ;
      end else if(has_bias)begin bias_beat<=0;state<=S_BIAS_CMD;end
      else state<=S_LAYER_INIT;
     end else state<=S_STEM_READ;
    end else begin operation_error<=8'h44;state<=S_FAIL;end
    S_BIAS_CMD:if(cmd_ready)begin bias_beat<=0;state<=S_BIAS_READ;end
    S_BIAS_READ:begin
     if(read_valid)begin
      bias_beat<=bias_beat+1'b1;
     end
     if(dma_done)begin
      if(dma_error!=0||(native_bias_bad))begin operation_error<=8'h46;state<=S_FAIL;end
      else if(pointwise_rows&&pointwise_started)begin
       issue_x<=0;issue_block<=slice_block;row_all_issued<=0;row_output_count<=0;state<=S_RUN;
      end else state<=S_LAYER_INIT;
     end
    end
    S_LAYER_INIT:begin
     pointwise_started<=1;
     output_y<=0;issue_x<=0;issue_block<=output_c8_major?slice_block:0;next_load_row<=0;row_all_issued<=0;
     row_output_count<=0;fifo_read_pointer<=0;fifo_write_pointer<=0;fifo_count<=0;
     pack_half<=0;rgbx_count<=0;writer_state<=W_IDLE;state<=S_ROW_GEOMETRY;
    end
    S_ROW_GEOMETRY:state<=S_ROW_CHECK;
    S_ROW_CHECK:begin
     if(next_load_row<=physical_max_row)begin row_load_block<=0;if(!depthwise_plane)row_plane_offset<=0;state<=S_ROW_START;end
     else begin issue_x<=0;issue_block<=output_c8_major?slice_block:0;row_all_issued<=0;row_output_count<=0;state<=pointwise_rows&&!ink_reuse_rows?S_BIAS_CMD:S_RUN;end
    end
    S_ROW_START:state<=S_ROW_CMD;
    S_ROW_CMD:if(cmd_ready)begin if(gather_pw)add_read_index<=0;state<=S_ROW_READ;end
    // Gather reads two C8 planes from input0, then the remaining planes
    // from input1. Reuse the owned cursor and restart it at the base switch.
    // Offsets stay [0,P,0,P,2P,...], exactly (block<2?block:block-2)*P.
    S_ROW_READ:if(dma_done)begin
     if(dma_error!=0)begin operation_error<=8'h49;state<=S_FAIL;end
     else if(input_c8_major&&!depthwise_plane&&row_load_block+1<input0_blocks)begin row_load_block<=row_load_block+1'b1;row_plane_offset<=gather_pw&&row_load_block==1?32'd0:row_plane_offset+plane_bytes;state<=S_ROW_CMD;end
     else begin next_load_row<=next_load_row+1'b1;state<=S_ROW_GEOMETRY;end
    end
    S_RUN:begin
     if(cache_request_valid&&cache_request_ready)begin
      active_output_block<=issue_block;
      if(!output_c8_major&&issue_block+1<output_blocks)issue_block<=issue_block+1'b1;
      else begin
       issue_block<=output_c8_major?slice_block:0;
       if(issue_x+1<output_width)issue_x<=issue_x+1'b1;
       else row_all_issued<=1;
      end
     end
     if(row_outputs_complete)state<=S_ROW_DRAIN;
    end
    S_ROW_DRAIN:begin
     if(row_outputs_complete&&fifo_count==0&&writer_state==W_IDLE&&(!fused_head||!(arg_fetch_valid||a2_pending||arg_result_write)))begin
      if(fused_head&&slice_block+1==output_blocks)begin add_calc_beat<=0;pack_low<=0;add_chunk_beats<=8;state<=S_ARG_PACK;end
      else if(pointwise_rows)begin
       if(slice_block+1<output_blocks)begin
        slice_block<=slice_block+1'b1;
        // In this mode only, slice_weight_offset is an output plane cursor
        // in beats; all weights were loaded once with cursor0.
        slice_weight_offset<=slice_weight_offset+output_plane_beats;
        output_write_beat<=output_write_beat+output_plane_beats-output_row_beats;
        if(ink_reuse_rows)begin
         issue_x<=0;issue_block<=slice_block+1'b1;row_all_issued<=0;row_output_count<=0;state<=S_RUN;
        end else begin bias_beat<=0;state<=S_BIAS_CMD;end
       end else if(output_y+1<output_height)begin
        output_y<=output_y+1'b1;slice_block<=0;
        output_write_beat<=output_write_beat-slice_weight_offset[19:0];
        slice_weight_offset<=0;state<=S_ROW_GEOMETRY;
       end else if(output_write_beat!=output_ddr_beats)begin operation_error<=8'h4a;state<=S_FAIL;end
       else state<=S_FINISH;
      end else if(output_y+1>=output_height)begin
       if(output_c8_major&&slice_block+1<output_blocks)begin
        slice_block<=slice_block+1'b1;slice_weight_offset<=slice_weight_offset+slice_weight_bytes;if(depthwise_plane)row_plane_offset<=row_plane_offset+plane_bytes;weight_beat<=0;state<=S_WEIGHT_CMD;
       end else if(output_write_beat!=output_ddr_beats)begin operation_error<=8'h4a;state<=S_FAIL;end
       else state<=S_FINISH;
      end else begin output_y<=output_y+1'b1;state<=S_ROW_GEOMETRY;end
     end
    end
    S_BEGIN_START:state<=S_BEGIN_RUN;
    S_BEGIN_RUN:if(begin_done)begin
     if(begin_error!=0)begin operation_error<=begin_error;state<=S_FAIL;end
     else begin frame_begin_valid<=1;state<=S_FINISH;end
    end
    S_AREA_START:state<=S_AREA_RUN;
    S_AREA_RUN:if(area_done)begin
     frame_mean_valid<=area_error==0;
     if(area_error!=0)begin operation_error<=area_error;state<=S_FAIL;end
     else state<=S_FINISH;
    end
    S_MORPH_START:state<=S_MORPH_RUN;
    S_MORPH_RUN:if(morph_done)begin
     if(morph_error!=0)begin operation_error<=morph_error;state<=S_FAIL;end
     else state<=S_FINISH;
    end
    S_FUSE_START:state<=S_FUSE_RUN;
    S_FUSE_RUN:begin
     if(fuse_error!=0)begin operation_error<=fuse_error;state<=S_FAIL;end
     else if(fuse_row_done)state<=S_ADD_W_CMD;
    end
    S_SEM_START:state<=S_SEM_RUN;
    S_SEM_RUN:begin
     if(sem_error!=0)begin operation_error<=sem_error;state<=S_FAIL;end
     else if(sem_row_done)state<=S_ADD_W_CMD;
    end
    S_ADD_A_CMD:if(cmd_ready)begin add_read_index<=0;state<=S_ADD_A_READ;end
    S_ADD_A_READ:begin
     if(read_valid)add_read_index<=add_read_index+1'b1;
     if(dma_done)begin
      if(dma_error!=0)begin operation_error<=8'h4b;state<=S_FAIL;end
      else if(a2_argmax)begin add_calc_beat<=0;state<=S_ARG_RUN;end
      else if(resize_copy||(a2_concat&&!concat_needs_b))begin add_calc_beat<=0;add_calc_high<=0;state<=S_ADD_CALC;end
      else state<=S_ADD_B_CMD;
     end
    end
    S_ADD_B_CMD:if(cmd_ready)begin
     add_read_index<=0;add_calc_beat<=0;add_calc_high<=0;state<=S_ADD_B_READ;
    end
    S_ADD_B_READ:begin
     if(read_valid)add_read_index<=add_read_index+1'b1;
     if(dma_done)begin
      if(dma_error!=0)begin operation_error<=8'h4c;state<=S_FAIL;end
      else state<=S_ADD_CALC;
     end
    end
    S_ADD_CALC:if(add_calc_beat>=add_chunk_beats)state<=S_ADD_DRAIN;
    S_ARG_RUN:if(add_calc_beat>=output_width)state<=S_ARG_DRAIN;
    S_ARG_DRAIN:if(!(arg_fetch_valid||a2_pending||arg_result_write))begin
     if(slice_block!=7)begin slice_block<=slice_block+1'b1;row_plane_offset<=row_plane_offset+plane_bytes;state<=S_ADD_A_CMD;end
     else begin add_calc_beat<=0;pack_low<=0;state<=S_ARG_PACK;end
    end
    S_ARG_PACK:if(arg_pack_valid&&add_fetch_beat==127)state<=S_ADD_W_CMD;
     S_ADD_DRAIN:if(!(add_fetch_valid||a2_pending||a2_result_write||concat_result_write||add_pipe_valid1||add_pipe_valid2||add_pipe_valid3||add_pipe_valid4||add_pipe_valid5)&&ink_state==I_IDLE)state<=S_ADD_W_CMD;
    S_ADD_W_CMD:if(cmd_ready)begin add_write_index<=0;state<=S_ADD_WRITE;end
    S_ADD_WRITE:begin
     if(write_handshake)add_write_index<=add_write_index+1'b1;
     if(dma_done)begin
      if(dma_error!=0||add_finish_mismatch)begin operation_error<=8'h4d;state<=S_FAIL;end
      else if(fused_head)begin
       add_offset_beats<=add_offset_beats+8;
       if(output_y+1>=output_height)state<=S_FINISH;
       else begin output_y<=output_y+1'b1;slice_block<=0;slice_weight_offset<=0;row_plane_offset<=0;state<=S_ROW_GEOMETRY;end
      end
      else if(a2_argmax)begin
       add_offset_beats<=add_offset_beats+8;
       if(output_y+1>=output_height)state<=S_FINISH;
       else begin output_y<=output_y+1'b1;slice_block<=0;row_plane_offset<=0;state<=S_ADD_A_CMD;end
      end
      else if(a2_fusion)begin
       add_offset_beats<=add_offset_beats+8;
       if(output_y+1>=output_height)state<=S_FINISH;
       else begin output_y<=output_y+1'b1;state<=S_FUSE_RUN;end
      end
      else if(a2_semantic)begin
       add_offset_beats<=add_offset_beats+8;
       if(output_y+1>=output_height)state<=S_FINISH;
       else begin output_y<=output_y+1'b1;state<=S_SEM_RUN;end
      end
      else if(a2_concat)begin
       add_offset_beats<=add_offset_beats+add_chunk_beats;
       if(concat_remaining!=0)begin
        concat_position<=concat_position+add_chunk_beats;
        add_chunk_beats<=concat_remaining>=ADD_CHUNK_BEATS?ADD_CHUNK_BEATS:concat_remaining;state<=S_ADD_A_CMD;
       end else if(slice_block==4)state<=S_FINISH;
       else begin
        slice_block<=slice_block+1'b1;concat_position<=0;
        row_plane_offset<=slice_block==1?32'd0:row_plane_offset+concat_plane_bytes;
        if(slice_block!=0)slice_weight_offset<=slice_weight_offset+concat_plane_bytes;
        add_chunk_beats<=concat_plane_beats>=ADD_CHUNK_BEATS?ADD_CHUNK_BEATS:concat_plane_beats;state<=S_ADD_A_CMD;
       end
      end
      else if(resize_copy||input_convert)begin
       add_offset_beats<=add_offset_beats+add_chunk_beats;
       if(output_y+1<output_height)begin output_y<=output_y+1'b1;state<=parameter_kind==3&&resize_copy&&!native_a16&&!output_y[0]?S_ADD_W_CMD:S_ADD_A_CMD;end
       else if(slice_block+1<output_blocks)begin
        slice_block<=slice_block+1'b1;row_plane_offset<=row_plane_offset+plane_bytes;output_y<=0;state<=S_ADD_A_CMD;
       end else state<=S_FINISH;
      end
      else if(add_offset_beats+add_chunk_beats>=output_ddr_beats)state<=S_FINISH;
      else begin
       add_offset_beats<=add_offset_beats+add_chunk_beats;
       add_chunk_beats<=(output_ddr_beats-add_offset_beats-add_chunk_beats)>=ADD_CHUNK_BEATS?ADD_CHUNK_BEATS:
                        (output_ddr_beats-add_offset_beats-add_chunk_beats);
       state<=S_ADD_A_CMD;
      end
     end
    end
    S_FINISH:begin operation_done<=1;state<=S_IDLE;end
    S_FAIL:begin writer_state<=W_IDLE;operation_done<=1;state<=S_IDLE;end
    default:begin operation_error<=8'h4f;state<=S_FAIL;end
   endcase
  end
 end
endmodule

// Exact coefficient permutation: no rounding, clipping or learned weight change.
module ink_polyphase_head_coeff(input wire clk,enable,input wire [4:0] address,output reg [639:0] data);
 (* syn_romstyle="logic" *) reg [639:0] coefficients[0:15];
 initial begin
  coefficients[0]=640'h000000000000000000000206c05470f4813d5fc8f2c11f507c0344be8fdcfffdffa07e00c52f23e400000000000000000000e0402f601fffc0301c0cf1430fabc8f87ddfb811e0432f53f2fafbdf940e;
  coefficients[1]=640'h00000000000000000000000000000001c4ef57cf00000000001102817fef000000000000c2e04fbb000000000000000000000000000000f8fe100c180000000000f43e4f27ee0000000000067cf0c80a;
  coefficients[2]=640'h00000000000000000000e67c045c32ff010ebc08fb00b29018f7fd4e0feddf41c1e835fbfeadfbe500000000000000000000f7c7915867f8ffff73b1e94240fc8fff43902bc3f8c250705f0404e02bbe;
  coefficients[3]=640'h000000000000000000000000000000f540df77a40000000000f1409f13ae0000000000037ec167d30000000000000000000000000000000b02df37b2000000000012c1a10baa000000000000c23f73ae;
  coefficients[4]=640'h00000000000000000000f646823c84007f1c43a5ed053108c30583cd0fa4f38222049cfdc59d4ba700000000000000000000ce82af5c79f5c39ffbe8ec824f8c09effd6feff8d7c54e581e00bdeffbef;
  coefficients[5]=640'h00000000000000000000000000000000c7cef36d0000000000014120d3a00000000000054520fbb9000000000000000000000000000000093d508beb000000000004825fbfe2000000000000fcbfefce;
  coefficients[6]=640'h00000000000000000000f23c42741ef3432fd82b00fc90dbd1f5be3f8c25ebbd9f8417fefe3fd022000000000000000000000985115c0d02fc9f97d5ee0301184e07c40ff7dc0140316833fe42dfc7dd;
  coefficients[7]=640'h000000000000000000000000000000f67dffd80600000000000101ffbffd0000000000fefc80bbd5000000000000000000000000000000fac39ebbdf0000000000027d9073b600000000000642704fea;
  coefficients[8]=640'h0000000000000000000014c210784606be5ee7fb0b7cafbc0e06415f7bdb063fef184aff014f97f700000000000000000000cd84df3c49edc31e97d9d8c77f3c36f5413ecc12da013fd826fcbfbf23fb;
  coefficients[9]=640'h000000000000000000000000000000ff7d1f7c3400000000000341008be50000000000ffc35fdc0e000000000000000000000000000000fb45efe7b3000000000001ffc01bf80000000000077c813bb7;
  coefficients[10]=640'h00000000000000000000ea8240f7b9f4c26e9806f0c581f7f5f100ce3c2bf1bfd0bfd500c0ee540c00000000000000000000f38154c0e0033e9f97b3f3bd7198b206001ffb85e684419cbfff02afcf97;
  coefficients[11]=640'h000000000000000000000000000000fe055fabfb0000000000013faf5bf30000000000057cb0d7d4000000000000000000000000000000027e5f035b0000000000030290c3650000000000fec44003ad;
  coefficients[12]=640'h00000000000000000000064370b00500416e03f9093f214c3101804e77f501821070200082eeebdd00000000000000000000be85b0e8f8f5c14e3b94d0885f489bf3c0ee87a7c9c55fec9afdc09e5bb9;
  coefficients[13]=640'h00000000000000000000000000000006ffef87f30000000000f942a0b41500000000000641efb3f500000000000000000000000000000003053ff76500000000000c80dfdb6d0000000000fffff13792;
  coefficients[14]=640'h00000000000000000000f900e0bffafb3f5f7c08f3030067d2f5c1df4011f63daf67ffff7f4f0026000000000000000000000280731431fb006ff3f8fbfc918c4d07806043f0f6c021884bfdc1c097d9;
  coefficients[15]=640'h000000000000000000000000000000f6828fa03c00000000000b3e0f2fc30000000000fefe2103ed000000000000000000000000000000fabf0ef3a90000000000f8418103f000000000000640d007d2;
 end
 always @(posedge clk)if(enable)data<=coefficients[{address[4:3],address[1:0]}];
endmodule
