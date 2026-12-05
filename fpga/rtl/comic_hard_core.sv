// Scalar regression and discrete palette classification. No output colour blend.
module comic_hard_coeff(
 input wire clk,reset,start,sample_valid,output wire sample_ready,
 input wire[7:0]guide,target_luma,output reg valid,output reg[16:0]coefficient,
 input wire post_start,input wire[14:0]post_numerator,output wire post_valid,output wire[10:0]post_quotient
);
 localparam IDLE=0,LOAD=1,CALC=2,SETUP=3,GAIN=4,DIVIDE=5,ROUND=6,B_PRODUCT=7,B_START=8,B_WAIT=9,STORE=10;
 reg[3:0]state;reg[4:0]count,quotient;reg[12:0]sum_i,sum_l;reg[20:0]sum_ii,sum_il;
 reg[25:0]square_q,cross_q;reg[23:0]ii_lo_q,il_lo_q;reg[6:0]ii_hi_q,il_hi_q;
 reg[23:0]denominator;reg[28:0]remainder;reg[5:0]slope;reg[18:0]intercept_product;
 function[6:0]times25_hi(input[1:0]h);begin case(h)0:times25_hi=0;1:times25_hi=25;2:times25_hi=50;3:times25_hi=75;endcase end endfunction
 wire[6:0]ii_top={2'd0,ii_lo_q[23:19]}+ii_hi_q,il_top={2'd0,il_lo_q[23:19]}+il_hi_q;
 wire[25:0]scaled_ii={ii_top,ii_lo_q[18:0]},scaled_il={il_top,il_lo_q[18:0]};
 wire[25:0]variance=scaled_ii-square_q;
 wire signed[26:0]covariance=$signed({1'b0,scaled_il})-$signed({1'b0,cross_q});
 wire[5:0]rounded_q={1'b0,quotient}+({1'b0,remainder}*2>={6'd0,denominator});
 wire signed[18:0]bn=$signed({1'b0,sum_l,4'd0})-$signed({1'b0,intercept_product});
 wire[17:0]mag=bn<0?-bn:bn;wire[14:0]normalized=(mag+18'd100)>>3;
 wire div_valid;wire[10:0]div_q;wire signed[10:0]rounded_b=bn<0?-$signed({1'b0,div_q[9:0]}):$signed({1'b0,div_q[9:0]});
 comic_divide25_9 divider(.clk(clk),.reset(reset),.start(state==B_START||post_start),.use9(post_start),.numerator(post_start?post_numerator:normalized),.valid(div_valid),.quotient(div_q));
 assign sample_ready=state==LOAD;assign post_valid=div_valid&&state==IDLE;assign post_quotient=div_q;
 always @(posedge clk)begin
  if(reset)begin state<=IDLE;valid<=0;coefficient<=0;end else begin valid<=0;case(state)
   IDLE:if(start)begin count<=0;sum_i<=0;sum_l<=0;sum_ii<=0;sum_il<=0;state<=LOAD;end
   LOAD:if(sample_valid)begin sum_i<=sum_i+guide;sum_l<=sum_l+target_luma;sum_ii<=sum_ii+guide*guide;sum_il<=sum_il+guide*target_luma;if(count==24)state<=CALC;else count<=count+1'b1;end
   CALC:begin square_q<=sum_i*sum_i;cross_q<=sum_i*sum_l;ii_lo_q<=sum_ii[18:0]*5'd25;il_lo_q<=sum_il[18:0]*5'd25;ii_hi_q<=times25_hi(sum_ii[20:19]);il_hi_q<=times25_hi(sum_il[20:19]);state<=SETUP;end
   SETUP:begin denominator<=variance+26'd10000;state<=GAIN;end
   GAIN:if(covariance<=0)begin slope<=0;state<=B_PRODUCT;end else if($unsigned(covariance)>={denominator,1'b0})begin slope<=32;state<=B_PRODUCT;end else begin remainder<={covariance[24:0],4'd0};quotient<=0;state<=DIVIDE;end
   DIVIDE:if(remainder>={5'd0,denominator})begin remainder<=remainder-denominator;quotient<=quotient+1'b1;end else state<=ROUND;
   ROUND:begin slope<=rounded_q;state<=B_PRODUCT;end
   B_PRODUCT:begin intercept_product<=slope*sum_i;state<=B_START;end
   B_START:state<=B_WAIT;
   B_WAIT:if(div_valid)state<=STORE;
   STORE:begin coefficient<={rounded_b,slope};valid<=1;state<=IDLE;end
   default:state<=IDLE;
  endcase end
 end
endmodule

module comic_hard_pixel(input wire clk,reset,valid_in,input wire[7:0]guide,input wire[63:0]coefficient,
 output reg valid_out,output reg[5:0]class_id,output reg weak_ink,strong_ink);
 reg pending;reg[15:0]value;reg[9:0]integer_gain;reg signed[9:0]bias;reg[42:0]meta;
 reg[7:0]source_luma;reg signed[11:0]z;reg[7:0]predicted;
 always @*begin z=$signed({1'b0,integer_gain})+$signed({1'b0,(({1'b0,value}+17'd128)>>8)})+$signed(bias);predicted=z<0?0:z>255?255:z[7:0];end
 always @(posedge clk)begin
  if(reset)begin pending<=0;valid_out<=0;end else begin
   pending<=valid_in;valid_out<=pending;
   if(valid_in)begin value<=coefficient[7:0]*guide;integer_gain<=(coefficient[8]?{2'd0,guide}:10'd0)+(coefficient[9]?{1'b0,guide,1'b0}:10'd0);bias<=coefficient[19:10];meta<=coefficient[62:20];source_luma<=guide;end
   if(pending)begin
    class_id<=predicted<meta[25:18]?meta[5:0]:predicted>meta[33:26]?meta[17:12]:meta[11:6];
    weak_ink<=meta[42]&&({1'b0,source_luma}+9'd4<{1'b0,meta[41:34]});
    strong_ink<=meta[42]&&({1'b0,source_luma}+9'd8<{1'b0,meta[41:34]});
   end
  end
 end
endmodule

module comic_divide25_9(input wire clk,reset,start,use9,input wire[14:0]numerator,output reg valid,output reg[10:0]quotient);
 reg busy,den9;reg[15:0]shift;reg[5:0]remainder;reg[2:0]count;reg[1:0]digit;reg[5:0]next_remainder;
 wire[7:0]trial={remainder,shift[15:14]};wire[7:0]d1=den9?8'd9:8'd25,d2=den9?8'd18:8'd50,d3=den9?8'd27:8'd75;
 always @*if(trial>=d3)begin digit=3;next_remainder=trial-d3;end else if(trial>=d2)begin digit=2;next_remainder=trial-d2;end else if(trial>=d1)begin digit=1;next_remainder=trial-d1;end else begin digit=0;next_remainder=trial;end
 always @(posedge clk)begin
  if(reset)begin busy<=0;valid<=0;quotient<=0;end else begin valid<=0;
   if(start&&!busy)begin den9<=use9;busy<=1;shift<={1'b0,numerator};remainder<=0;quotient<=0;count<=0;end
   else if(busy)begin shift<=shift<<2;remainder<=next_remainder;quotient<={quotient[8:0],digit};if(count==7)begin busy<=0;valid<=1;end else count<=count+1'b1;end
  end
 end
endmodule
