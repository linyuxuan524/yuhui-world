// Two coefficient lanes per clock, matching the four-group requantizer.
// Parameter writes may stall only during layer/profile setup, never a MAC.
module tri_serial_coefficients(
 input wire clk,reset,
 input wire write_start,input wire [2:0] write_block,
 input wire [255:0] write_multipliers,input wire [63:0] write_shifts,
 output reg write_busy,
 input wire bias_write,input wire [1:0] bias_group,input wire [127:0] bias_data,
 input wire [2:0] read_block,input wire [1:0] read_group,
 output reg [63:0] multipliers,output reg [15:0] shifts,output reg [95:0] biases,
 input wire consume,input wire [2:0] consume_block,input wire [1:0] consume_group
);
 (* ram_style="block" *) reg [79:0] coefficient_words[0:31];
 (* ram_style="block" *) reg [95:0] bias_words[0:3];
 reg [255:0] pending_multipliers;reg [63:0] pending_shifts;
 reg [2:0] pending_block;reg [1:0] pending_group;
 always @(posedge clk)begin
  if(reset)begin write_busy<=0;pending_group<=0;end
  else begin
   if(write_start)begin
    pending_multipliers<=write_multipliers;pending_shifts<=write_shifts;
    pending_block<=write_block;pending_group<=0;write_busy<=1;
   end else if(write_busy)begin
    pending_multipliers<=pending_multipliers>>64;pending_shifts<=pending_shifts>>16;
    pending_group<=pending_group+1'b1;
    if(pending_group==3)write_busy<=0;
   end
  end
 end
 // Memory ports have no reset, allowing native synchronous RAM inference.
 always @(posedge clk)begin
  if(write_busy)coefficient_words[{pending_block,pending_group}]<={pending_shifts[15:0],pending_multipliers[63:0]};
  if(bias_write)bias_words[bias_group]<={bias_data[111:64],bias_data[47:0]};
  {shifts,multipliers}<=coefficient_words[{read_block,read_group}];
  biases<=bias_words[read_group];
 end
 `ifdef VERILATOR
 reg [319:0] reference_coefficients[0:7];reg [383:0] reference_bias;
 reg [319:0] reference_read;reg [95:0] reference_bias_read;
 reg [2:0] tag_block;reg [1:0] tag_group;
 reg [63:0] reference_mul_read;reg [15:0] reference_shift_read;
 always @(posedge clk)begin
  if(write_start)reference_coefficients[write_block]<={write_shifts,write_multipliers};
  if(bias_write)reference_bias[bias_group*96+:96]<={bias_data[111:64],bias_data[47:0]};
  reference_mul_read<=reference_coefficients[read_block][read_group*64+:64];
  reference_shift_read<=reference_coefficients[read_block][256+read_group*16+:16];
  reference_bias_read<=reference_bias[read_group*96+:96];
  tag_block<=read_block;tag_group<=read_group;
  if(!reset)begin
   if(write_start&&write_busy)$fatal(1,"coefficient setup write overlaps pending flush");
   if(consume)begin
    if(write_busy||tag_block!==consume_block||tag_group!==consume_group)$fatal(1,"coefficient consume tag mismatch got=%0d/%0d want=%0d/%0d",tag_block,tag_group,consume_block,consume_group);
    if(multipliers!==reference_mul_read||shifts!==reference_shift_read)$fatal(1,"coefficient consume differs from independent full-vector shadow");
    if(biases!==reference_bias_read)$fatal(1,"bias consume differs from independent full-vector shadow");
   end
  end
 end
 `endif
endmodule
