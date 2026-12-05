// Rounded25-sample means. The shared constant reciprocal is exact over0..6375:
// floor((sum+12)/25) == ((sum+12)*5243)>>17. Exhaustively checked separately.
module comic_local_mean(input wire clk,reset,start,sample_valid,output wire sample_ready,
 input wire[7:0]guide,target_luma,output reg valid,output reg[15:0]means);
 reg[2:0]state;reg[4:0]count;reg[12:0]sum_g,sum_y;reg[25:0]product;
 assign sample_ready=state==1;
 wire[12:0]numerator=(state==2?sum_g:sum_y)+13'd12;
 always @(posedge clk)begin
  if(reset)begin state<=0;valid<=0;means<=0;end else begin valid<=0;case(state)
   0:if(start)begin sum_g<=0;sum_y<=0;count<=0;state<=1;end
   1:if(sample_valid)begin sum_g<=sum_g+guide;sum_y<=sum_y+target_luma;if(count==24)state<=2;else count<=count+1'b1;end
   2:begin product<=numerator*13'd5243;state<=3;end
   3:begin means[7:0]<=product[24:17];product<=numerator*13'd5243;state<=4;end
   4:begin means[15:8]<=product[24:17];state<=5;end
   5:begin valid<=1;state<=0;end
   default:state<=0;
  endcase end
 end
endmodule

// Fixed-slope1, locally adapted hard palette boundaries. Source colour remains
// discrete; the guide sets boundary positions, never an RGB blend.
module comic_local_cut(input wire clk,reset,start,input wire[15:0]means,
 input wire[7:0]target_low,target_high,guide_center,input wire[17:0]anchors,input wire confidence,
 output reg valid,output reg[39:0]coefficient);
 wire signed[10:0]nlow=$signed({3'd0,means[7:0]})+$signed({3'd0,target_low})-$signed({3'd0,means[15:8]});
 wire signed[10:0]nhigh=$signed({3'd0,means[7:0]})+$signed({3'd0,target_high})+11'sd1-$signed({3'd0,means[15:8]});
 wire[8:0]cut_low=target_low==0?9'd0:nlow<0?9'd0:nlow>256?9'd256:nlow[8:0];
 wire[8:0]cut_high=target_high==255?9'd256:nhigh<0?9'd0:nhigh>256?9'd256:nhigh[8:0];
 wire[8:0]guide_cut=guide_center>4?{1'b0,guide_center}-9'd4:9'd0;
 wire[8:0]final_low=confidence&&guide_cut>cut_low?guide_cut:cut_low;
 wire[8:0]final_high=cut_high<final_low?final_low:cut_high;
 always @(posedge clk)begin
  if(reset)begin valid<=0;coefficient<=0;end else begin valid<=start;if(start)coefficient<={3'd0,confidence,final_high,final_low,anchors};end
 end
endmodule

module comic_inverse_pixel(input wire clk,reset,valid_in,input wire[7:0]guide,input wire[39:0]coefficient,
 output reg valid_out,output reg[5:0]class_id,output reg weak_ink,strong_ink);
 always @(posedge clk)begin
  if(reset)valid_out<=0;else begin
   valid_out<=valid_in;
   if(valid_in)begin
    class_id<={1'b0,guide}<coefficient[26:18]?coefficient[5:0]:{1'b0,guide}>=coefficient[35:27]?coefficient[17:12]:coefficient[11:6];
    weak_ink<=coefficient[36]&&({1'b0,guide}<coefficient[26:18]);
    strong_ink<=coefficient[36]&&({1'b0,guide}+9'd8<coefficient[26:18]);
   end
  end
 end
endmodule
