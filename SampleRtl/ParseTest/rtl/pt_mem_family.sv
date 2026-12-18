// Parse-test sample: memories and queues.
//
// FIFOs, a RAM wrapper, a shift register and a stack. These add array
// declarations, pointer arithmetic and multi-dimensional indexing - the shapes
// the parser's data-object paths are most likely to get wrong.
//
// See SampleRtl/README.md.

`timescale 1ns / 1ps

// ---------------------------------------------------------------------------
// A synchronous FIFO with a registered read. Pointer wraparound via a
// comparison rather than a mask, so the comparison operators are exercised.
// ---------------------------------------------------------------------------
module pt_fifo_sync #(
    parameter int DEPTH = 8,
    parameter int W     = 8
) (
    input  logic                       clk,     // @clock
    input  logic                       rst_n,   // @reset
    input  logic                       push,
    input  logic [W-1:0]               wdata,
    input  logic                       pop,
    output logic [W-1:0]               rdata,
    output logic                       full,
    output logic                       empty,
    output logic [$clog2(DEPTH):0]     level
);
    logic [W-1:0]      mem [DEPTH];
    logic [$clog2(DEPTH)-1:0] wptr_q, rptr_q;
    logic [$clog2(DEPTH):0]   count_q;

    assign full  = (count_q == DEPTH[$clog2(DEPTH):0]);
    assign empty = (count_q == '0);
    assign level = count_q;
    assign rdata = mem[rptr_q];

    always_ff @(posedge clk or negedge rst_n) begin
        if (!rst_n) begin
            wptr_q  <= '0;          // @sync:clk
            rptr_q  <= '0;          // @sync:clk
            count_q <= '0;          // @sync:clk
        end else begin
            if (push && !full) begin
                mem[wptr_q] <= wdata;           // @sync:clk
                wptr_q      <= wptr_q + 1'b1;   // @sync:clk
            end
            if (pop && !empty) begin
                rptr_q <= rptr_q + 1'b1;        // @sync:clk
            end
            case ({push && !full, pop && !empty})
                2'b10:   count_q <= count_q + 1'b1;   // @sync:clk
                2'b01:   count_q <= count_q - 1'b1;   // @sync:clk
                default: count_q <= count_q;          // @sync:clk
            endcase
        end
    end
endmodule

// ---------------------------------------------------------------------------
// A single-port RAM with a read-first policy. Two always blocks: the memory
// write and the read register.
// ---------------------------------------------------------------------------
module pt_ram_sp #(
    parameter int DEPTH = 16,
    parameter int W     = 8,
    parameter int AW    = 4
) (
    input  logic          clk,     // @clock
    input  logic          en,
    input  logic          we,
    input  logic [AW-1:0] addr,
    input  logic [W-1:0]  wdata,
    output logic [W-1:0]  rdata
);
    logic [W-1:0] mem [DEPTH];
    logic [W-1:0] rdata_q;

    always_ff @(posedge clk) begin
        if (en && we) begin
            mem[addr] <= wdata;     // @sync:clk
        end
    end

    always_ff @(posedge clk) begin
        if (en && !we) begin
            rdata_q <= mem[addr];   // @sync:clk
        end
    end

    assign rdata = rdata_q;
endmodule

// ---------------------------------------------------------------------------
// A dual-port RAM: two independent ports, which means two address decoders.
// ---------------------------------------------------------------------------
module pt_ram_dp #(
    parameter int DEPTH = 16,
    parameter int W     = 8,
    parameter int AW    = 4
) (
    input  logic          clk,     // @clock
    input  logic          we_a,
    input  logic [AW-1:0] addr_a,
    input  logic [W-1:0]  wdata_a,
    output logic [W-1:0]  rdata_a,
    input  logic          we_b,
    input  logic [AW-1:0] addr_b,
    input  logic [W-1:0]  wdata_b,
    output logic [W-1:0]  rdata_b
);
    logic [W-1:0] mem [DEPTH];

    always_ff @(posedge clk) begin
        if (we_a) mem[addr_a] <= wdata_a;   // @sync:clk
    end

    always_ff @(posedge clk) begin
        if (we_b) mem[addr_b] <= wdata_b;   // @sync:clk
    end

    assign rdata_a = mem[addr_a];
    assign rdata_b = mem[addr_b];
endmodule

// ---------------------------------------------------------------------------
// A shift register with enable, and a parallel load.
// ---------------------------------------------------------------------------
module pt_shift_reg #(
    parameter int W = 8
) (
    input  logic         clk,     // @clock
    input  logic         rst_n,   // @reset
    input  logic         en,
    input  logic         load,
    input  logic         dir,
    input  logic [W-1:0] pdata,
    input  logic         sdata,
    output logic [W-1:0] q
);
    logic [W-1:0] q_q;

    always_ff @(posedge clk or negedge rst_n) begin
        if (!rst_n) begin
            q_q <= '0;                  // @sync:clk
        end else if (load) begin
            q_q <= pdata;               // @sync:clk
        end else if (en) begin
            q_q <= dir ? {q_q[W-2:0], sdata} : {sdata, q_q[W-1:1]};   // @sync:clk
        end
    end

    assign q = q_q;
endmodule

// ---------------------------------------------------------------------------
// A LIFO stack built on a RAM instance: a mid-level block that instantiates
// another mid-level block.
// ---------------------------------------------------------------------------
module pt_stack #(
    parameter int DEPTH = 8,
    parameter int W     = 8
) (
    input  logic                       clk,     // @clock
    input  logic                       rst_n,   // @reset
    input  logic                       push,
    input  logic                       pop,
    input  logic [W-1:0]               wdata,
    output logic [W-1:0]               rdata,
    output logic                       full,
    output logic                       empty
);
    localparam int AW = 3;

    logic [AW-1:0] sp_q;
    logic [W-1:0]  mem_out;

    pt_ram_sp #(.DEPTH(DEPTH), .W(W), .AW(AW)) u_ram (
        .clk   (clk),
        .en    (push | pop),
        .we    (push),
        .addr  (sp_q),
        .wdata (wdata),
        .rdata (mem_out)
    );

    always_ff @(posedge clk or negedge rst_n) begin
        if (!rst_n) begin
            sp_q <= '0;                 // @sync:clk
        end else if (push && !full) begin
            sp_q <= sp_q + 1'b1;        // @sync:clk
        end else if (pop && !empty) begin
            sp_q <= sp_q - 1'b1;        // @sync:clk
        end
    end

    assign full  = (sp_q == DEPTH[AW-1:0]);
    assign empty = (sp_q == '0);
    assign rdata = mem_out;
endmodule

// ---------------------------------------------------------------------------
// A 2-D array (an array of vectors indexed twice), which is a different data
// object shape from a plain memory.
// ---------------------------------------------------------------------------
module pt_matrix #(
    parameter int ROWS = 4,
    parameter int COLS = 4,
    parameter int W    = 8
) (
    input  logic [W-1:0]         din,
    input  logic [1:0]           row,
    input  logic [1:0]           col,
    output logic [W-1:0]         dout,
    output logic [ROWS*W-1:0]    flat
);
    logic [W-1:0] matrix [ROWS][COLS];

    always_comb begin
        matrix[row][col] = din;
        dout             = matrix[col][row];
    end

    genvar r;
    generate
        for (r = 0; r < ROWS; r = r + 1) begin : g_row
            assign flat[r*W +: W] = matrix[r][0];
        end
    endgenerate
endmodule

// ---------------------------------------------------------------------------
// A credit counter: a small memory-less queue, useful for the
// "driver / receiver" trace in Connection Check.
// ---------------------------------------------------------------------------
module pt_credit_counter #(
    parameter int MAX_CREDIT = 8
) (
    input  logic       clk,     // @clock
    input  logic       rst_n,   // @reset
    input  logic       alloc,
    input  logic       free_one,
    output logic [3:0] credit,
    output logic       can_alloc
);
    logic [3:0] credit_q;

    always_ff @(posedge clk or negedge rst_n) begin
        if (!rst_n) begin
            credit_q <= MAX_CREDIT[3:0];        // @sync:clk
        end else if (alloc && !free_one) begin
            credit_q <= credit_q - 4'd1;        // @sync:clk
        end else if (free_one && !alloc) begin
            credit_q <= credit_q + 4'd1;        // @sync:clk
        end
    end

    assign credit    = credit_q;
    assign can_alloc = (credit_q != 4'd0);
endmodule
