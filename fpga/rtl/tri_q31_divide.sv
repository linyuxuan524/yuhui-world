// Exact gemmlowp RoundingDivideByPOT for signed32 and shift0..31.
// One arithmetic barrel carries its guard bit; five sticky bits replace a
// second variable mask/threshold barrel. Negative half ties stay negative.
module tri_q31_divide(
 input wire signed [31:0] value,input wire [4:0] shift,
 output wire signed [31:0] result
);
 wire signed [32:0] t0={value,1'b0};
 wire signed [32:0] t1=shift[0]?(t0>>>1):t0;
 wire s1=shift[0]&&(|t0[0:0]);
 wire signed [32:0] t2=shift[1]?(t1>>>2):t1;
 wire s2=s1||(shift[1]&&(|t1[1:0]));
 wire signed [32:0] t3=shift[2]?(t2>>>4):t2;
 wire s3=s2||(shift[2]&&(|t2[3:0]));
 wire signed [32:0] t4=shift[3]?(t3>>>8):t3;
 wire s4=s3||(shift[3]&&(|t3[7:0]));
 wire signed [32:0] t5=shift[4]?(t4>>>16):t4;
 wire s5=s4||(shift[4]&&(|t4[15:0]));
 wire increment=t5[0]&&(!value[31]||s5);
 assign result=$signed(t5[32:1])+$signed({31'd0,increment});
endmodule
