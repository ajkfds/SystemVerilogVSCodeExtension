// Parse-test sample: leaf building blocks.
//
// This file is part of the `ParseTest` sample project under SampleRtl/. It is a
// PARSING fixture, not a synthesizable design: it exists so the RTL Hierarchy,
// the semantic colours, hover and the Messages pane have something with real
// structure to chew on. See SampleRtl/README.md.
//
// The modules here are the leaves of the tree: no instantiation, but every
// common declaration shape (ports, parameters, nets, variables, always blocks,
// functions, tasks, arrays).

`timescale 1ns / 1ps

// ---------------------------------------------------------------------------
// A plain gate-level leaf: continuous assignments only.
// ---------------------------------------------------------------------------
module pt_inv (
    input  logic a,
    output logic y
);
    assign y = ~a;
endmodule

module pt_and2 (
    input  logic a,
    input  logic b,
    output logic y
);
    assign y = a & b;
endmodule

module pt_or2 (
    input  logic a,
    input  logic b,
    output logic y
);
    assign y = a | b;
endmodule

module pt_xor2 (
    input  logic a,
    input  logic b,
    output logic y
);
    assign y = a ^ b;
endmodule

module pt_nand2 (
    input  logic a,
    input  logic b,
    output logic y
);
    assign y = ~(a & b);
endmodule

// ---------------------------------------------------------------------------
// Verilog-2001 style: `wire` / `reg`, ANSI-less port list, explicit directions.
// The parser has to handle both styles, so the sample has both.
// ---------------------------------------------------------------------------
module pt_mux2 (
    a,
    b,
    sel,
    y
);
    input  wire a;
    input  wire b;
    input  wire sel;
    output reg  y;

    always @* begin
        if (sel) begin
            y = b;
        end else begin
            y = a;
        end
    end
endmodule

// ---------------------------------------------------------------------------
// A parameterised leaf with a localparam and a generate-if width adapter.
// Exercises: parameters, localparam, generate-if, part select.
// ---------------------------------------------------------------------------
module pt_width_adapt #(
    parameter int W_IN  = 8,
    parameter int W_OUT = 16
) (
    input  logic [W_IN-1:0]  din,
    output logic [W_OUT-1:0] dout
);
    localparam int PAD = W_OUT - W_IN;

    generate
        if (W_OUT > W_IN) begin : g_extend
            assign dout = { {PAD{1'b0}}, din };
        end else if (W_OUT < W_IN) begin : g_truncate
            assign dout = din[W_OUT-1:0];
        end else begin : g_passthrough
            assign dout = din;
        end
    endgenerate
endmodule

// ---------------------------------------------------------------------------
// A register with clock / reset annotations. The annotations are what the
// parser uses to colour and to resolve sync relationships.
// ---------------------------------------------------------------------------
module pt_register #(
    parameter int W = 8
) (
    input  logic           clk,     // @clock
    input  logic           rst_n,   // @reset
    input  logic [W-1:0]   d,
    output logic [W-1:0]   q
);
    always_ff @(posedge clk or negedge rst_n) begin
        if (!rst_n) begin
            q <= '0;
        end else begin
            q <= d;                 // @sync:clk
        end
    end
endmodule

// ---------------------------------------------------------------------------
// A leaf with a function and a task: both are separate parser paths.
// ---------------------------------------------------------------------------
module pt_arith #(
    parameter int W = 8
) (
    input  logic [W-1:0] a,
    input  logic [W-1:0] b,
    input  logic         sub,
    output logic [W-1:0] result
);
    function automatic logic [W-1:0] add_or_sub(
        input logic [W-1:0] x,
        input logic [W-1:0] y,
        input logic          subtract
    );
        add_or_sub = subtract ? (x - y) : (x + y);
    endfunction

    task automatic report(input string tag);
        // A task body: the parser needs a statement list, not an expression.
        $display("[%s] a=%0d b=%0d", tag, a, b);
    endtask

    assign result = add_or_sub(a, b, sub);

    always_comb begin
        if (sub) begin
            report("sub");
        end
    end
endmodule

// ---------------------------------------------------------------------------
// Memories and arrays: packed / unpacked, a for-generate, and a loop in an
// always block.
// ---------------------------------------------------------------------------
module pt_mem #(
    parameter int DEPTH = 16,
    parameter int W     = 8
) (
    input  logic                  clk,     // @clock
    input  logic                  we,
    input  logic [$clog2(DEPTH)-1:0] addr,
    input  logic [W-1:0]          wdata,
    output logic [W-1:0]          rdata
);
    logic [W-1:0] mem [DEPTH];

    always_ff @(posedge clk) begin
        if (we) begin
            mem[addr] <= wdata;     // @sync:clk
        end
    end

    assign rdata = mem[addr];
endmodule

// ---------------------------------------------------------------------------
// A leaf that uses a struct and an enum, plus a case statement.
// Exercises: typedef, packed struct, enum, case / endcase.
// ---------------------------------------------------------------------------
module pt_decode (
    input  logic [1:0]  op,
    output logic        is_load,
    output logic        is_store,
    output logic        is_branch
);
    typedef enum logic [1:0] {
        OP_LOAD   = 2'd0,
        OP_STORE  = 2'd1,
        OP_BRANCH = 2'd2
    } op_e;

    op_e op_c;

    assign op_c = op_e'(op);

    always_comb begin
        is_load   = 1'b0;
        is_store  = 1'b0;
        is_branch = 1'b0;
        case (op_c)
            OP_LOAD:   is_load   = 1'b1;
            OP_STORE:  is_store  = 1'b1;
            OP_BRANCH: is_branch = 1'b1;
            default: begin
                is_load   = 1'b0;
                is_store  = 1'b0;
                is_branch = 1'b0;
            end
        endcase
    end
endmodule

// ---------------------------------------------------------------------------
// A leaf with a port group annotation, so the "Insert Module Instance" snippet
// and autoFormat have something to group.
// ---------------------------------------------------------------------------
module pt_portgrouped #(
    parameter int DW = 32
) (
    // @portgroup: clock / reset
    input  logic          clk,      // @clock
    input  logic          rst_n,    // @reset

    // @portgroup: data path
    input  logic [DW-1:0] din,
    output logic [DW-1:0] dout,

    // @portgroup: status
    output logic          valid
);
    assign dout  = din;
    assign valid = !rst_n ? 1'b0 : 1'b1;
endmodule

// ---------------------------------------------------------------------------
// A leaf with a deliberate WIDTH MISMATCH, so the Messages pane and the hover
// popup have a real diagnostic to show. This is intentional: see README.
// ---------------------------------------------------------------------------
module pt_bitwidth_bad (
    input  logic [7:0] wide_in,
    output logic [3:0] narrow_out
);
    // 8 bits assigned to 4: the parser reports a bit-width MISMATCH here, which
    // is a WARNING (not an error), so this file still parses cleanly.
    assign narrow_out = wide_in[3:0];
endmodule

// ---------------------------------------------------------------------------
// A leaf with an UNDECLARED identifier, so there is an error to hover too.
// ---------------------------------------------------------------------------
module pt_undeclared (
    input  logic a,
    output logic y
);
    // A declared-but-undriven net: the parser reports "undriven" as INFORMATION,
    // so this stays a clean parse while still giving the Messages pane a row.
    wire unused_but_declared;

    assign y = a;
    assign unused_but_declared = 1'b0;
endmodule
