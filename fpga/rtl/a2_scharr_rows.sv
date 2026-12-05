// Frozen 640x360 RGBX -> Q15 gray -> reflect101 Scharr squared magnitude.
// Three explicitly banked 1024x8 rows. Local addresses are 10 bits.
// The LOAD / COMPUTE row barrier deliberately exposes shared-DMA serialization.
module a2_scharr_rows #(parameter integer EXTERNAL_STORAGE=0)(
 input wire clk,reset,start,input wire [31:0] rgb,input wire rgb_valid,output wire rgb_ready,
 output wire [24:0] magnitude,output wire mag_valid,input wire mag_ready,
 output reg done,fault,output wire busy,
 output wire gray_valid,output wire [7:0] gray_data,
 output wire ram_read,output wire [9:0] ram_raddr,
 output wire ram_write,output wire [1:0] ram_bank,output wire [8:0] ram_waddr,
 output wire [15:0] ram_wdata,input wire [23:0] ram_q
);
 localparam IDLE=0,LOAD=1,LOAD_DRAIN=2,PRE0=3,PRE1=4,PRE2=5,RUN=6,ROW_DRAIN=7,FAILED=8;
 reg [3:0] state;
 wire [7:0] q0,q1,q2;reg [7:0] gray_q,gray_even;
 reg [1:0] load_bank,top_bank,mid_bank,bottom_bank;
 reg [8:0] load_y,compute_y;
 reg [9:0] load_x,gray_x,fetch_col,compute_x,emit_x;
 reg gray_pending,gray_pending0;reg [9:0] gray_x0;
 reg [11:0] prev_u,cur_u;
 reg signed [8:0] prev_v,cur_v;
 reg signed [12:0] gx,gy;
 reg [25:0] shared0,shared1;reg [19:0] blue_product;
 reg [24:0] mag_q;
 reg v0,v1,v2;
 wire advance=!v2||mag_ready;
 wire [9:0] read_addr=state==PRE0?10'd0:state==PRE1?10'd1:state==PRE2?10'd2:fetch_col;
 wire [7:0] a=top_bank==0?q0:top_bank==1?q1:q2;
 wire [7:0] b=mid_bank==0?q0:mid_bank==1?q1:q2;
 wire [7:0] c=bottom_bank==0?q0:bottom_bank==1?q1:q2;
 wire [11:0] ucol=12'(a)*12'd3+12'(b)*12'd10+12'(c)*12'd3;
 wire signed [8:0] vcol=$signed({1'b0,c})-$signed({1'b0,a});
 wire gray_fire=rgb_valid&&rgb_ready;
 wire signed [15:0] m0a=state==LOAD?$signed({8'd0,rgb[7:0]}):16'($signed(gx));
 wire signed [15:0] m1a=state==LOAD?$signed({8'd0,rgb[15:8]}):16'($signed(gy));
 wire signed [15:0] m0b=state==LOAD?16'sd9798:16'($signed(gx));
 wire signed [15:0] m1b=state==LOAD?16'sd19235:16'($signed(gy));
 wire [23:0] gray_sum=24'(shared0)+24'(shared1)+24'(blue_product)+24'd16384;
 assign rgb_ready=state==LOAD;
 assign magnitude=mag_q;assign mag_valid=v2&&!fault;
 assign busy=state!=IDLE&&state!=FAILED;
 assign gray_valid=gray_pending&&!fault;assign gray_data=gray_q;
 assign ram_read=advance&&!reset;
 assign ram_raddr=read_addr;
 assign ram_write=gray_pending&&gray_x[0]&&!reset;
 assign ram_bank=load_bank;assign ram_waddr=gray_x[9:1];
 assign ram_wdata={gray_q,gray_even};
 generate if(EXTERNAL_STORAGE)begin: external_rows
  assign {q2,q1,q0}=ram_q;
 end else begin: local_rows
  reg [7:0] row0[0:1023],row1[0:1023],row2[0:1023];
  reg [7:0] lq0,lq1,lq2;
  assign {q2,q1,q0}={lq2,lq1,lq0};
  always @(posedge clk)begin
   if(advance)begin lq0<=row0[read_addr];lq1<=row1[read_addr];lq2<=row2[read_addr];end
   if(gray_pending&&!reset)begin
    if(load_bank==0)row0[gray_x]<=gray_q;
    if(load_bank==1)row1[gray_x]<=gray_q;
    if(load_bank==2)row2[gray_x]<=gray_q;
   end
  end
 end endgenerate
 always @(posedge clk)begin
  if(gray_pending&&!gray_x[0])gray_even<=gray_q;
  if(reset)begin
   state<=IDLE;done<=0;fault<=0;gray_pending<=0;gray_pending0<=0;gray_x0<=0;v0<=0;v1<=0;v2<=0;
   load_x<=0;gray_x<=0;load_y<=0;compute_y<=0;compute_x<=0;emit_x<=0;
   load_bank<=0;top_bank<=1;mid_bank<=0;bottom_bank<=1;fetch_col<=0;
   gray_q<=0;gray_even<=0;prev_u<=0;cur_u<=0;prev_v<=0;cur_v<=0;gx<=0;gy<=0;shared0<=0;shared1<=0;blue_product<=0;mag_q<=0;
  end else begin
   done<=0;gray_pending0<=gray_fire;gray_pending<=gray_pending0;
   if(gray_fire)begin gray_x0<=load_x;blue_product<=rgb[23:16]*20'd3735;end
   if(gray_pending0)begin gray_q<=gray_sum[22:15];gray_x<=gray_x0;end
   if(gray_fire||(advance&&v0))begin shared0<=m0a*m0b;shared1<=m1a*m1b;end
   if(advance)begin
    v0<=0;v1<=v0;v2<=v1;
    if(v1)mag_q<=25'(shared0)+25'(shared1);
   end
   case(state)
    IDLE:if(start&&!fault)begin
     state<=LOAD;load_x<=0;load_y<=0;load_bank<=0;compute_y<=0;
     top_bank<=1;mid_bank<=0;bottom_bank<=1;emit_x<=0;
    end
    LOAD:if(rgb_valid&&rgb_ready)begin
     if(load_x==639)begin load_x<=0;state<=LOAD_DRAIN;end else load_x<=load_x+1'b1;
    end
    LOAD_DRAIN:if(!gray_pending0&&!gray_pending)begin if(load_y==0)begin load_y<=1;load_bank<=1;state<=LOAD;end
     else begin state<=PRE0;compute_x<=0;emit_x<=0;end end
    PRE0:if(advance)state<=PRE1;
    PRE1:if(advance)begin cur_u<=ucol;cur_v<=vcol;state<=PRE2;end
    PRE2:if(advance)begin
     gx<=0;gy<=13'($signed(vcol))*13'sd6+13'($signed(cur_v))*13'sd10;v0<=1;
     prev_u<=cur_u;prev_v<=cur_v;cur_u<=ucol;cur_v<=vcol;
     compute_x<=1;fetch_col<=3;state<=RUN;
    end
    RUN:if(advance)begin
     if(compute_x==639)begin gx<=0;gy<=13'($signed(prev_v))*13'sd6+13'($signed(cur_v))*13'sd10;state<=ROW_DRAIN;end
     else begin gx<=$signed({1'b0,ucol})-$signed({1'b0,prev_u});gy<=13'($signed(prev_v))*13'sd3+13'($signed(cur_v))*13'sd10+13'($signed(vcol))*13'sd3;end
     v0<=1;prev_u<=cur_u;prev_v<=cur_v;cur_u<=ucol;cur_v<=vcol;
     compute_x<=compute_x+1'b1;if(fetch_col<639)fetch_col<=fetch_col+1'b1;
    end
    default:begin end
   endcase
   if(mag_valid&&mag_ready)begin
    emit_x<=emit_x+1'b1;
    if(emit_x==639)begin
     if(compute_y==359)begin done<=1;state<=IDLE;end
     else if(compute_y==358)begin
      compute_y<=359;top_bank<=mid_bank;mid_bank<=bottom_bank;bottom_bank<=mid_bank;
      state<=PRE0;compute_x<=0;emit_x<=0;
     end else begin
      compute_y<=compute_y+1'b1;load_y<=compute_y+2;state<=LOAD;load_x<=0;
      if(compute_y==0)begin top_bank<=0;mid_bank<=1;bottom_bank<=2;load_bank<=2;end
      else begin top_bank<=mid_bank;mid_bank<=bottom_bank;bottom_bank<=top_bank;load_bank<=top_bank;end
     end
    end
   end
   if(start&&state!=IDLE)begin fault<=1;state<=FAILED;v0<=0;v1<=0;v2<=0;gray_pending<=0;gray_pending0<=0;done<=0;end
  end
 end
endmodule
