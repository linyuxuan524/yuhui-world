// Four physical lanes, scheduled twice per old eight-lane half-word.
// Layer coefficients remain stable through the final result RAM commit.
// Both raw products are added before the original signed RNE boundary.
module tri_grid_add4(
 input wire clk,reset,input_valid,input wire [31:0] input_a,input_b,
 input wire signed [7:0] zero_a,zero_b,zero_out,clip_min,clip_max,
 input wire [30:0] multiplier_a,multiplier_b,input wire shift31,fused_clip,
 output reg [4:0] valid,output wire [31:0] output_data
);
 reg signed [40:0] pa[0:3],pb[0:3],weighted[0:3];
 reg signed [10:0] floor_q[0:3],quotient_q[0:3];
 reg increment_q[0:3],increment2_q[0:3];reg signed [12:0] rounded[0:3];
 genvar c;
 generate for(c=0;c<4;c=c+1)begin: lane
  wire signed [8:0] a=$signed(input_a[c*8+:8])-$signed(zero_a);
  wire signed [8:0] b=$signed(input_b[c*8+:8])-$signed(zero_b);
  wire signed [10:0] f;wire inc;
  tri_grid_add_floor_round rounder(.weighted(weighted[c]),.shift31(shift31),.floor_value(f),.increment(inc));
  wire signed [13:0] with_zero=$signed(rounded[c])+$signed(zero_out);
  wire signed [7:0] saturated=with_zero>127?8'sd127:with_zero< -128?-8'sd128:with_zero[7:0];
  assign output_data[c*8+:8]=fused_clip&&saturated<clip_min?clip_min:fused_clip&&saturated>clip_max?clip_max:saturated;
  // Only valid flags need reset. Invalid arithmetic is never consumed;
  // every valid beat traverses these same five stages, without backpressure.
  always @(posedge clk)begin
   pa[c]<=a*$signed({1'b0,multiplier_a});pb[c]<=b*$signed({1'b0,multiplier_b});
   weighted[c]<=pa[c]+pb[c];
   floor_q[c]<=f;increment_q[c]<=inc;
   quotient_q[c]<=floor_q[c];increment2_q[c]<=increment_q[c];
   rounded[c]<=$signed({{2{quotient_q[c][10]}},quotient_q[c]})+$signed({12'd0,increment2_q[c]});
  end
 end endgenerate
 always @(posedge clk)if(reset)valid<=0;else valid<={valid[3:0],input_valid};
endmodule
