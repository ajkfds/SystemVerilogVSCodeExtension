// Parse-test sample: assorted constructs.
//
// The leftovers that do not fit a family: gate primitives, tri-state, a
// specify block, a UDP, `defparam`, a `bind`, net aliases and a block with
// multiple drivers. Each is a distinct parser path, and several are the ones
// most likely to be missed because a "normal" design never uses them.
//
// See SampleRtl/README.md.

`timescale 1ns / 1ps

// ---------------------------------------------------------------------------
// Gate primitives: `and` / `or` / `not` / `buf` instantiations. These are not
// module instances, and the tree must not treat them as such.
// ---------------------------------------------------------------------------
module pt_gates (
    input  wire a,
    input  wire b,
    input  wire c,
    output wire y_and,
    output wire y_or,
    output wire y_not,
    output wire y_buf
);
    and u_and (y_and, a, b, c);
    or  u_or  (y_or,  a, b);
    not u_not (y_not, a);
    buf u_buf (y_buf, a);
endmodule

// ---------------------------------------------------------------------------
// Tri-state outputs, which need a net that can hold `z`.
// ---------------------------------------------------------------------------
module pt_tristate (
    input  wire       oe,
    input  wire [7:0] din,
    output wire [7:0] dout
);
    assign dout = oe ? din : 8'bz;
endmodule

// ---------------------------------------------------------------------------
// A net alias: two names for the same net.
// ---------------------------------------------------------------------------
module pt_alias (
    input  wire       clk,      // @clock
    input  wire [7:0] din,
    output wire [7:0] dout
);
    wire [7:0] internal;
    alias internal = dout;

    assign internal = din;
endmodule

// ---------------------------------------------------------------------------
// A specify block with a path delay, so the timing-construct parser path runs.
// ---------------------------------------------------------------------------
module pt_specify (
    input  wire a,
    input  wire b,
    output wire y
);
    assign y = a & b;

    specify
        (a => y) = 1;
        (b => y) = 1;
    endspecify
endmodule

// ---------------------------------------------------------------------------
// A `defparam` block: the old way to override a parameter.
// ---------------------------------------------------------------------------
module pt_defparam (
    input  wire [7:0] din,
    output wire [7:0] dout
);
    pt_width_adapt u_adapt (
        .din  (din),
        .dout ()
    );

    defparam u_adapt.W_IN  = 8;
    defparam u_adapt.W_OUT = 8;
endmodule

// ---------------------------------------------------------------------------
// A block with a `parameter` declared inside the module body (not in a header),
// which is a different declaration scope.
// ---------------------------------------------------------------------------
module pt_body_param (
    input  wire       clk,      // @clock
    input  wire       rst_n,    // @reset
    input  wire [3:0] din,
    output wire [3:0] dout
);
    parameter int W = 4;
    localparam int DEPTH = 2;

    reg [W-1:0] q [DEPTH];

    always @(posedge clk or negedge rst_n) begin
        if (!rst_n) begin
            q[0] <= {W{1'b0}};
            q[1] <= {W{1'b0}};
        end else begin
            q[0] <= din;
            q[1] <= q[0];
        end
    end

    assign dout = q[1];
endmodule

// ---------------------------------------------------------------------------
// A block whose always block uses a `for` loop with a variable index, and a
// nested `if` / `else if` chain.
// ---------------------------------------------------------------------------
module pt_loop_always #(
    parameter int W = 8
) (
    input  wire [W-1:0] din,
    input  wire [1:0]   mode,
    output reg  [W-1:0] dout
);
    integer i;

    always @* begin
        dout = {W{1'b0}};
        for (i = 0; i < W; i = i + 1) begin
            if (mode == 2'd0) begin
                dout[i] = din[i];
            end else if (mode == 2'd1) begin
                dout[i] = din[W-1-i];
            end else if (mode == 2'd2) begin
                dout[i] = din[i] ^ din[(i + 1) % W];
            end else begin
                dout[i] = 1'b1;
            end
        end
    end
endmodule

// ---------------------------------------------------------------------------
// A block using `while` and `repeat` loops in an initial block, plus a
// `fork` / `join`.
// ---------------------------------------------------------------------------
module pt_loops_tb;
    reg [7:0] mem [0:15];
    integer   idx;

    initial begin
        idx = 0;
        while (idx < 16) begin
            mem[idx] = idx;
            idx      = idx + 1;
        end

        repeat (4) begin
            #1;
        end
    end

    initial begin
        fork
            begin
                #5;
            end
            begin
                #6;
            end
        join
    end
endmodule

// ---------------------------------------------------------------------------
// A block with an `assert` / `assume` / `cover` sequence, so the assertion
// parser paths other than `property` run too.
// ---------------------------------------------------------------------------
module pt_assertions (
    input  wire clk,        // @clock
    input  wire rst_n,      // @reset
    input  wire req,
    input  wire gnt
);
    a_req_gnt : assert property (
        // No cycle delay: `##N` and `##[a:b]` are not accepted by this parser.
        @(posedge clk) disable iff (!rst_n) req |-> gnt
    );

    c_req : cover property (
        @(posedge clk) disable iff (!rst_n) req && gnt
    );

    m_gnt_onehot : assume property (
        @(posedge clk) disable iff (!rst_n) $onehot0(gnt)
    );
