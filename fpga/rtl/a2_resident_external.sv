// Frozen A16 DW3x3 -> PW1x1 -> residual Add. Each quantization is retained.
// Three rolling input rows retain the skip operand. One DW row spans all C8
// blocks. The PW result is quantized before the original residual equation.
// No DW/PW feature is written to DDR. Profiles/weights are loaded once into
// the existing standard weight RAM and replayed through original quantizers.
module a2_resident_external(
 input wire clk,reset,start,input wire [7:0] width,height,
 input wire [2:0] blocks,input wire [5:0] channels,
 input wire [31:0] input_base,output_base,profiles_base,weights_base,
 input wire profile_bias_bad,profile_coeff_busy,
 input wire [511:0] profile_bias_data,input wire [255:0] profile_multiplier_data,input wire [63:0] profile_shift_data,
 output wire profile_load,output wire [2:0] profile_load_beat,output wire [127:0] profile_load_data,
 input wire [127:0] rowq0,rowq1,rowq2,dwq,outq,input wire [511:0] weightq,
 output wire row_re,row_we,output wire [1:0] row_slot,output wire [8:0] row_ra,row_wa,output wire [127:0] row_wd,
 output wire dw_re,dw_we,output wire [8:0] dw_ra,dw_wa,output wire [127:0] dw_wd,
 output wire weight_re,weight_we,output wire [5:0] weight_ra,output wire [7:0] weight_wa,output wire [127:0] weight_wd,
 output wire [127:0] add_skip,
 output wire out_we,output wire [7:0] out_ra,output wire [7:0] out_wa,output wire [127:0] out_wd,
 output wire mac_valid,mac_first,mac_last,mac_pw,input wire mac_ready,mac_result_valid,mac_error,mac_overflow,input wire [127:0] mac_result,
 output wire [127:0] mac_a,mac_a1,mac_a2,output wire [511:0] mac_weight,mac_bias,output wire [255:0] mac_multiplier,output wire [63:0] mac_shift,output wire [7:0] mac_mask,
 output reg done,output reg [7:0] error,output wire [5:0] debug_state,
 output wire cmd_valid,input wire cmd_ready,output wire cmd_write,
 output wire [31:0] cmd_addr,output wire [19:0] cmd_beats,
 input wire dma_done,input wire [3:0] dma_error,
 input wire [127:0] read_data,input wire read_valid,output wire read_ready,
 output wire [127:0] write_data,output wire write_valid,input wire write_ready,
 // Observable *post-quantization* layer boundaries for an independent oracle.
 output wire dw_valid,pw_valid,output wire [127:0] dw_codes,pw_codes,
 output wire [7:0] result_y,result_x,output wire [2:0] result_block
);
 localparam IDLE=0,ROW_CHECK=1,ROW_CMD=2,ROW_READ=3,PROFILE_CMD=4,PROFILE_READ=5,
  WEIGHT_CMD=6,WEIGHT_READ=7,RUN=8,DRAIN=9,WRITE_CMD=10,WRITE_DATA=11,FINISH=12,FAIL=13,PROFILE_FETCH=14,PROFILE_REPLAY=15,PROFILE_SETTLE=16,WAIT_FINAL=17;
 localparam P_IDLE=0,P_CMD=1,P_DATA=2;reg [1:0] prefetch_state;reg prefetch_once;
 wire prefetch_active=prefetch_state!=P_IDLE;
 localparam W_IDLE=0,W_CMD=1,W_DATA=2;
 reg [1:0] writer_state;reg fill_bank,writer_bank;reg [19:0] writer_offset;
 reg [4:0] state;
 wire bus_busy=prefetch_state==P_DATA||writer_state==W_DATA||state==ROW_READ||state==PROFILE_READ||state==WEIGHT_READ;
 wire prefetch_request=prefetch_state==P_CMD,writer_request=writer_state==W_CMD;
 wire main_ready=cmd_ready&&!bus_busy&&!prefetch_request&&!writer_request;
 wire prefetch_accept=cmd_ready&&!bus_busy&&prefetch_request;
 wire writer_accept=cmd_ready&&!bus_busy&&!prefetch_request&&writer_request;
 wire main_done=dma_done&&prefetch_state!=P_DATA&&writer_state!=W_DATA;
 assign debug_state={1'b0,state};
 reg [1:0] y_slot,next_slot;
 wire [1:0] previous_slot=y_slot==0?2'd2:y_slot-2'd1,next_y_slot=y_slot==2?2'd0:y_slot+2'd1;
 reg [7:0] y,next_row;reg [2:0] load_block,oblock;reg pw_phase;
 reg [8:0] load_index;reg [2:0] profile_beat;reg [7:0] weight_beat;reg [2:0] cache_profile;
 reg [7:0] issue_x,out_x,write_index;reg [2:0] issue_k;reg issued_all;
 wire [7:0] pitch=width==60?8'd60:8'd120;
 wire [19:0] plane_bytes=pitch==60?20'd57600:20'd230400;
 wire [8:0] row_vectors=pitch*blocks;
 wire [7:0] last_needed=y+1<height?y+1:height-1;
 wire [3:0] profile_index=(pw_phase?{1'b0,blocks}:4'd0)+{1'b0,oblock};
 wire [31:0] ob={29'd0,oblock},lb={29'd0,load_block},nr={24'd0,next_row},yr={24'd0,y},bl={29'd0,blocks},pi={28'd0,profile_index};
 wire [31:0] output_plane_offset=pitch==60?(ob<<16)-(ob<<13)+(ob<<8):(ob<<18)-(ob<<15)+(ob<<10);
 wire [31:0] input_plane_offset=pitch==60?(lb<<16)-(lb<<13)+(lb<<8):(lb<<18)-(lb<<15)+(lb<<10);
 wire [31:0] input_row_offset=pitch==60?(nr<<10)-(nr<<6):(nr<<11)-(nr<<7);
 wire [31:0] output_row_offset=pitch==60?(yr<<10)-(yr<<6):(yr<<11)-(yr<<7);
 // RAM tile32..47 is exclusively leased to profiles for this resident op.
 wire [5:0] profile_tile=6'd32+{1'b0,profile_index,1'b0}+{5'd0,profile_beat[2]};
 wire [5:0] dw_tiles={3'd0,blocks}+{2'd0,blocks,1'b0};
 wire [5:0] pw_output_offset=blocks==2?{2'd0,oblock,1'b0}:blocks==3?({2'd0,oblock,1'b0}+{3'd0,oblock}):{1'd0,oblock,2'b0};
 wire [5:0] pw_tile=dw_tiles+pw_output_offset+{3'd0,issue_k};
 wire [5:0] dw_tile={2'd0,oblock,1'b0}+{3'd0,oblock}+{3'd0,issue_k};
 wire [7:0] dw_beats={3'd0,blocks,2'b0}+{2'd0,blocks,3'b0};
 wire [7:0] all_weight_beats=blocks==2?8'd40:blocks==3?8'd72:8'd112;
 assign cmd_valid=!bus_busy&&(prefetch_request||writer_request||state==ROW_CMD||state==PROFILE_CMD||state==WEIGHT_CMD);
 assign cmd_write=!prefetch_request&&writer_request;
 assign cmd_addr=prefetch_request||(!writer_request&&state==ROW_CMD)?input_base+input_plane_offset+input_row_offset:
  writer_request?output_base+{12'd0,writer_offset}:
  state==PROFILE_CMD?profiles_base+({29'd0,cache_profile}<<7)-({29'd0,cache_profile}<<4):weights_base;
 assign cmd_beats=prefetch_request||writer_request||state==ROW_CMD?{12'd0,pitch}:state==PROFILE_CMD?20'd7:{12'd0,all_weight_beats};
 assign read_ready=prefetch_state==P_DATA||state==ROW_READ||state==PROFILE_READ||state==WEIGHT_READ;
 assign write_valid=writer_state==W_DATA;
 wire write_accept=write_valid&&write_ready;
 // Each bank has one synchronous read and one mutually exclusive write.
 // These dimensions fit the existing common engine's row and Add memories.
 wire [127:0] out_q=outq;assign write_data=out_q;
 wire [511:0] biases=profile_bias_data;wire [255:0] multipliers=profile_multiplier_data;wire [63:0] shifts=profile_shift_data;
 assign profile_load=state==PROFILE_REPLAY;assign profile_load_beat=profile_beat;
 assign profile_load_data=weightq[profile_beat[1:0]*128+:128];
 wire [7:0] mask=channels==12&&oblock==1?8'h0f:8'hff;
 wire [8:0] load_base=pitch==60?({load_block,6'b0}-{4'd0,load_block,2'b0}):({load_block,7'b0}-{3'd0,load_block,3'b0});
 wire [9:0] load_addr={1'b0,load_base}+{1'b0,load_index};
 wire [8:0] output_vector_base=pitch==60?({oblock,6'b0}-{4'd0,oblock,2'b0}):({oblock,7'b0}-{3'd0,oblock,3'b0});
 wire [8:0] dw_waddr=output_vector_base+{1'b0,out_x};
 wire [8:0] issue_vector_base=pitch==60?({issue_k,6'b0}-{4'd0,issue_k,2'b0}):({issue_k,7'b0}-{3'd0,issue_k,3'b0});
 wire [8:0] dw_raddr=issue_vector_base+{1'b0,issue_x};
 reg signed [9:0] rx;reg [8:0] read_addr;reg [1:0] sy0,sy1,sy2;
 always @* begin
  rx=$signed({2'b0,issue_x})+$signed({7'd0,issue_k})-10'sd1;
  if(rx<0)rx=-rx;else if(rx>=$signed({2'b0,pitch}))rx=$signed({1'b0,pitch,1'b0})-10'sd2-rx;
  read_addr=output_vector_base+(pw_phase?{1'b0,issue_x}:rx[8:0]);
  sy0=y==0?2'd1:previous_slot;sy1=y_slot;sy2=y+1==height?previous_slot:next_y_slot;
 end
 reg pipe_valid,pipe_first,pipe_last;wire [127:0] q0=rowq0,q1=rowq1,q2=rowq2,dw_q=dwq;wire [511:0] weight_q=weightq;
 wire core_ready=mac_ready,core_valid=mac_result_valid;wire [127:0] core_codes=mac_result;wire core_error=mac_error,overflow=mac_overflow;
 // The synchronous RAM read and the complete dot/accumulate must not share
 // one timing path. This elastic slot captures the original read response
 // and its first/last tags together; profile/phase remain owned until DRAIN.
 reg mac_pipe_valid,mac_pipe_first,mac_pipe_last;
 reg [127:0] mac_a_q,mac_a1_q,mac_a2_q;
 reg [5:0] pending_weight_tile;
 wire mac_slot_ready=!mac_pipe_valid||core_ready;
 wire advance=!pipe_valid||mac_slot_ready;
 wire issue=state==RUN&&!issued_all&&advance;
 wire [2:0] terms=pw_phase?blocks:3'd3;
 wire [127:0] top_codes=sy0==0?q0:sy0==1?q1:q2;
 wire [127:0] mid_codes=sy1==0?q0:sy1==1?q1:q2;
 wire [127:0] bot_codes=sy2==0?q0:sy2==1?q1:q2;
 assign mac_valid=mac_pipe_valid;assign mac_first=mac_pipe_first;assign mac_last=mac_pipe_last;assign mac_pw=pw_phase;
 assign mac_a=mac_a_q;assign mac_a1=mac_a1_q;assign mac_a2=mac_a2_q;
 assign mac_weight=weight_q;assign mac_bias=biases;assign mac_multiplier=multipliers;assign mac_shift=shifts;assign mac_mask=mask;
 // Reuse the existing synchronous weight RAM output register for alignment;
 // capture its address at issue, then read when the activation slot advances.
 // This avoids adding another 512-bit weight register and a bypass mux.
 always @(posedge clk)if(issue)pending_weight_tile<=pw_phase?pw_tile:dw_tile;
 always @(posedge clk)begin
  if(reset)begin mac_pipe_valid<=0;mac_pipe_first<=0;mac_pipe_last<=0;end
  else if(mac_slot_ready)begin
   mac_pipe_valid<=pipe_valid;
   if(pipe_valid)begin
    mac_pipe_first<=pipe_first;mac_pipe_last<=pipe_last;
    mac_a_q<=pw_phase?dw_q:top_codes;mac_a1_q<=mid_codes;mac_a2_q<=bot_codes;
   end
  end
 end
`ifdef VERILATOR
 // Exercise the public MAC handshake with the real quantizer's backpressure.
 reg mac_was_stalled;
 reg [1738:0] mac_stall_snapshot;
 reg [31:0] mac_stall_checks;
 wire [1738:0] mac_payload={mac_first,mac_last,mac_pw,mac_a,mac_a1,mac_a2,
                           mac_weight,mac_bias,mac_multiplier,mac_shift,mac_mask};
 always @(posedge clk)begin
  if(reset)begin mac_was_stalled<=0;mac_stall_checks<=0;end
  else begin
   if(mac_was_stalled)begin
    if(!mac_valid||mac_payload!==mac_stall_snapshot)$fatal(1,"A2 MAC payload changed under backpressure");
    mac_stall_checks<=mac_stall_checks+1'b1;
   end
   mac_was_stalled<=mac_valid&&!mac_ready;
   if(mac_valid&&!mac_ready)mac_stall_snapshot<=mac_payload;
  end
 end
`endif
 assign dw_valid=core_valid&&!pw_phase;assign pw_valid=core_valid&&pw_phase;
 assign dw_codes=core_codes;assign pw_codes=core_codes;assign result_y=y;assign result_x=out_x;assign result_block=oblock;
 reg add_pending;reg [127:0] branch;wire [127:0] skip=sy1==0?q0:sy1==1?q1:q2;
 reg [7:0] add_x;reg [127:0] residual;integer lane;reg signed [18:0] sum;reg signed [15:0] b;
 always @* begin
  residual=0;
  for(lane=0;lane<8;lane=lane+1)begin
   b=$signed(branch[lane*16+:16]);
   sum=$signed({3'b0,skip[lane*16+:16]})+$signed({{2{b[15]}},b,1'b0})+(b>=16384?19'sd1:b<=-16384?-19'sd1:19'sd0);
   residual[lane*16+:16]=!mask[lane]||sum<0?16'd0:sum>65535?16'hffff:sum[15:0];
  end
 end
 assign row_re=(issue&&!pw_phase)||pw_valid;assign row_ra=pw_valid?dw_waddr:read_addr;
 assign row_we=(prefetch_state==P_DATA||state==ROW_READ)&&read_valid;assign row_slot=next_slot;assign row_wa=load_addr[8:0];assign row_wd=read_data;
 assign dw_re=issue;assign dw_ra=dw_raddr;assign dw_we=dw_valid;assign dw_wa=dw_waddr;assign dw_wd=core_codes;
 assign weight_re=(pipe_valid&&mac_slot_ready)||state==PROFILE_FETCH;
 assign weight_ra=state==PROFILE_FETCH?profile_tile:pending_weight_tile;
 assign weight_we=(state==WEIGHT_READ||state==PROFILE_READ)&&read_valid;
 assign weight_wa=state==PROFILE_READ?(8'd128+{2'd0,cache_profile,3'b0}+{5'd0,profile_beat}):weight_beat;
 assign weight_wd=state==WEIGHT_READ&&weight_beat<dw_beats?read_data&128'h0000000000ffffff0000000000ffffff:read_data;
 assign out_we=add_pending;assign out_wa={fill_bank,add_x[6:0]};assign out_wd=branch;assign add_skip=skip;
 assign out_ra={writer_bank,7'd0}+{1'b0,write_index[6:0]}+{7'd0,write_accept};
 always @(posedge clk)begin
  if(reset)begin state<=IDLE;done<=0;error<=0;writer_state<=W_IDLE;fill_bank<=0;writer_bank<=0;writer_offset<=0;prefetch_state<=P_IDLE;prefetch_once<=0;y_slot<=0;next_slot<=0;y<=0;next_row<=0;load_block<=0;oblock<=0;pw_phase<=0;load_index<=0;profile_beat<=0;weight_beat<=0;cache_profile<=0;issue_x<=0;issue_k<=0;out_x<=0;write_index<=0;issued_all<=0;pipe_valid<=0;pipe_first<=0;pipe_last<=0;add_pending<=0;branch<=0;add_x<=0;end
  else begin
   done<=0;add_pending<=pw_valid;
   if(pw_valid)begin branch<=core_codes;add_x<=out_x;end
   if(advance)begin pipe_valid<=issue;if(issue)begin pipe_first<=issue_k==0;pipe_last<=issue_k+1==terms;end end
   if(issue)begin
    if(issue_k+1==terms)begin issue_k<=0;if(issue_x+1==width)issued_all<=1;else issue_x<=issue_x+1'b1;end
    else issue_k<=issue_k+1'b1;
   end
   if(core_valid)out_x<=out_x+1'b1;
   case(state)
    IDLE:if(start)begin
     error<=0;writer_state<=W_IDLE;fill_bank<=0;writer_bank<=0;writer_offset<=0;prefetch_state<=P_IDLE;prefetch_once<=0;y_slot<=0;next_slot<=0;y<=0;next_row<=0;load_block<=0;oblock<=0;pw_phase<=0;
     if(!((width==120&&height==120)||(width==60&&height==60))||blocks<2||blocks>4||channels<9||channels>32||blocks!=(channels+7)/8||(|{input_base[3:0],output_base[3:0],profiles_base[3:0],weights_base[3:0]}))begin error<=8'he1;state<=FAIL;end
     else begin cache_profile<=0;state<=PROFILE_CMD;end
    end
    ROW_CHECK:if(prefetch_active)begin end else if(next_row<=last_needed)begin load_block<=0;state<=ROW_CMD;end else begin prefetch_once<=0;pw_phase<=0;oblock<=0;profile_beat<=0;state<=PROFILE_FETCH;end
    ROW_CMD:if(main_ready)begin load_index<=0;state<=ROW_READ;end
    ROW_READ:begin
     if(read_valid)load_index<=load_index+1'b1;
     if(main_done)begin
      if(load_block+1<blocks)begin load_block<=load_block+1'b1;state<=ROW_CMD;end
      else begin next_row<=next_row+1'b1;next_slot<=next_slot==2?2'd0:next_slot+2'd1;state<=ROW_CHECK;end
     end
    end
    PROFILE_CMD:if(main_ready)begin profile_beat<=0;state<=PROFILE_READ;end
    PROFILE_READ:begin
     if(read_valid)profile_beat<=profile_beat+1'b1;
     if(main_done)begin
      if({1'b0,cache_profile}+4'd1<({1'b0,blocks}<<1))begin cache_profile<=cache_profile+1'b1;state<=PROFILE_CMD;end
      else state<=WEIGHT_CMD;
     end
    end
    WEIGHT_CMD:if(main_ready)begin weight_beat<=0;state<=WEIGHT_READ;end
    WEIGHT_READ:begin if(read_valid)weight_beat<=weight_beat+1'b1;if(main_done)state<=ROW_CHECK;end
    PROFILE_FETCH:state<=PROFILE_REPLAY;
    PROFILE_REPLAY:begin
     if(profile_beat==6)state<=PROFILE_SETTLE;
     else begin profile_beat<=profile_beat+1'b1;state<=PROFILE_FETCH;end
    end
    PROFILE_SETTLE:begin
     if(profile_coeff_busy)begin end
     else if(profile_bias_bad)begin error<=8'he3;state<=FAIL;end
     else begin issue_x<=0;issue_k<=0;out_x<=0;issued_all<=0;state<=RUN;end
    end
    RUN:if(issued_all)state<=DRAIN;
    DRAIN:if(out_x==width&&!add_pending&&!pipe_valid&&!mac_pipe_valid)begin
     if(pw_phase)begin
      if(writer_state==W_IDLE)begin
       writer_state<=W_CMD;writer_bank<=fill_bank;fill_bank<=~fill_bank;
       writer_offset<=20'(output_plane_offset+output_row_offset);
       if(oblock+1<blocks)begin oblock<=oblock+1'b1;profile_beat<=0;state<=PROFILE_FETCH;end
       else if(y+1<height)begin y<=y+1'b1;y_slot<=next_y_slot;state<=ROW_CHECK;end
       else state<=WAIT_FINAL;
      end
     end else if(oblock+1<blocks)begin oblock<=oblock+1'b1;profile_beat<=0;state<=PROFILE_FETCH;end
     else begin pw_phase<=1;oblock<=0;profile_beat<=0;state<=PROFILE_FETCH;end
    end
    WAIT_FINAL:if(writer_state==W_IDLE&&!prefetch_active)state<=FINISH;
    FINISH:begin done<=1;state<=IDLE;end
    FAIL:begin done<=1;state<=IDLE;end
    default:state<=IDLE;
   endcase
   // After DW, the previous-row bank is dead. PW reads only the
   // resident DW row plus the center skip row, so the next input row owns
   // that other bank's write port while compute continues unchanged.
   if(state==PROFILE_SETTLE&&pw_phase&&oblock==0&&!prefetch_once&&next_row<height)begin
    prefetch_once<=1;prefetch_state<=P_CMD;load_block<=0;load_index<=0;
   end
   case(prefetch_state)
    P_IDLE:begin end
    P_CMD:if(prefetch_accept)begin load_index<=0;prefetch_state<=P_DATA;end
    P_DATA:begin
     if(read_valid&&read_ready)load_index<=load_index+1'b1;
     if(dma_done&&prefetch_state==P_DATA)begin
      if(load_block+1<blocks)begin load_block<=load_block+1'b1;prefetch_state<=P_CMD;end
      else begin next_row<=next_row+1'b1;next_slot<=next_slot==2?2'd0:next_slot+2'd1;prefetch_state<=P_IDLE;end
     end
    end
   endcase
   case(writer_state)
    W_IDLE:begin end
    W_CMD:if(writer_accept)begin write_index<=0;writer_state<=W_DATA;end
    W_DATA:begin
     if(write_accept)write_index<=write_index+1'b1;
     if(dma_done)writer_state<=W_IDLE;
    end
    default:writer_state<=W_IDLE;
   endcase
   if(dma_done&&dma_error!=0)begin error<=8'he2;state<=FAIL;end
   if(core_valid&&(core_error||overflow))begin error<=8'he3;state<=FAIL;end
  end
 end
endmodule
