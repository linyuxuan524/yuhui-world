// Four fixed 512x20 RAM10s. BEGIN and AREA are exclusive graph operations.
// BEGIN: banks0..2 pack two gray bytes/word; bank3 holds exact histogram.
// AREA: banks0/1 hold 512x40 low columns, banks2/3 remaining128x40.
// No RAM reset or implicit data retention across owners is required.
module a2_shared_scratch(
 input wire clk,reset,begin_owner,area_owner,
 input wire render_owner,render_read,input wire [8:0] render_ra0,render_ra1,render_wa,input wire [3:0] render_we,input wire [79:0] render_wd,output wire [79:0] render_q,
 input wire row_read,input wire [9:0] row_raddr,
 input wire row_write,input wire [1:0] row_bank,input wire [8:0] row_waddr,
 input wire [15:0] row_wdata,output wire [23:0] row_q,
 input wire hist_parallel,input wire [35:0] hist_raddr,input wire [3:0] hist_write,input wire [35:0] hist_waddr,
 input wire [75:0] hist_wdata,output wire [75:0] hist_q,
 input wire area_read,input wire [9:0] area_raddr,
 input wire area_write,input wire [9:0] area_waddr,
 input wire [39:0] area_wdata,output wire [39:0] area_q
);
 wire [19:0] q[0:3];reg area_high,row_half;
 genvar b;
 generate for(b=0;b<4;b=b+1)begin: bank
  (* ram_style="block" *) reg [19:0] words[0:511];reg [19:0] data_q;
  wire [8:0] raddr=render_owner?(b<2?render_ra0:render_ra1):area_owner?area_raddr[8:0]:((hist_parallel||b==3)?hist_raddr[b*9+:9]:row_raddr[9:1]);
  wire read_enable=render_owner?render_read:area_owner?area_read:(begin_owner&&(hist_parallel||b==3||row_read));
  wire we=!reset&&(render_owner?render_we[b]:area_owner?(area_write&&area_waddr[9]==(b/2)):
                       begin_owner&&((hist_parallel||b==3)?hist_write[b]:(row_write&&row_bank==b)));
  wire [8:0] waddr=render_owner?render_wa:area_owner?area_waddr[8:0]:((hist_parallel||b==3)?hist_waddr[b*9+:9]:row_waddr);
  wire [19:0] wdata=render_owner?render_wd[b*20+:20]:area_owner?area_wdata[(b%2)*20+:20]:
                        ((hist_parallel||b==3)?{1'b0,hist_wdata[b*19+:19]}:{4'd0,row_wdata});
  always @(posedge clk)begin
   if(read_enable)data_q<=words[raddr];
   if(we)words[waddr]<=wdata;
  end
  assign render_q[b*20+:20]=data_q;assign q[b]=data_q;assign hist_q[b*19+:19]=data_q[18:0];
 end endgenerate
 assign area_q=area_high?{q[3],q[2]}:{q[1],q[0]};
 assign row_q=row_half?{q[2][15:8],q[1][15:8],q[0][15:8]}:{q[2][7:0],q[1][7:0],q[0][7:0]};
 always @(posedge clk)begin
  if(reset)begin area_high<=0;row_half<=0;end
  else begin
   if(area_owner&&area_read)area_high<=area_raddr[9];
   if(begin_owner&&row_read)row_half<=row_raddr[0];
  end
 end
endmodule
