// Parse-test sample: the top level.
//
// This is the entry point of the `ParseTest` project. It instantiates every
// mid-level block, so the RTL Hierarchy below this file is a deep tree with a
// wide fan-out - which is what the expand / background-walk / instance-cache
// behaviour needs to be exercised against.
//
// It also contains the constructs that only appear at the top of a design:
// an `include, concurrent assertions, an `initial` block, a hierarchical
// reference and a bind.
//
// See SampleRtl/README.md.

`timescale 1ns / 1ps

`include "pt_defs.vh"

module pt_top (
    input  logic                    clk,        // @clock
    input  logic                    rst_n,      // @reset

    // @portgroup: control
    input  logic                    start,
    output logic                    busy,

    // @portgroup: data path
    input  logic [`PT_DATA_W-1:0]   din,
    output logic [`PT_DATA_W-1:0]   dout,

    // @portgroup: status
    output logic                    done,
    output logic                    error
);

    // -----------------------------------------------------------------------
    // Internal state
    // -----------------------------------------------------------------------
    logic [`PT_DATA_W-1:0] datapath_y;
    logic [7:0]            ctrl_rdata;
    logic [7:0]            ctrl_wdata;
    logic [3:0]            ctrl_addr;
    logic [1:0]            ctrl_op;
    logic                  ctrl_is_load;
    logic                  ctrl_is_store;
    logic                  ctrl_is_branch;

    logic [15:0]           sum_pipelined;
    logic [15:0]           sum_comb;
    logic [15:0]           adapt_out;
    logic [7:0]            narrow_out;
    logic [15:0]           wide_out;
    logic [3:0]            reg_q;

    logic [`PT_DATA_W-1:0] pkg_dout;
    logic                  pkg_valid;

    // -----------------------------------------------------------------------
    // A monitor interface instance: an interface that contains module
    // instances. The tree must show them nested under this node.
    // -----------------------------------------------------------------------
    pt_monitor_if u_monitor (
        .clk   (clk),
        .rst_n (rst_n)
    );

    // -----------------------------------------------------------------------
    // A bus interface instance, addressed through its modports below.
    // -----------------------------------------------------------------------
    pt_bus_if #(.AW(`PT_ADDR_W), .DW(`PT_DATA_W)) u_bus (
        .clk   (clk),
        .rst_n (rst_n)
    );

    // -----------------------------------------------------------------------
    // The datapath: a wide fan-out of leaves (built by pt_datapath).
    // -----------------------------------------------------------------------
    pt_datapath u_datapath (
        .a   (din[7:0]),
        .b   (din[15:8]),
        .sel (start),
        .op  (ctrl_op[0]),
        .y   (datapath_y[7:0])
    );

    assign datapath_y[`PT_DATA_W-1:8] = '0;

    // -----------------------------------------------------------------------
    // The control block: decode + memory.
    // -----------------------------------------------------------------------
    pt_control u_control (
        .clk       (clk),
        .rst_n     (rst_n),
        .op        (ctrl_op),
        .addr      (ctrl_addr),
        .wdata     (ctrl_wdata),
        .rdata     (ctrl_rdata),
        .is_load   (ctrl_is_load),
        .is_store  (ctrl_is_store),
        .is_branch (ctrl_is_branch)
    );

    // -----------------------------------------------------------------------
    // Adders: one pipelined (if-generate takes g_fast) and one combinational,
    // so the same module appears twice with different parameter overrides.
    // -----------------------------------------------------------------------
    pt_adder_stage #(.W(16), .PIPE(1)) u_adder_pipe (
        .clk   (clk),
        .rst_n (rst_n),
        .a     (din[15:0]),
        .b     (din[31:16]),
        .sum   (sum_pipelined)
    );

    pt_adder_stage #(.W(16), .PIPE(0)) u_adder_comb (
        .clk   (clk),
        .rst_n (rst_n),
        .a     (din[15:0]),
        .b     (din[31:16]),
        .sum   (sum_comb)
    );

    // -----------------------------------------------------------------------
    // Width adapters, including one reached through a case-generate.
    // -----------------------------------------------------------------------
    pt_adapt_case #(.MODE(1), .W_IN(8), .W_OUT(16)) u_adapt (
        .din  (din[7:0]),
        .dout (adapt_out)
    );

    pt_dual_width u_dual (
        .narrow_in  (din[7:0]),
        .wide_in    (din[15:0]),
        .narrow_out (narrow_out),
        .wide_out   (wide_out)
    );

    // -----------------------------------------------------------------------
    // A register array: one node per element in the tree.
    // -----------------------------------------------------------------------
    pt_reg_array u_reg_array (
        .clk   (clk),
        .rst_n (rst_n),
        .d     (din[3:0]),
        .q     (reg_q)
    );

    // -----------------------------------------------------------------------
    // A block that imports two packages.
    // -----------------------------------------------------------------------
    pt_pkg_user u_pkg_user (
        .din   (din),
        .dout  (pkg_dout),
        .valid (pkg_valid)
    );

    // -----------------------------------------------------------------------
    // A block with a port group annotation, so Insert Module Instance has
    // something to group.
    // -----------------------------------------------------------------------
    pt_portgrouped #(.DW(`PT_DATA_W)) u_portgrouped (
        .clk   (clk),
        .rst_n (rst_n),
        .din   (din),
        .dout  (dout),
        .valid ()
    );

    // -----------------------------------------------------------------------
    // A second regfile, at a different depth, so two instances share a module
    // name but not a parameter override.
    // -----------------------------------------------------------------------
    logic [31:0] rf_rdata;
    pt_regfile #(.DEPTH(8), .W(32)) u_regfile_a (
        .clk   (clk),
        .rst_n (rst_n),
        .we    (ctrl_is_store),
        .waddr (ctrl_addr[2:0]),
        .raddr (ctrl_addr[2:0]),
        .wdata (din),
        .rdata (rf_rdata)
    );

    logic [15:0] rf_rdata_b;
    pt_regfile #(.DEPTH(4), .W(16)) u_regfile_b (
        .clk   (clk),
        .rst_n (rst_n),
        .we    (ctrl_is_store),
        .waddr (ctrl_addr[1:0]),
        .raddr (ctrl_addr[1:0]),
        .wdata (din[15:0]),
        .rdata (rf_rdata_b)
    );

    // -----------------------------------------------------------------------
    // The program block and the classes are building blocks too; the program is
    // instantiated here, the classes are only referenced (they are leaves).
    // -----------------------------------------------------------------------
    pt_automatic_check u_check (
        .clk   (clk),
        .rst_n (rst_n)
    );

    // -----------------------------------------------------------------------
    // Behaviour
    // -----------------------------------------------------------------------
    assign ctrl_op    = {ctrl_is_branch, ctrl_is_load};
    assign ctrl_addr  = din[3:0];
    assign ctrl_wdata = din[11:4];

    assign busy  = start && !done;
    assign done  = ctrl_is_branch;
    assign error = pkg_valid && (datapath_y == '0);

    // -----------------------------------------------------------------------
    // Concurrent assertions: a separate parser path, and the tree must not
    // treat them as instantiations.
    // -----------------------------------------------------------------------
    property p_no_x_on_valid;
        @(posedge clk) disable iff (!rst_n) pkg_valid |-> !$isunknown(pkg_dout);
    endproperty

    a_no_x_on_valid : assert property (p_no_x_on_valid)
        else $error("pkg_dout has X while valid");

    property p_done_after_start;
        // `|=>` (non-overlapped), `##N` (a cycle delay) and `##[1:8]` (a delay
        // RANGE) are not accepted by this parser. The plain `|->` form below is
        // what it does handle, and it is the same implication path.
        @(posedge clk) disable iff (!rst_n) start |-> (done || busy);
    endproperty

    a_done_after_start : assert property (p_done_after_start)
        else $warning("no completion after start");

    // -----------------------------------------------------------------------
    // An initial block with a hierarchical reference into a child instance.
    // -----------------------------------------------------------------------
    initial begin
        $display("pt_top: depth=%0d", `PT_DEPTH);
        #1;
        if (u_regfile_a.rdata !== 32'h0) begin
            $display("regfile_a reset value: %0h", u_regfile_a.rdata);
        end
    end

    // -----------------------------------------------------------------------
    // A final block: another construct the parser has to accept.
    // -----------------------------------------------------------------------
    final begin
        $display("pt_top: done");
    end

endmodule
