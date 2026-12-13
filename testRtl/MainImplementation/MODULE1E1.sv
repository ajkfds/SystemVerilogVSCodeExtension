`timescale 1ns / 1ps

module MODULE1E1(
// @portgroup: test
input wire [7:0]	DATA_I,	// @sync:CLK_I
output reg [7:0]	DATA_O,	// @sync:CLK_I
// @portgroup:clock & reset
input wire			CLK_I,	// @sync: clock
input wire			RST_X_I	// @sync: reset
);


always_ff @(posedge CLK_I or negedge RST_X_I)
begin
	if(~RST_X_I) begin
		DATA_O	<= 8'h00;
	end else begin
		DATA_O	<= DATA_I;
	end
end

wire	aa = test_func( 8'h00, 1'b0 );


function test_func;
input [7:0]	data_input;
input		test;
begin

end
endfunction



endmodule
