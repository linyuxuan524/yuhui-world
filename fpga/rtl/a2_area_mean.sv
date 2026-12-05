`default_nettype none
// Exact linear Q20 luma applied to the *unrounded* AREA RGB weighted sums.
// No intermediate division: 360-row AREA uses exact RNE by48 (3 source rows *16 horizontal weight).
module a2_area_mean(
 input wire clk,reset,input_valid,
 input wire [13:0] weighted_r,weighted_g,weighted_b,
 output reg output_valid,output reg [27:0] mean_q20
);
 reg valid0,valid1,valid2,valid3;
 reg signed [34:0] total_pipe,total_delay;
 reg [28:0] quotient_pipe;
 reg signed [14:0] rg,bg;
 reg [13:0] green0,green1;
 reg signed [31:0] product0;
 reg signed [32:0] product1;
 wire signed [34:0] red_term=$signed({{20{rg[14]}},rg})<<<18;
 reg signed [34:0] red_term1;
 wire signed [34:0] total=$signed({1'b0,green1,20'd0})+red_term1-
   $signed({{3{product0[31]}},product0})+$signed({{2{product1[32]}},product1});
 wire [28:0] quotient=$unsigned(total_pipe)/35'd48;
 wire [5:0] remainder=6'($unsigned(total_delay)-quotient_pipe*35'd48);
 wire increment=remainder>24||(remainder==24&&quotient_pipe[0]);
 always @(posedge clk)begin
  if(reset)begin valid0<=0;valid1<=0;valid2<=0;valid3<=0;output_valid<=0;end
  else begin valid0<=input_valid;valid1<=valid0;valid2<=valid1;valid3<=valid2;output_valid<=valid3;end
  if(input_valid)begin
   rg<=$signed({1'b0,weighted_r})-$signed({1'b0,weighted_g});
   bg<=$signed({1'b0,weighted_b})-$signed({1'b0,weighted_g});green0<=weighted_g;
  end
  if(valid0)begin product0<=rg*17'sd39217;product1<=bg*18'sd75707;green1<=green0;red_term1<=red_term;end
  if(valid1)total_pipe<=total;
  if(valid2)begin quotient_pipe<=quotient;total_delay<=total_pipe;end
  if(valid3)mean_q20<=quotient_pipe[27:0]+{27'd0,increment};
 end
endmodule
