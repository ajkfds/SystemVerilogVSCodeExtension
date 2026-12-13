`timescale 1ns / 1ps

module TEST_MODULE1;

reg clk	= 1'b0;


wire [1:0]	aa;
wire [2:0]	bb;
reg rst_x;

MODULE1 // @project MainImplementation
MODULE1 (
	.DATA_I	( {aa[1], {4{1'b0}}, bb[2:0]} ),
	.CLK_I	( clk ),
	.RST_X_I	( rst_x )
);



MODULE1 // @project MainImplementation
MODULE2 (
.DATA_I	(  ),
.CLK_I	(  ),
.RST_X_I	(  )
);



TESTSET_MODULE TESTSET_MODULE_0 (

);

endmodule
