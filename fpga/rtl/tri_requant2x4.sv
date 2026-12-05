// Two physical32x32 multipliers, vector II=4. All original Grid/Q31/Q34
// arithmetic and range errors retained. Per-group metadata permits overlap
// between the final rounding stages and the next vector's multiply stage.
module tri_requant4x2 #(parameter integer ENABLE_Q34=1,ENABLE_Q31_LEFT_SHIFT=1,
 parameter integer LAYER_CONSTANT_Q34_BIAS=0,STABLE_MULTIPLIERS_DURING_VECTOR=0,
 ZERO_OUTPUT_POINT=0,FAST_Q34_ROUND=0,STREAMED_COEFFICIENTS=0)(
 input wire clk,reset,input_valid,output wire input_ready,input wire [1:0] numeric_mode,
 input wire [255:0] accumulators,multipliers,input wire [63:0] shifts,input wire [511:0] biases,
 input wire [63:0] streamed_multipliers,input wire [15:0] streamed_shifts,input wire [95:0] streamed_biases,
 output wire [1:0] coefficient_read_group,coefficient_current_group,output wire coefficient_consume,multiplier_read_hold,
 input wire signed [8:0] output_zero,input wire unsigned_output,input wire [7:0] lane_mask,
 output reg output_valid,input wire output_ready,output reg [127:0] output_codes,
 output reg output_error,output reg [255:0] output_scaled
);
 wire advance=!output_valid||output_ready;
 assign coefficient_read_group=advance&&issue_valid?next_group+1'b1:next_group;
 assign coefficient_current_group=next_group;
 assign coefficient_consume=advance&&issue_valid&&!reset;
 assign multiplier_read_hold=STREAMED_COEFFICIENTS&&next_group!=0&&(next_group!=3||!advance);
 reg [1:0] next_group;
 assign input_ready=!reset&&advance&&next_group==0;
 wire accept=input_valid&&input_ready;
 wire issue_valid=next_group!=0||input_valid;
 reg [191:0] saved_acc,saved_mul;reg [47:0] saved_shifts;reg [383:0] saved_bias;
 reg [1:0] saved_mode;reg [5:0] saved_mask,saved_special;reg signed [8:0] saved_zero;
 reg saved_unsigned,saved_error;
 wire [255:0] prepared_acc;wire [7:0] special,bad;
 genvar k;
 generate for(k=0;k<8;k=k+1)begin:prepare
  wire signed [31:0] a=accumulators[k*32+:32],m=multipliers[k*32+:32];
  wire signed [7:0] s=shifts[k*8+:8];
  wire signed [63:0] ext=ENABLE_Q31_LEFT_SHIFT==0?$signed({{32{a[31]}},a}):$signed({{32{a[31]}},a})<<<(s>0?s:0);
  wire signed [31:0] shifted=numeric_mode==1?ext[31:0]:a;
  assign prepared_acc[k*32+:32]=shifted;
  assign special[k]=shifted==32'sh80000000&&m==32'sh80000000;
  assign bad[k]=lane_mask[k]&&((numeric_mode==0&&(s<38||s>41||m<0))||
   (numeric_mode==1&&(s< -31||s>30||(ENABLE_Q31_LEFT_SHIFT==0&&s>0)||ext!=$signed({{32{ext[31]}},ext[31:0]})))||
   (numeric_mode==2&&ENABLE_Q34==0)||numeric_mode==3);
 end endgenerate
 
 `ifdef VERILATOR
 reg[511:0] bias_contract;
 always @(posedge clk)begin
  if(accept)bias_contract<=biases;
  if(!reset&&advance&&v1&&mode1==2&&LAYER_CONSTANT_Q34_BIAS&&biases!==bias_contract)$fatal(1,"layer bias contract violated");
 end
`endif
 wire first_group=next_group==0;
 wire [63:0] selected_acc=first_group?prepared_acc[63:0]:saved_acc[63:0];
 wire [63:0] selected_mul=STREAMED_COEFFICIENTS?streamed_multipliers:first_group?multipliers[63:0]:saved_mul[63:0];
 wire [15:0] selected_shifts=STREAMED_COEFFICIENTS?streamed_shifts:first_group?shifts[15:0]:saved_shifts[15:0];
 wire [127:0] selected_bias=first_group?biases[127:0]:saved_bias[127:0];
 wire [1:0] selected_mask=first_group?lane_mask[1:0]:saved_mask[1:0],selected_special=STREAMED_COEFFICIENTS?streamed_special:(first_group?special[1:0]:saved_special[1:0]);
 wire [1:0] streamed_special,streamed_bad;
 wire [1:0] issue_mode=first_group?numeric_mode:saved_mode;
 reg v1,v2;reg [1:0] group1,group2,mode1,mode2,mask1,mask2,special1;
 reg [15:0] shifts1;reg [9:0] right_shifts2;reg signed [8:0] zero1,zero2;
 reg unsigned1,unsigned2,error1,error2,partial_error;
 // Assemble directly in the output slot while output_valid is low.
 // advance still freezes the whole slot under output backpressure.
 reg signed [63:0] product[0:1],bias1[0:1];reg signed [31:0] rounded[0:1];
 wire [1:0] round_bad;
 wire [31:0] pair_codes;wire [63:0] pair_scaled;
 genvar g;
 generate for(g=0;g<2;g=g+1)begin:lane
  wire signed [31:0] a=selected_acc[g*32+:32],m=selected_mul[g*32+:32];
  wire signed [7:0] issue_shift=selected_shifts[g*8+:8];
  assign streamed_special[g]=a==32'sh80000000&&m==32'sh80000000;
  assign streamed_bad[g]=selected_mask[g]&&((issue_mode==0&&(issue_shift<38||issue_shift>41||m<0))||
   (issue_mode==1&&(issue_shift< -31||issue_shift>30||(ENABLE_Q31_LEFT_SHIFT==0&&issue_shift>0)))||
   (issue_mode==2&&ENABLE_Q34==0)||issue_mode==3);
  // The active Q34 bias slice is layer-owned through final output drain.
  // Use the already delayed group tag; no new rounding or extra cycle.
  reg signed[63:0] layer_bias;
  always @*case(group1)
   0:layer_bias=biases[(0*2+g)*64+:64];1:layer_bias=biases[(1*2+g)*64+:64];2:layer_bias=biases[(2*2+g)*64+:64];3:layer_bias=biases[(3*2+g)*64+:64];endcase
  wire signed [63:0] round_bias=STREAMED_COEFFICIENTS?bias1[g]:LAYER_CONSTANT_Q34_BIAS!=0?layer_bias:bias1[g];
  wire signed [64:0] numerator=$signed({product[g][63],product[g]})+$signed({round_bias[63],round_bias});
  reg signed [31:0] base;reg increment;
  wire signed [7:0] shift1=shifts1[g*8+:8];
  assign round_bad[g]=ENABLE_Q34!=0&&mode1==2&&mask1[g]&&(numerator[64]!=numerator[63]);
  always @*begin
   base=0;increment=0;
   if(mode1==1)begin base=special1[g]?32'sh7fffffff:$signed(product[g][62:31]);increment=!special1[g]&&product[g][30];end
   else if(ENABLE_Q34!=0&&mode1==2)begin base=$signed({numerator[64],numerator[64:34]});increment=numerator[33]&&((|numerator[32:0])||numerator[34]);end
   else case(shift1)
    38:begin base=$signed({{6{product[g][63]}},product[g][63:38]});increment=product[g][37]&&((|product[g][36:0])||product[g][38]);end
    39:begin base=$signed({{7{product[g][63]}},product[g][63:39]});increment=product[g][38]&&((|product[g][37:0])||product[g][39]);end
    40:begin base=$signed({{8{product[g][63]}},product[g][63:40]});increment=product[g][39]&&((|product[g][38:0])||product[g][40]);end
    41:begin base=$signed({{9{product[g][63]}},product[g][63:41]});increment=product[g][40]&&((|product[g][39:0])||product[g][41]);end
   endcase
  end
  wire [4:0] right_shift=right_shifts2[g*5+:5];wire signed [31:0] divided;
  tri_q31_divide divide(.value(rounded[g]),.shift(right_shift),.result(divided));
  wire signed [31:0] scaled=mode2==1?divided:rounded[g];
  wire signed [34:0] extended={{3{scaled[31]}},scaled};
  wire signed [34:0] code=ZERO_OUTPUT_POINT?extended:extended+$signed({{26{zero2[8]}},zero2});
  reg [15:0] clipped;
  always @*begin
   if(!mask2[g])clipped=0;
   else if(mode2==2)begin
    if(unsigned2)clipped=code<0?16'd0:code>65535?16'hffff:code[15:0];
    else clipped=code< -32767?16'h8001:code>32767?16'h7fff:code[15:0];
   end else clipped=code< -128?16'hff80:code>127?16'h007f:{{8{code[7]}},code[7:0]};
  end
  assign pair_codes[g*16+:16]=clipped;assign pair_scaled[g*32+:32]=mask2[g]?scaled:32'd0;
  always @(posedge clk)if(advance)begin
   if(issue_valid)begin product[g]<=a*m;
    if(STREAMED_COEFFICIENTS)bias1[g]<={{16{streamed_biases[g*48+47]}},streamed_biases[g*48+:48]};
    else if(LAYER_CONSTANT_Q34_BIAS==0)bias1[g]<=selected_bias[g*64+:64];end
   if(v1)begin
    rounded[g]<=base+$signed({31'd0,increment});
    right_shifts2[g*5+:5]<=shift1<0?5'(-shift1):5'd0;
   end
  end
 end endgenerate
 always @(posedge clk)begin
  if(reset)begin next_group<=0;v1<=0;v2<=0;output_valid<=0;output_error<=0;partial_error<=0;end
  else if(advance)begin
   if(issue_valid)next_group<=next_group+1'b1;
   if(accept)begin
    saved_acc<=prepared_acc[255:64];if(!STREAMED_COEFFICIENTS)begin saved_mul<=multipliers[255:64];saved_shifts<=shifts[63:16];end if(LAYER_CONSTANT_Q34_BIAS==0)saved_bias<=biases[511:128];
    saved_mode<=numeric_mode;saved_mask<=lane_mask[7:2];saved_special<=special[7:2];saved_zero<=output_zero;saved_unsigned<=unsigned_output;saved_error<=|bad;
   end else if(issue_valid)begin
    saved_acc<=saved_acc>>64;if(!STREAMED_COEFFICIENTS)begin saved_mul<=saved_mul>>64;saved_shifts<=saved_shifts>>16;end if(LAYER_CONSTANT_Q34_BIAS==0)saved_bias<=saved_bias>>128;
    saved_mask<=saved_mask>>2;saved_special<=saved_special>>2;
   end
   v1<=issue_valid;v2<=v1;output_valid<=v2&&group2==3;
   if(issue_valid)begin
    group1<=next_group;mode1<=first_group?numeric_mode:saved_mode;mask1<=selected_mask;
    special1<=selected_special;shifts1<=selected_shifts;
    zero1<=first_group?output_zero:saved_zero;unsigned1<=first_group?unsigned_output:saved_unsigned;error1<=STREAMED_COEFFICIENTS?(|streamed_bad):(first_group?(|bad):saved_error);
   end
   if(v1)begin group2<=group1;mode2<=mode1;mask2<=mask1;zero2<=zero1;unsigned2<=unsigned1;error2<=error1||(|round_bad);end
   if(v2)begin
    case(group2)
     0:begin output_codes[31:0]<=pair_codes;output_scaled[63:0]<=pair_scaled;end
     1:begin output_codes[63:32]<=pair_codes;output_scaled[127:64]<=pair_scaled;end
     2:begin output_codes[95:64]<=pair_codes;output_scaled[191:128]<=pair_scaled;end
     3:begin output_codes[127:96]<=pair_codes;output_scaled[255:192]<=pair_scaled;end
    endcase
    if(group2==3)output_error<=partial_error||error2;
    partial_error<=group2==0?error2:partial_error||error2;
   end
  end
 end
endmodule
