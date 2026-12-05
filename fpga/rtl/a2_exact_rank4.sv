// Exact radix8/8/9 order statistic. First pass shares a single histogram
// with live gray rows. Once Scharr ends, all four banks accept replay lanes.
// Fixed 512x20 physical geometry; each bank has independent same-bin bypass.
module a2_exact_rank4 #(parameter integer PIXELS=307200)(
 input wire clk,reset,start,input wire [127:0] in_mags,
 input wire in_valid,output wire in_ready,
 output reg [1:0] pass,output wire busy,output reg done,fault,
 output reg [24:0] threshold,output reg [18:0] nonzero,
 output wire [35:0] ram_raddr,ram_waddr,output wire [3:0] ram_write,
 output wire [75:0] ram_data,input wire [75:0] ram_q
);
 localparam IDLE=0,CLEAR=1,COLLECT=2,DRAIN=3,SCAN_ADDR=4,SCAN_WAIT=5,SCAN_EVAL=6,FAILED=7;
 reg [2:0] state;reg [8:0] clear_addr,scan_addr;
 reg [18:0] received,rank_left;reg [7:0] high_bin,middle_bin;reg [3:0] decade;
 reg [3:0] pending,have_write;
 reg [8:0] bin_d[0:3],last_addr[0:3];reg [18:0] last_value[0:3];
 wire accept=in_valid&&in_ready;
 reg [20:0] scanned;
 wire [20:0] scanned_next=pass==0?{2'd0,ram_q[57+:19]}:
  {2'd0,ram_q[0+:19]}+{2'd0,ram_q[19+:19]}+{2'd0,ram_q[38+:19]}+{2'd0,ram_q[57+:19]};
 always @(posedge clk)if(state==SCAN_WAIT)scanned<=scanned_next;
 wire [24:0] chosen={high_bin,middle_bin,scan_addr};
 wire [3:0] bad_magnitude;
 assign in_ready=state==COLLECT&&!fault;
 assign busy=state!=IDLE&&state!=FAILED;
 genvar b;
 generate for(b=0;b<4;b=b+1)begin: lane
  wire enabled=pass!=0||b==3;
  wire [31:0] mag=pass==0?in_mags[31:0]:in_mags[b*32+:32];
  wire match_prefix=pass==0||(mag[24:17]==high_bin&&(pass==1||mag[16:9]==middle_bin));
  wire [8:0] bucket=pass==0?{1'b0,mag[24:17]}:pass==1?{1'b0,mag[16:9]}:mag[8:0];
  wire [18:0] incremented=(have_write[b]&&last_addr[b]==bin_d[b]?last_value[b]:ram_q[b*19+:19])+19'd1;
  assign ram_raddr[b*9+:9]=state==COLLECT?bucket:scan_addr;
  assign ram_write[b]=!reset&&enabled&&(state==CLEAR||pending[b]);
  assign ram_waddr[b*9+:9]=state==CLEAR?clear_addr:bin_d[b];
  assign ram_data[b*19+:19]=state==CLEAR?19'd0:incremented;
  assign bad_magnitude[b]=enabled&&(|mag[31:25]);
  always @(posedge clk)begin
   if(reset)begin pending[b]<=0;have_write[b]<=0;bin_d[b]<=0;last_addr[b]<=0;last_value[b]<=0;end
   else begin
    pending[b]<=accept&&enabled&&mag!=0&&match_prefix;
    if(accept)bin_d[b]<=bucket;
    if(pending[b])begin last_addr[b]<=bin_d[b];last_value[b]<=incremented;have_write[b]<=1;end
    if(state==CLEAR)have_write[b]<=0;
    if((accept&&(|bad_magnitude))||(start&&state!=IDLE))pending[b]<=0;
   end
  end
 end endgenerate
 always @(posedge clk)begin
  if(reset)begin
   state<=IDLE;pass<=0;done<=0;fault<=0;threshold<=0;nonzero<=0;
   clear_addr<=0;scan_addr<=0;received<=0;rank_left<=0;high_bin<=0;middle_bin<=0;decade<=0;
  end else begin
   done<=0;
   case(state)
    IDLE:if(start&&!fault)begin
     state<=CLEAR;clear_addr<=0;pass<=0;received<=0;nonzero<=0;rank_left<=0;
     decade<=0;high_bin<=0;middle_bin<=0;threshold<=0;
    end
    CLEAR:if(clear_addr==511)begin state<=COLLECT;received<=0;end else clear_addr<=clear_addr+1'b1;
    COLLECT:if(accept)begin
     received<=received+(pass==0?19'd1:19'd4);
     if(pass==0&&in_mags[31:0]!=0)begin
      nonzero<=nonzero+1'b1;
      if(decade!=0)rank_left<=rank_left+1'b1;
      decade<=decade==9?4'd0:decade+1'b1;
     end
     if(received+(pass==0?19'd1:19'd4)==PIXELS)state<=DRAIN;
    end
    DRAIN:if(pass==0&&nonzero==0)begin threshold<=48400;done<=1;state<=IDLE;end
     else begin scan_addr<=0;state<=SCAN_ADDR;end
    SCAN_ADDR:state<=SCAN_WAIT;
    SCAN_WAIT:state<=SCAN_EVAL;
    SCAN_EVAL:if(scanned>{2'd0,rank_left})begin
     if(pass==2)begin threshold<=chosen<48400?25'd48400:chosen;done<=1;state<=IDLE;end
     else begin
      if(pass==0)high_bin<=scan_addr[7:0];else middle_bin<=scan_addr[7:0];
      pass<=pass+1'b1;state<=CLEAR;clear_addr<=0;
     end
    end else if(scan_addr==(pass==2?9'd511:9'd255))begin state<=FAILED;fault<=1;end
     else begin rank_left<=rank_left-scanned[18:0];scan_addr<=scan_addr+1'b1;state<=SCAN_ADDR;end
    default:begin end
   endcase
   if((accept&&(|bad_magnitude))||(start&&state!=IDLE))begin fault<=1;state<=FAILED;done<=0;end
  end
 end
endmodule
