`timescale 1ns / 1ps

module CPU(
input wire		ENABLE_I,				// @sync CLK_I
output			MEMORY_WRITE_ENABLE_O,	// @sync CLK_I
input [7:0]		MEMORY_READ_DATA_I,		// @sync CLK_I
output [7:0]	MEMORY_WRITE_DATA_O,	// @sync CLK_I
input 	CLK_I,		// @sync clock
input	RST_X_I		// @sync reset
);


function [1:0] get_state_next;
begin
	
end
endfunction


endmodule
