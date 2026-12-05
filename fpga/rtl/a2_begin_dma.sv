// Exact BEGIN service. Sole DMA owner; result RAM is borrowed from the idle Add
// engine. RGB rows, magnitude writes, and radix replay reads are serialized.
// Completion waits for final stats B response. Any failure requires joint reset.
module a2_begin_dma #(parameter integer EXTERNAL_STORAGE=1)(
 input wire clk,reset,start,input wire [31:0] source_base,arena_base,
 output reg done,output reg [7:0] error,output wire [24:0] threshold_out,
 output wire cmd_valid,input wire cmd_ready,output wire cmd_write,
 output wire [31:0] cmd_addr,output wire [19:0] cmd_beats,
 input wire dma_done,input wire [3:0] dma_error,
 input wire [127:0] read_data,input wire read_valid,output wire read_ready,
 output wire [127:0] write_data,output wire write_valid,input wire write_ready,
 output wire result_write,output wire [7:0] result_waddr,output wire [127:0] result_data,
 output wire [7:0] result_raddr,input wire [127:0] result_q,
 output wire row_read,output wire [9:0] row_raddr,
 output wire row_write,output wire [1:0] row_bank,output wire [8:0] row_waddr,
 output wire [15:0] row_wdata,input wire [23:0] row_q,
 output wire hist_parallel,output wire [35:0] hist_raddr,hist_waddr,output wire [3:0] hist_write,
 output wire [75:0] hist_wdata,input wire [75:0] hist_q
);
 localparam IDLE=0,RGB_CMD=1,RGB_DATA=2,MAG_COLLECT=3,MAG_CMD=4,MAG_WRITE=5,
  RANK_WAIT=6,REPLAY_CMD=7,REPLAY_DATA=8,STATS_CMD=9,STATS_WRITE=10,FAILED=11;
 reg [3:0] state;
 reg [31:0] rgb_address,mag_address;
 reg [8:0] rgb_rows,mag_rows;
 reg [9:0] pixels;
 reg [7:0] write_index;
 reg [1:0] lane,pack_lane;
 reg [127:0] input_packet;reg packet_valid,dma_seen,rank_seen;
 reg [95:0] pack_low;
 wire rgb_ready,mag_valid,mag_ready,scharr_done,scharr_fault;
 wire [24:0] mag;
 wire rank_ready,rank_done,rank_fault;
 wire [1:0] rank_pass;
 wire [24:0] threshold;wire [18:0] nonzero;
 wire input_take=packet_valid&&(state==RGB_DATA?rgb_ready:state==REPLAY_DATA?rank_ready:1'b0);
 wire [31:0] selected_word=32'(input_packet>>(lane*32));
 wire mag_take=mag_valid&&mag_ready;
 wire write_take=write_valid&&write_ready;
 wire read_take=read_valid&&read_ready;
 a2_scharr_rows #(.EXTERNAL_STORAGE(EXTERNAL_STORAGE)) scharr(.clk(clk),.reset(reset),.start(start&&state==IDLE),
  .rgb(selected_word),.rgb_valid(state==RGB_DATA&&packet_valid),.rgb_ready(rgb_ready),
  .magnitude(mag),.mag_valid(mag_valid),.mag_ready(mag_ready),.done(scharr_done),.fault(scharr_fault),.busy(),.gray_valid(),.gray_data(),
  .ram_read(row_read),.ram_raddr(row_raddr),.ram_write(row_write),.ram_bank(row_bank),.ram_waddr(row_waddr),.ram_wdata(row_wdata),.ram_q(row_q));
 a2_exact_rank4 #(.PIXELS(230400)) ranker(.clk(clk),.reset(reset),.start(start&&state==IDLE),
  .in_mags(state==REPLAY_DATA?input_packet:{96'd0,7'd0,mag}),
  .in_valid(state==REPLAY_DATA?packet_valid:state==MAG_COLLECT&&mag_valid),.in_ready(rank_ready),
  .pass(rank_pass),.busy(),.done(rank_done),.fault(rank_fault),.threshold(threshold),.nonzero(nonzero),
  .ram_raddr(hist_raddr),.ram_waddr(hist_waddr),.ram_write(hist_write),.ram_data(hist_wdata),.ram_q(hist_q));
 assign threshold_out=threshold;
 assign hist_parallel=rank_pass!=0;
 assign mag_ready=state==MAG_COLLECT&&rank_ready;
 assign read_ready=(state==RGB_DATA||state==REPLAY_DATA)&&(!packet_valid||(input_take&&(state==REPLAY_DATA||lane==3)));
 assign cmd_valid=state==RGB_CMD||state==MAG_CMD||state==REPLAY_CMD||state==STATS_CMD;
 assign cmd_write=state==MAG_CMD||state==STATS_CMD;
 assign cmd_addr=state==RGB_CMD?rgb_address:state==REPLAY_CMD?arena_base+32'd553216:state==MAG_CMD?mag_address:arena_base;
 assign cmd_beats=state==REPLAY_CMD?20'd57600:state==STATS_CMD?20'd1:20'd160;
 assign write_valid=state==MAG_WRITE||state==STATS_WRITE;
 assign write_data=state==STATS_WRITE?{32'd0,{13'd0,nonzero},{7'd0,threshold},32'h41324247}:result_q;
 assign result_write=mag_take&&pack_lane==3;
 assign result_waddr=pixels[9:2];
 assign result_data={{7'd0,mag},pack_low};
 assign result_raddr=state==MAG_WRITE?(write_index+8'(write_take)):8'd0;
 always @(posedge clk)begin
  if(reset)begin
   state<=IDLE;done<=0;error<=0;rgb_address<=0;mag_address<=0;rgb_rows<=0;mag_rows<=0;
   pixels<=0;write_index<=0;lane<=0;pack_lane<=0;input_packet<=0;packet_valid<=0;dma_seen<=0;rank_seen<=0;pack_low<=0;
  end else begin
   done<=0;
   if(rank_done)rank_seen<=1;
   if(dma_done)dma_seen<=1;
   if(input_take)begin
    lane<=lane+1'b1;if(state==REPLAY_DATA||lane==3)packet_valid<=0;
    if(state==RGB_DATA)pixels<=pixels+1'b1;
   end
   if(read_take)begin input_packet<=read_data;packet_valid<=1;lane<=0;end
   if(mag_take)begin
    pack_lane<=pack_lane+1'b1;pixels<=pixels+1'b1;
    case(pack_lane)
     0:pack_low[31:0]<={7'd0,mag};1:pack_low[63:32]<={7'd0,mag};2:pack_low[95:64]<={7'd0,mag};default:begin end
    endcase
   end
   case(state)
    IDLE:if(start)begin
     state<=RGB_CMD;rgb_address<=source_base;mag_address<=arena_base+32'd553216;
     rgb_rows<=0;mag_rows<=0;pixels<=0;pack_lane<=0;packet_valid<=0;dma_seen<=0;rank_seen<=0;error<=0;
    end
    RGB_CMD:if(cmd_ready)begin state<=RGB_DATA;dma_seen<=0;pixels<=0;end
    RGB_DATA:if(pixels==640&&!packet_valid&&(dma_seen||dma_done))begin
     rgb_rows<=rgb_rows+1'b1;rgb_address<=rgb_address+32'd2560;pixels<=0;
     if(rgb_rows==0)state<=RGB_CMD;else state<=MAG_COLLECT;
    end
    MAG_COLLECT:if(mag_take&&pixels==639)begin state<=MAG_CMD;write_index<=0;pixels<=0;end
    MAG_CMD:if(cmd_ready)begin state<=MAG_WRITE;dma_seen<=0;end
    MAG_WRITE:begin
     if(write_take)write_index<=write_index+1'b1;
     if(dma_done)begin
      mag_rows<=mag_rows+1'b1;mag_address<=mag_address+32'd2560;
      if(mag_rows==359)state<=RANK_WAIT;
      else if(mag_rows==358)state<=MAG_COLLECT;
      else state<=RGB_CMD;
     end
    end
    RANK_WAIT:if(rank_seen||rank_done)state<=STATS_CMD;
     else if(rank_pass!=0&&rank_ready)state<=REPLAY_CMD;
    REPLAY_CMD:if(cmd_ready)begin state<=REPLAY_DATA;dma_seen<=0;packet_valid<=0;end
    REPLAY_DATA:if((dma_seen||dma_done)&&!packet_valid)state<=RANK_WAIT;
    STATS_CMD:if(cmd_ready)begin state<=STATS_WRITE;write_index<=0;end
    STATS_WRITE:begin
     if(write_take)write_index<=1;
     if(dma_done)begin done<=1;state<=IDLE;end
    end
    default:begin end
   endcase
   if((dma_done&&dma_error!=0)||rank_fault||scharr_fault)begin
    state<=FAILED;error<=dma_error!=0?8'h82:8'h83;done<=1;packet_valid<=0;
   end
  end
 end
endmodule
