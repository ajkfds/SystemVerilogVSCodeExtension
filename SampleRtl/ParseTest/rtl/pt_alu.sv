// Parse-test sample: ALU family.
//
// Twelve arithmetic / logic blocks, each covering a different operator and
// width-handling shape. The point is OPERATOR COVERAGE for the parser and the
// semantic colouring: arithmetic, shifts, reductions, comparisons, casts,
// concatenation, replication, signedness.
//
// See SampleRtl/README.md.

`timescale 1ns / 1ps

module pt_alu_add #(
    parameter int W = 8
) (
    input  logic [W-1:0] a,
    input  logic [W-1:0] b,
    output logic [W-1:0] y,
    output logic         carry
);
    logic [W:0] wide;
    assign wide  = {1'b0, a} + {1'b0, b};
    assign y     = wide[W-1:0];
    assign carry = wide[W];
endmodule

module pt_alu_sub #(
    parameter int W = 8
) (
    input  logic [W-1:0] a,
    input  logic [W-1:0] b,
    output logic [W-1:0] y,
    output logic         borrow
);
    logic [W:0] wide;
    assign wide   = {1'b0, a} - {1'b0, b};
    assign y      = wide[W-1:0];
    assign borrow = wide[W];
endmodule

module pt_alu_mul #(
    parameter int W = 8
) (
    input  logic [W-1:0] a,
    input  logic [W-1:0] b,
    output logic [2*W-1:0] y
);
    assign y = a * b;
endmodule

module pt_alu_div #(
    parameter int W = 8
) (
    input  logic [W-1:0] a,
    input  logic [W-1:0] b,
    output logic [W-1:0] q,
    output logic [W-1:0] r
);
    // Division by zero is undefined; the guard is here so the sample shows a
    // conditional expression with a comparison operator.
    assign q = (b == '0) ? '1 : (a / b);
    assign r = (b == '0) ? '0 : (a % b);
endmodule

module pt_alu_shift #(
    parameter int W = 16
) (
    input  logic [W-1:0] a,
    input  logic [3:0]   sh,
    input  logic         arith,
    output logic [W-1:0] left,
    output logic [W-1:0] right
);
    assign left  = a << sh;
    assign right = arith ? ($signed(a) >>> sh) : (a >> sh);
endmodule

module pt_alu_reduce #(
    parameter int W = 8
) (
    input  logic [W-1:0] a,
    output logic         and_all,
    output logic         or_all,
    output logic         xor_all,
    output logic         nand_all
);
    assign and_all  = &a;
    assign or_all   = |a;
    assign xor_all  = ^a;
    assign nand_all = ~&a;
endmodule

module pt_alu_cmp #(
    parameter int W = 8
) (
    input  logic [W-1:0] a,
    input  logic [W-1:0] b,
    output logic         eq,
    output logic         ne,
    output logic         lt,
    output logic         le,
    output logic         gt,
    output logic         ge
);
    assign eq = (a == b);
    assign ne = (a != b);
    assign lt = (a <  b);
    assign le = (a <= b);
    assign gt = (a >  b);
    assign ge = (a >= b);
endmodule

module pt_alu_signed #(
    parameter int W = 8
) (
    input  logic signed [W-1:0] a,
    input  logic signed [W-1:0] b,
    output logic signed [W-1:0] y
);
    assign y = a + b;
endmodule

module pt_alu_cast #(
    parameter int W = 8
) (
    input  logic [W-1:0]   a,
    output logic [2*W-1:0] zero_ext,
    output logic [2*W-1:0] sign_ext
);
    assign zero_ext = {W'(1'b0) == 1'b0 ? 2*W'(a) : '0};
    assign sign_ext = 2*W'($signed(a));
endmodule

module pt_alu_concat #(
    parameter int W = 4
) (
    input  logic [W-1:0] a,
    input  logic [W-1:0] b,
    output logic [4*W-1:0] cat,
    output logic [4*W-1:0] repl
);
    assign cat  = {a, b, a, b};
    assign repl = {4{a}};
endmodule

module pt_alu_partsel #(
    parameter int W = 16
) (
    input  logic [W-1:0] a,
    input  logic [3:0]   idx,
    output logic         bit_at,
    output logic [3:0]   nibble,
    output logic [W-1:0] masked
);
    assign bit_at = a[idx];
    assign nibble = a[idx +: 4];
    assign masked = a & ~(W'(1) << idx);
endmodule

module pt_alu_ternary #(
    parameter int W = 8
) (
    input  logic [W-1:0] a,
    input  logic [W-1:0] b,
    input  logic [W-1:0] c,
    input  logic [1:0]   sel,
    output logic [W-1:0] y
);
    assign y = (sel == 2'd0) ? a :
               (sel == 2'd1) ? b :
               (sel == 2'd2) ? c : '0;
endmodule
