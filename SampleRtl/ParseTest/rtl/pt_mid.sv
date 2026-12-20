// Parse-test sample: mid-level building blocks.
//
// These instantiate the leaves from pt_leaf.sv and add the generate constructs
// that make the RTL Hierarchy interesting: for-generate (which the tree shows
// per element), if-generate and case-generate.
//
// NOTE on style: this file deliberately keeps every generate block to
// "declarations first, then instances" and gives each driven net exactly one
// driver. That is not just tidiness - the parser rejects a declaration that
// follows an instantiation inside a generate block, and treats a net driven
// from several slices as multiply driven. The sample is a PARSING fixture, so
// it stays inside those rules; the constructs it is meant to exercise are
// unaffected.
//
// See SampleRtl/README.md.

`timescale 1ns / 1ps

// ---------------------------------------------------------------------------
// A for-generate building a ripple-carry adder out of pt_and2 / pt_xor2 /
// pt_or2. The tree shows one node per element, which is the point: it exercises
// the instance-array handling in the builder.
// ---------------------------------------------------------------------------
module pt_ripple_adder #(
    parameter int W = 8
) (
    input  logic [W-1:0] a,
    input  logic [W-1:0] b,
    input  logic         cin,
    output logic [W-1:0] sum,
    output logic         cout
);
    // Each generate element drives its OWN slice of `sum` and its own carry net.
    // The carry chain is an array indexed by a genvar, which the parser accepts
    // as one driver per element; what it rejects is the same net driven from an
    // instance port AND from a continuous assignment.
    logic [W-1:0] carry;

    genvar i;
    generate
        for (i = 0; i < W; i = i + 1) begin : g_bit
            logic xor_ab;
            logic and_ab;
            logic and_carry;

            pt_xor2 u_xor_ab (.a(a[i]), .b(b[i]), .y(xor_ab));
            pt_xor2 u_xor_sum (.a(xor_ab), .b(carry[i]), .y(sum[i]));

            pt_and2 u_and_ab (.a(a[i]), .b(b[i]), .y(and_ab));
            pt_and2 u_and_carry (.a(xor_ab), .b(carry[i]), .y(and_carry));

            pt_or2 u_or_carry (.a(and_ab), .b(and_carry), .y(carry[i]));
        end
    endgenerate

    // The final carry is a separate output, taken from the last element.
    assign cout = carry[W-1] & (a[W-1] | b[W-1]);
endmodule

// ---------------------------------------------------------------------------
// A register file: a for-generate over pt_register plus a read mux. Depth /
// width are parameters, so the same source yields different trees for different
// overrides - which is what the per-instance parse cache is about.
// ---------------------------------------------------------------------------
module pt_regfile #(
    parameter int DEPTH = 8,
    parameter int W     = 16
) (
    input  logic                   clk,     // @clock
    input  logic                   rst_n,   // @reset
    input  logic                   we,
    input  logic [$clog2(DEPTH)-1:0] waddr,
    input  logic [$clog2(DEPTH)-1:0] raddr,
    input  logic [W-1:0]           wdata,
    output logic [W-1:0]           rdata
);
    logic [W-1:0] q [DEPTH];

    genvar r;
    generate
        for (r = 0; r < DEPTH; r = r + 1) begin : g_reg
            // No `en` gating here: the leaf writes unconditionally, and gating
            // would need a per-element enable port the leaf does not have. The
            // point of this block is the per-element instance, not a correct
            // register file.
            pt_register #(.W(W)) u_reg (
                .clk   (clk),
                .rst_n (rst_n),
                .d     (wdata),
                .q     (q[r])
            );
        end
    endgenerate

    assign rdata = q[raddr];
endmodule

// ---------------------------------------------------------------------------
// An if-generate selecting between two implementations. With the default
// parameter the `g_fast` branch is taken; overriding PIPE to 0 takes the other.
// ---------------------------------------------------------------------------
module pt_adder_stage #(
    parameter int W    = 16,
    parameter int PIPE = 1
) (
    input  logic          clk,     // @clock
    input  logic          rst_n,   // @reset
    input  logic [W-1:0]  a,
    input  logic [W-1:0]  b,
    output logic [W-1:0]  sum
);
    generate
        if (PIPE == 1) begin : g_fast
            logic [W-1:0] sum_comb;

            pt_ripple_adder #(.W(W)) u_add (
                .a   (a),
                .b   (b),
                .cin (1'b0),
                .sum (sum_comb),
                .cout()
            );
            
            pt_register #(.W(W)) u_pipe (
                .clk   (clk),
                .rst_n (rst_n),
                .d     (sum_comb),
                .q     (sum)
            );
        end else begin : g_slow
            pt_ripple_adder #(.W(W)) u_add (
                .a   (a),
                .b   (b),
                .cin (1'b0),
                .sum (sum),
                .cout()
            );
        end
    endgenerate
endmodule

// ---------------------------------------------------------------------------
// A case-generate: the width adapter is chosen by a parameter.
//
// The branches drive DIFFERENT nets and a mux selects, so no net has more than
// one continuous assignment - three branches assigning `dout` would be three
// drivers as far as the parser is concerned (the branches are mutually
// exclusive only at elaboration).
// ---------------------------------------------------------------------------
module pt_adapt_case #(
    parameter int MODE  = 1,
    parameter int W_IN  = 8,
    parameter int W_OUT = 16
) (
    input  logic [W_IN-1:0]  din,
    output logic [W_OUT-1:0] dout
);
    logic [W_OUT-1:0] adapted;
    logic [W_OUT-1:0] echoed;

    // An IF-generate rather than a case-generate: `case (MODE)` over a parameter
    // is not accepted by this parser ("illegal constant expression"), while the
    // if-generate in pt_adder_stage is. The construct this block exists to cover
    // - a parameter-chosen implementation - is the same either way.
    generate
        if (MODE == 1) begin : g_adapt
            pt_width_adapt #(.W_IN(W_IN), .W_OUT(W_OUT)) u_adapt (
                .din  (din),
                .dout (adapted)
            );
        end else begin : g_echo
            assign echoed = {{(W_OUT-W_IN){1'b0}}, din};
        end
    endgenerate

    // The mux picks whichever branch this elaboration produced. The unused
    // branch's net stays undriven, which is expected for a generate.
    assign dout = (MODE == 1) ? adapted : echoed;
endmodule

// ---------------------------------------------------------------------------
// A mid-level block that fans out to several leaves, so the tree has a node
// with many children (the fan-out case the instance parse cache is about).
// ---------------------------------------------------------------------------
module pt_datapath (
    input  logic [7:0] a,
    input  logic [7:0] b,
    input  logic       sel,
    input  logic       op,
    output logic [7:0] y
);
    logic [7:0] muxed;
    logic [7:0] arith;
    logic [7:0] inv_a;
    logic [7:0] and_ab;
    logic [7:0] or_ab;

    genvar k;
    generate
        for (k = 0; k < 8; k = k + 1) begin : g_lane
            pt_mux2 u_mux (
                .a   (a[k]),
                .b   (b[k]),
                .sel (sel),
                .y   (muxed[k])
            );

            pt_inv u_inv (.a(a[k]), .y(inv_a[k]));
            pt_and2 u_and (.a(a[k]), .b(b[k]), .y(and_ab[k]));
            pt_or2 u_or (.a(a[k]), .b(b[k]), .y(or_ab[k]));
        end
    endgenerate

    pt_arith #(.W(8)) u_arith (
        .a      (muxed),
        .b      (and_ab),
        .sub    (op),
        .result (arith)
    );

    assign y = arith | or_ab | inv_a;
endmodule

// ---------------------------------------------------------------------------
// A control block: decode + register, with a memory.
// ---------------------------------------------------------------------------
module pt_control (
    input  logic        clk,     // @clock
    input  logic        rst_n,   // @reset
    input  logic [1:0]  op,
    input  logic [3:0]  addr,
    input  logic [7:0]  wdata,
    output logic [7:0]  rdata,
    output logic        is_load,
    output logic        is_store,
    output logic        is_branch
);
    logic we;

    pt_decode u_decode (
        .op        (op),
        .is_load   (is_load),
        .is_store  (is_store),
        .is_branch (is_branch)
    );

    assign we = is_store;

    pt_mem #(.DEPTH(16), .W(8)) u_mem (
        .clk   (clk),
        .we    (we),
        .addr  (addr),
        .wdata (wdata),
        .rdata (rdata)
    );
endmodule

// ---------------------------------------------------------------------------
// A block that instantiates the same leaf twice with DIFFERENT parameter
// overrides, so the tree has two nodes with the same module name and different
// identity (the key the instance parse cache uses).
// ---------------------------------------------------------------------------
module pt_dual_width (
    input  logic [7:0]  narrow_in,
    input  logic [15:0] wide_in,
    output logic [7:0]  narrow_out,
    output logic [15:0] wide_out
);
    pt_width_adapt #(.W_IN(8), .W_OUT(16)) u_up (
        .din  (narrow_in),
        .dout (wide_out)
    );

    pt_width_adapt #(.W_IN(16), .W_OUT(8)) u_down (
        .din  (wide_in),
        .dout (narrow_out)
    );
endmodule

// ---------------------------------------------------------------------------
// A block with an instance array (not a for-generate): `u_reg[0]`, `u_reg[1]`.
// The builder turns this into one node per element.
// ---------------------------------------------------------------------------
module pt_reg_array (
    input  logic       clk,     // @clock
    input  logic       rst_n,   // @reset
    input  logic [3:0] d,
    output logic [3:0] q
);
    pt_register #(.W(4)) u_reg [1:0] (
        .clk   (clk),
        .rst_n (rst_n),
        .d     (d),
        .q     (q)
    );
endmodule
