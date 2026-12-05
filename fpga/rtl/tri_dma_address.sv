// Command states are mutually exclusive. Select the operands before the two
// modulo-2^32 adders; no register, request, latency or memory traffic changes.
module tri_dma_address(
 input wire param_cmd,weight_cmd,bias_cmd,row_cmd,add_a_cmd,add_b_cmd,add_w_cmd,
 input wire native_a16,gather_pw,input_c8_major,a2_argmax,a2_concat,input_convert,resize_copy,
 input wire [31:0] parameters_base,weights_base,biases_base,scratch_base,input0_base,input1_base,
 input wire [31:0] parameter_offset,weight_offset,slice_weight_offset,bias_offset,
 input wire [31:0] row_plane_offset,input0_row_bytes,output_offset,
 input wire [31:0] concat_offset,add_offset,write_offset,
 input wire [2:0] slice_block,row_load_block,
 input wire [24:0] plane_bytes,input wire [14:0] plane_row_bytes,
 input wire [9:0] next_load_row,output_y,
 output wire [31:0] address
);
 reg [31:0] base,offset_a,offset_b;
 // Row DMA and Resize never issue simultaneously. Share their row product.
 wire [9:0] row_index=row_cmd?next_load_row:
                        a2_argmax?output_y:(output_y>>1);
 wire [31:0] row_stride=(row_cmd&&!gather_pw&&!input_c8_major)?input0_row_bytes:
                         {17'd0,plane_row_bytes};
 wire [31:0] row_offset=row_index*row_stride;
 // Gather uses the same sequential plane cursor as ordinary C8 row DMA.
 wire [31:0] convert_offset=output_y*32'd5120;
 always @* begin
  base=scratch_base;offset_a=output_offset;offset_b=write_offset;
  if(param_cmd)begin base=parameters_base;offset_a=parameter_offset;offset_b=0;end
  else if(weight_cmd)begin base=weights_base;offset_a=weight_offset;offset_b=slice_weight_offset;end
  else if(bias_cmd)begin base=biases_base;offset_a=bias_offset;offset_b=native_a16?{23'd0,slice_block,6'd0}:32'd0;end
  else if(row_cmd)begin
   base=gather_pw&&row_load_block>=2?input1_base:input0_base;
   offset_a=(gather_pw||input_c8_major)?row_plane_offset:32'd0;
   offset_b=row_offset;
  end else if(add_a_cmd)begin
   base=!a2_argmax&&a2_concat&&slice_block>=2?input1_base:input0_base;
   offset_a=(a2_argmax||a2_concat||(!input_convert&&resize_copy))?row_plane_offset:32'd0;
   offset_b=a2_argmax?row_offset:a2_concat?concat_offset:input_convert?convert_offset:resize_copy?row_offset:add_offset;
  end else if(add_b_cmd)begin
   base=!a2_concat&&input_convert?input0_base:input1_base;
   offset_a=a2_concat?slice_weight_offset:input_convert?32'd2560:32'd0;
   offset_b=a2_concat?concat_offset:input_convert?convert_offset:add_offset;
  end else if(add_w_cmd)offset_b=add_offset;
 end
 assign address=(base+offset_a)+offset_b;
endmodule
