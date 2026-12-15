`timescale 1ns / 1ps

module MODULE1(
input wire [7:0]	DATA_I,	// @sync CLK_I
input wire CLK_I,		// @sync clock
input wire	RST_X_I		// @sync reset
);

MODULE1E1 MODULE1E1_0 (
	// test
	.DATA_I	( DATA_I ),
	.DATA_O	(  ),
	// clock & reset
	.CLK_I	(  ),
	.RST_X_I	(  )
);

MODULE1E1 MODULE1E1_1 (
// test
	.DATA_I	(  ),
	.DATA_O	(  ),
// clock & reset
	.CLK_I	(  ),
	.RST_X_I	(  )
);

MODULE1E1 MODULE1E1_2 (
	// test
	.DATA_I	(  ),
	.DATA_O	(  ),
	// clock & reset
	.CLK_I	(  ),
	.RST_X_I	(  )
);


endmodule