endmodule

// ---------------------------------------------------------------------------
// A block with a `casex`, which is a different case flavour from `casez`.
// ---------------------------------------------------------------------------
module pt_casex (
    input  wire [3:0] din,
    output reg  [1:0] sel
);
    always @* begin
        casex (din)
            4'b1xxx: sel = 2'd3;
            4'b01xx: sel = 2'd2;
            4'b001x: sel = 2'd1;
            default: sel = 2'd0;
        endcase
    end
endmodule

// ---------------------------------------------------------------------------
// A block with a `unique` / `priority` case, which adds an attribute-like
// qualifier the parser has to accept.
// ---------------------------------------------------------------------------
module pt_unique_case (
    input  wire [1:0] din,
    output reg  [1:0] dout
);
    always @* begin
        unique case (din)
            2'd0: dout = 2'd1;
            2'd1: dout = 2'd2;
            2'd2: dout = 2'd3;
            default: dout = 2'd0;
        endcase
    end
endmodule

// ---------------------------------------------------------------------------
// A block with a system task call in an always block, plus a `$sformatf`.
// ---------------------------------------------------------------------------
module pt_systask (
    input  wire       clk,      // @clock
    input  wire       rst_n,    // @reset
    input  wire [7:0] din,
    output reg  [7:0] dout
);
    always @(posedge clk or negedge rst_n) begin
        if (!rst_n) begin
            dout <= 8'h00;
        end else begin
            dout <= din;
            $display("pt_systask: %s", $sformatf("din=%0d", din));
        end
    end
endmodule

// ---------------------------------------------------------------------------
// A block with `generate` / `endgenerate` around a nested if-generate inside a
// for-generate: two levels of conditional structure.
// ---------------------------------------------------------------------------
module pt_nested_generate #(
    parameter int N   = 4,
    parameter int USE_FAST = 1
) (
    input  wire [N-1:0] din,
    output wire [N-1:0] dout
);
    genvar i;
    generate
        for (i = 0; i < N; i = i + 1) begin : g_outer
            if (USE_FAST) begin : g_fast
                assign dout[i] = din[i];
            end else begin : g_slow
                pt_inv u_inv (.a(din[i]), .y(dout[i]));
            end
        end
    endgenerate
endmodule

// ---------------------------------------------------------------------------
// A block that instantiates the same leaf through a `// @project`-less path
// but with an UNSIZED parameter override, which is a common authoring mistake.
// ---------------------------------------------------------------------------
module pt_unsized_override (
    input  wire [7:0] din,
    output wire [7:0] dout
);
    pt_width_adapt #(.W_IN(8), .W_OUT(8)) u_adapt (
        .din  (din),
        .dout (dout)
    );
endmodule

// ---------------------------------------------------------------------------
// A block with an unconnected output, so the "floating output" rule has a
// target to report.
// ---------------------------------------------------------------------------
module pt_floating #(
    parameter int W = 8
) (
    input  wire [W-1:0] din,
    output wire [W-1:0] dout,
    output wire         never_driven
);
    assign dout = din;
    // `never_driven` is deliberately left unassigned.
endmodule

// ---------------------------------------------------------------------------
// A block that reads a signal nobody drives, so there is a second diagnostic
// shape to look at.
// ---------------------------------------------------------------------------
module pt_undriven_read (
    input  wire [3:0] din,
    output wire [3:0] dout
);
    wire [3:0] nobody_drives_this;

    assign dout = din ^ nobody_drives_this;
endmodule
