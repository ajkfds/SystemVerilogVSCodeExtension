// Parse-test sample: DSP / datapath blocks.
//
// Saturating arithmetic, accumulators, filters, fixed-point scaling. These add
// signed arithmetic, overflow detection and multi-operand expressions - the
// expressions most likely to trip the parser's type / width rules.
//
// See SampleRtl/README.md.

`timescale 1ns / 1ps

// ---------------------------------------------------------------------------
// A saturating adder: detect the overflow and clamp.
// ---------------------------------------------------------------------------
module pt_sat_add #(
    parameter int W = 16
) (
    input  logic signed [W-1:0] a,
    input  logic signed [W-1:0] b,
    output logic signed [W-1:0] y,
    output logic                sat
);
    logic signed [W:0] wide;
    logic              ovf;

    assign wide = a + b;
    // The result overflows when the operands share a sign the sum does not.
    assign ovf = (a[W-1] == b[W-1]) && (wide[W-1] != a[W-1]);

    assign y   = ovf ? (a[W-1] ? {1'b1, {(W-1){1'b0}}} : {1'b0, {(W-1){1'b1}}})
                     : wide[W-1:0];
    assign sat = ovf;
endmodule

// ---------------------------------------------------------------------------
// A multiply-accumulate: the core of every filter.
// ---------------------------------------------------------------------------
module pt_mac #(
    parameter int W  = 8,
    parameter int AW = 32
) (
    input  logic                   clk,     // @clock
    input  logic                   rst_n,   // @reset
    input  logic                   en,
    input  logic                   clear,
    input  logic signed [W-1:0]    a,
    input  logic signed [W-1:0]    b,
    output logic signed [AW-1:0]   acc
);
    logic signed [2*W-1:0] prod;
    logic signed [AW-1:0]  acc_q;

    assign prod = a * b;

    always_ff @(posedge clk or negedge rst_n) begin
        if (!rst_n)    acc_q <= '0;                             // @sync:clk
        else if (clear) acc_q <= '0;                            // @sync:clk
        else if (en)    acc_q <= acc_q + AW'(prod);             // @sync:clk
    end

    assign acc = acc_q;
endmodule

// ---------------------------------------------------------------------------
// A FIR tap: one multiply and one add, so a filter can be a chain of these.
// ---------------------------------------------------------------------------
module pt_fir_tap #(
    parameter int W  = 8,
    parameter int CW = 4
) (
    input  logic                clk,     // @clock
    input  logic                rst_n,   // @reset
    input  logic signed [W-1:0] sample,
    input  logic signed [CW-1:0] coef,
    output logic signed [W+CW-1:0] tap
);
    logic signed [W+CW-1:0] prod_q;

    always_ff @(posedge clk or negedge rst_n) begin
        if (!rst_n) prod_q <= '0;                   // @sync:clk
        else        prod_q <= sample * coef;        // @sync:clk
    end

    assign tap = prod_q;
endmodule

// ---------------------------------------------------------------------------
// A two-tap FIR built from two taps, so a filter is a real hierarchy.
// ---------------------------------------------------------------------------
module pt_fir2 #(
    parameter int W  = 8,
    parameter int CW = 4
) (
    input  logic                   clk,     // @clock
    input  logic                   rst_n,   // @reset
    input  logic signed [W-1:0]    sample,
    input  logic signed [CW-1:0]   c0,
    input  logic signed [CW-1:0]   c1,
    output logic signed [W+CW:0]   y
);
    logic signed [W+CW-1:0] tap0;
    logic signed [W+CW-1:0] tap1;
    logic signed [W-1:0]    sample_d;

    always_ff @(posedge clk or negedge rst_n) begin
        if (!rst_n) sample_d <= '0;     // @sync:clk
        else        sample_d <= sample; // @sync:clk
    end

    pt_fir_tap #(.W(W), .CW(CW)) u_tap0 (
        .clk    (clk),
        .rst_n  (rst_n),
        .sample (sample),
        .coef   (c0),
        .tap    (tap0)
    );

    pt_fir_tap #(.W(W), .CW(CW)) u_tap1 (
        .clk    (clk),
        .rst_n  (rst_n),
        .sample (sample_d),
        .coef   (c1),
        .tap    (tap1)
    );

    assign y = tap0 + tap1;
endmodule

// ---------------------------------------------------------------------------
// A CIC-ish integrator: accumulate, and a matching comb.
// ---------------------------------------------------------------------------
module pt_integrator #(
    parameter int W = 24
) (
    input  logic         clk,     // @clock
    input  logic         rst_n,   // @reset
    input  logic         en,
    input  logic [W-1:0] din,
    output logic [W-1:0] acc
);
    logic [W-1:0] acc_q;

    always_ff @(posedge clk or negedge rst_n) begin
        if (!rst_n)   acc_q <= '0;                  // @sync:clk
        else if (en)  acc_q <= acc_q + din;         // @sync:clk
    end

    assign acc = acc_q;
endmodule

module pt_comb #(
    parameter int W = 24
) (
    input  logic         clk,     // @clock
    input  logic         rst_n,   // @reset
    input  logic         en,
    input  logic [W-1:0] din,
    output logic [W-1:0] dout
);
    logic [W-1:0] prev_q;
    logic [W-1:0] diff_q;

    always_ff @(posedge clk or negedge rst_n) begin
        if (!rst_n) begin
            prev_q <= '0;           // @sync:clk
            diff_q <= '0;           // @sync:clk
        end else if (en) begin
            prev_q <= din;          // @sync:clk
            diff_q <= din - prev_q; // @sync:clk
        end
    end

    assign dout = diff_q;
endmodule

// ---------------------------------------------------------------------------
// A fixed-point scaler: arithmetic shift with rounding.
// ---------------------------------------------------------------------------
module pt_scaler #(
    parameter int W  = 16,
    parameter int SH = 4
) (
    input  logic signed [W-1:0] din,
    output logic signed [W-1:0] dout
);
    localparam logic signed [W-1:0] HALF = SH'(1) <<< (SH - 1);

    assign dout = (din + HALF) >>> SH;
endmodule

// ---------------------------------------------------------------------------
// A min / max tracker: two registers and two comparisons.
// ---------------------------------------------------------------------------
module pt_minmax #(
    parameter int W = 16
) (
    input  logic         clk,     // @clock
    input  logic         rst_n,   // @reset
    input  logic         en,
    input  logic [W-1:0] din,
    output logic [W-1:0] min_o,
    output logic [W-1:0] max_o
);
    logic [W-1:0] min_q;
    logic [W-1:0] max_q;

    always_ff @(posedge clk or negedge rst_n) begin
        if (!rst_n) begin
            min_q <= {W{1'b1}};     // @sync:clk
            max_q <= '0;            // @sync:clk
        end else if (en) begin
            if (din < min_q) min_q <= din;  // @sync:clk
            if (din > max_q) max_q <= din;  // @sync:clk
        end
    end

    assign min_o = min_q;
    assign max_o = max_q;
endmodule

// ---------------------------------------------------------------------------
// A running sum over N samples, using a shift instead of a divide.
// ---------------------------------------------------------------------------
module pt_moving_avg #(
    parameter int W     = 16,
    parameter int SHIFT = 3
) (
    input  logic         clk,     // @clock
    input  logic         rst_n,   // @reset
    input  logic         en,
    input  logic [W-1:0] din,
    output logic [W-1:0] avg
);
    localparam int ACC_W = W + (1 << SHIFT);

    logic [ACC_W-1:0] sum_q;
    logic [W-1:0]     avg_q;

    always_ff @(posedge clk or negedge rst_n) begin
        if (!rst_n) begin
            sum_q <= '0;            // @sync:clk
            avg_q <= '0;            // @sync:clk
        end else if (en) begin
            sum_q <= sum_q + din - (sum_q >> SHIFT);    // @sync:clk
            avg_q <= sum_q[ACC_W-1:SHIFT];              // @sync:clk
        end
    end

    assign avg = avg_q;
endmodule

// ---------------------------------------------------------------------------
// A barrel shifter: a logarithmic shift network, which is a nested
// generate-if the parser has to handle.
// ---------------------------------------------------------------------------
module pt_barrel_shift #(
    parameter int W = 16
) (
    input  logic [W-1:0]  din,
    input  logic [3:0]    amount,
    input  logic          dir,
    input  logic          arith,
    output logic [W-1:0]  dout
);
    // Named stage nets rather than an array of them: an array element assigned
    // inside a generate loop is one net driven from several places as far as the
    // parser is concerned.
    logic [W-1:0] s0, s1, s2, s3, s4;

    assign s0 = din;

    assign s1 = amount[0]
        ? (dir ? (s0 << 1) : (arith ? ($signed(s0) >>> 1) : (s0 >> 1)))
        : s0;

    assign s2 = amount[1]
        ? (dir ? (s1 << 2) : (arith ? ($signed(s1) >>> 2) : (s1 >> 2)))
        : s1;

    assign s3 = amount[2]
        ? (dir ? (s2 << 4) : (arith ? ($signed(s2) >>> 4) : (s2 >> 4)))
        : s2;

    assign s4 = amount[3]
        ? (dir ? (s3 << 8) : (arith ? ($signed(s3) >>> 8) : (s3 >> 8)))
        : s3;

    assign dout = s4;
endmodule

// ---------------------------------------------------------------------------
// A dot-product of two vectors, unrolled with a generate loop.
// ---------------------------------------------------------------------------
module pt_dotprod #(
    parameter int N = 4,
    parameter int W = 8
) (
    input  logic signed [W-1:0] v0_0,
    input  logic signed [W-1:0] v0_1,
    input  logic signed [W-1:0] v1_0,
    input  logic signed [W-1:0] v1_1,
    output logic signed [2*W+3:0] dot
);
    // Four flat operands rather than two unpacked-array ports: an unpacked array
    // port is a shape this parser does not accept, and the point of this block is
    // the unrolled multiply-add, not the port declaration.
    logic signed [2*W-1:0] p0, p1, p2, p3;

    assign p0 = v0_0 * v1_0;
    assign p1 = v0_1 * v1_1;
    assign p2 = v0_0 * v1_1;
    assign p3 = v0_1 * v1_0;

    assign dot = p0 + p1 + p2 + p3;
endmodule

// ---------------------------------------------------------------------------
// A sign-extension helper: used by the top to widen a signed sample.
// ---------------------------------------------------------------------------
module pt_sign_extend #(
    parameter int W_IN  = 8,
    parameter int W_OUT = 16
) (
    input  logic signed [W_IN-1:0]  din,
    output logic signed [W_OUT-1:0] dout
);
    assign dout = W_OUT'(din);
endmodule

// ---------------------------------------------------------------------------
// A quantiser: shift and clamp to a narrower width.
// ---------------------------------------------------------------------------
module pt_quantise #(
    parameter int W_IN  = 16,
    parameter int W_OUT = 8,
    parameter int SH    = 4
) (
    input  logic signed [W_IN-1:0]  din,
    output logic signed [W_OUT-1:0] dout
);
    localparam logic signed [W_IN-1:0] MAXV = W_IN'((1 <<< (W_OUT-1)) - 1);
    localparam logic signed [W_IN-1:0] MINV = -W_IN'(1 <<< (W_OUT-1));

    logic signed [W_IN-1:0] shifted;

    assign shifted = din >>> SH;
    assign dout    = (shifted > MAXV) ? MAXV[W_OUT-1:0] :
                     (shifted < MINV) ? MINV[W_OUT-1:0] :
                     shifted[W_OUT-1:0];
endmodule

// ---------------------------------------------------------------------------
// A Biquad-ish state element: two delay lines, so a filter chain has depth.
// ---------------------------------------------------------------------------
module pt_biquad_state #(
    parameter int W = 16
) (
    input  logic                clk,     // @clock
    input  logic                rst_n,   // @reset
    input  logic                en,
    input  logic signed [W-1:0] x,
    output logic signed [W-1:0] x1,
    output logic signed [W-1:0] x2
);
    logic signed [W-1:0] x1_q;
    logic signed [W-1:0] x2_q;

    always_ff @(posedge clk or negedge rst_n) begin
        if (!rst_n) begin
            x1_q <= '0;     // @sync:clk
            x2_q <= '0;     // @sync:clk
        end else if (en) begin
            x1_q <= x;      // @sync:clk
            x2_q <= x1_q;   // @sync:clk
        end
    end

    assign x1 = x1_q;
    assign x2 = x2_q;
endmodule
