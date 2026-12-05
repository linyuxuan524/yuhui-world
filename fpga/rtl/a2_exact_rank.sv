// Exact frozen nonzero order statistic, one accepted magnitude per clock.
// One synchronous 512x19 RAM, reused for radix 8/8/9. No approximate bins.
// Caller replays the SAME immutable U32 frame on each pass. No DDR ownership here.
module a2_exact_rank #(parameter integer PIXELS=307200,parameter integer EXTERNAL_STORAGE=0)(
 input wire clk,reset,start,
 input wire [31:0] in_mag,input wire in_valid,output wire in_ready,
 output reg [1:0] pass,output wire busy,output reg done,fault,
 output reg [24:0] threshold,output reg [18:0] nonzero,
 output wire [8:0] ram_raddr,ram_write_addr,output wire ram_we,
 output wire [18:0] ram_data,input wire [18:0] ram_q
);
 localparam IDLE=0,CLEAR=1,COLLECT=2,DRAIN=3,SCAN_ADDR=4,SCAN_WAIT=5,SCAN_EVAL=6,FAILED=7;
 reg [2:0] state;
 wire [18:0] hist_q;
 reg [8:0] clear_addr,scan_addr,bin_d,last_addr;
 reg [18:0] received,rank_left,last_value;
 reg [7:0] high_bin,middle_bin;
 reg [3:0] decade;
 reg pending,have_write;
 wire match_prefix=pass==0||(in_mag[24:17]==high_bin&&(pass==1||in_mag[16:9]==middle_bin));
 wire [8:0] bucket=pass==0?{1'b0,in_mag[24:17]}:pass==1?{1'b0,in_mag[16:9]}:in_mag[8:0];
 wire [8:0] ram_addr=state==COLLECT?bucket:scan_addr;
 wire accept=in_valid&&in_ready;
 wire [18:0] incremented=(have_write&&last_addr==bin_d?last_value:hist_q)+19'd1;
 wire [24:0] chosen={high_bin,middle_bin,scan_addr};
 wire ram_write=state==CLEAR||pending;
 wire [8:0] ram_waddr=state==CLEAR?clear_addr:bin_d;
 wire [18:0] ram_wdata=state==CLEAR?19'd0:incremented;
 assign in_ready=state==COLLECT&&!fault;
 assign busy=state!=IDLE&&state!=FAILED;
 assign ram_raddr=ram_addr;assign ram_write_addr=ram_waddr;
 assign ram_we=ram_write&&!reset;assign ram_data=ram_wdata;
 generate if(EXTERNAL_STORAGE)begin: external_hist
  assign hist_q=ram_q;
 end else begin: local_hist
  (* ram_style="block" *) reg [18:0] hist[0:511];reg [18:0] local_q;
  assign hist_q=local_q;
  always @(posedge clk)begin
   local_q<=hist[ram_addr];
   if(ram_write&&!reset)hist[ram_waddr]<=ram_wdata;
  end
 end endgenerate
 always @(posedge clk)begin
  if(reset)begin
   state<=IDLE;pass<=0;done<=0;fault<=0;threshold<=0;nonzero<=0;
   clear_addr<=0;scan_addr<=0;received<=0;rank_left<=0;high_bin<=0;middle_bin<=0;
   decade<=0;pending<=0;have_write<=0;bin_d<=0;last_addr<=0;last_value<=0;
  end else begin
   done<=0;
   pending<=accept&&in_mag!=0&&match_prefix;
   if(accept)bin_d<=bucket;
   if(pending)begin last_addr<=bin_d;last_value<=incremented;have_write<=1;end
   if(state==CLEAR)have_write<=0;
   case(state)
    IDLE:if(start&&!fault)begin
     state<=CLEAR;clear_addr<=0;pass<=0;received<=0;nonzero<=0;rank_left<=0;
     decade<=0;high_bin<=0;middle_bin<=0;threshold<=0;
    end
    CLEAR:if(clear_addr==511)begin state<=COLLECT;received<=0;end else clear_addr<=clear_addr+1'b1;
    COLLECT:if(accept)begin
     received<=received+1'b1;
     if(pass==0&&in_mag!=0)begin
      nonzero<=nonzero+1'b1;
      // Exact floor(9*N/10), built incrementally without a divider or DSP.
      if(decade!=0)rank_left<=rank_left+1'b1;
      decade<=decade==9?4'd0:decade+1'b1;
     end
     if(received==PIXELS-1)state<=DRAIN;
    end
    DRAIN:if(pass==0&&nonzero==0)begin threshold<=48400;done<=1;state<=IDLE;end
     else begin scan_addr<=0;state<=SCAN_ADDR;end
    SCAN_ADDR:state<=SCAN_WAIT;
    SCAN_WAIT:state<=SCAN_EVAL;
    SCAN_EVAL:if(hist_q>rank_left)begin
     if(pass==2)begin threshold<=chosen<48400?25'd48400:chosen;done<=1;state<=IDLE;end
     else begin
      if(pass==0)high_bin<=scan_addr[7:0];else middle_bin<=scan_addr[7:0];
      pass<=pass+1'b1;state<=CLEAR;clear_addr<=0;
     end
    end else if(scan_addr==(pass==2?9'd511:9'd255))begin state<=FAILED;fault<=1;end
     else begin rank_left<=rank_left-hist_q;scan_addr<=scan_addr+1'b1;state<=SCAN_ADDR;end
    default:begin end
   endcase
   // Bad magnitude or overlapping launch invalidates the whole transaction.
   if((accept&&in_mag[31:25]!=0)||(start&&state!=IDLE))begin
    fault<=1;state<=FAILED;pending<=0;done<=0;
   end
  end
 end
endmodule
