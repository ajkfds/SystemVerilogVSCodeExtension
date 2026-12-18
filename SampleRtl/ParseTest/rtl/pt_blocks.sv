// Parse-test sample: interfaces, packages and classes.
//
// These are BUILDING BLOCK KINDS other than `module`, so the hierarchy and the
// "Insert Module Instance" / property paths have something to distinguish. A
// package is a leaf; an interface can be instantiated and can contain module
// instances of its own.
//
// See SampleRtl/README.md.

`timescale 1ns / 1ps

// ---------------------------------------------------------------------------
// A package: types, parameters and a function. A package is a LEAF in the tree
// (nothing is instantiated inside it), and `import` makes it a child of the
// importing file.
// ---------------------------------------------------------------------------
package pt_types_pkg;

    parameter int PT_DATA_W = 32;

    typedef enum logic [2:0] {
        PT_IDLE  = 3'd0,
        PT_FETCH = 3'd1,
        PT_EXEC  = 3'd2,
        PT_WB    = 3'd3
    } pt_state_e;

    typedef struct packed {
        logic [PT_DATA_W-1:0] data;
        logic [7:0]           addr;
        logic                 valid;
    } pt_word_t;

    function automatic logic [PT_DATA_W-1:0] pt_swap_bytes(input logic [PT_DATA_W-1:0] v);
        pt_swap_bytes = {v[7:0], v[15:8], v[23:16], v[31:24]};
    endfunction

endpackage

// ---------------------------------------------------------------------------
// A second package, imported by the same block, so a file has two package
// children in the tree.
// ---------------------------------------------------------------------------
package pt_math_pkg;

    function automatic int pt_clog2_int(input int v);
        int r;
        int t;
        r = 0;
        t = v - 1;
        while (t > 0) begin
            r = r + 1;
            t = t >> 1;
        end
        return r;
    endfunction

endpackage

// ---------------------------------------------------------------------------
// An interface with signals and a modport. It is instantiated by the top, so it
// appears as an instance node (drawn with the interface's own icon).
// ---------------------------------------------------------------------------
interface pt_bus_if #(
    parameter int AW = 8,
    parameter int DW = 32
) (
    input logic clk,      // @clock
    input logic rst_n     // @reset
);

    logic [AW-1:0] addr;
    logic [DW-1:0] wdata;
    logic [DW-1:0] rdata;
    logic          we;
    logic          re;

    modport master (
        output addr,
        output wdata,
        output we,
        output re,
        input  rdata
    );

    modport slave (
        input  addr,
        input  wdata,
        input  we,
        input  re,
        output rdata
    );

endinterface

// ---------------------------------------------------------------------------
// An interface that CONTAINS module instances. The parser used to reject this
// ("illegal interface item"), so it is worth keeping in the sample: the tree
// must show the modules nested under the interface instance.
// ---------------------------------------------------------------------------
interface pt_monitor_if (
    input logic clk,      // @clock
    input logic rst_n     // @reset
);

    logic [7:0] probe_a;
    logic [7:0] probe_b;
    logic [7:0] probe_y;

    // A module instance inside an interface.
    pt_datapath u_probe_path (
        .a   (probe_a),
        .b   (probe_b),
        .sel (1'b0),
        .op  (1'b0),
        .y   (probe_y)
    );

    pt_inv u_probe_inv (.a(probe_y[0]), .y());

endinterface

// ---------------------------------------------------------------------------
// A class: a building block that is a leaf in the tree. Classes are what makes
// the `class` / `interface class` kinds distinguishable.
// ---------------------------------------------------------------------------
class pt_transaction;

    rand bit [31:0] addr;
    rand bit [31:0] data;
    bit             write;

    function new(bit [31:0] a = 0, bit [31:0] d = 0, bit w = 0);
        addr  = a;
        data  = d;
        write = w;
    endfunction

    function string to_string();
        return $sformatf("addr=%0h data=%0h write=%0b", addr, data, write);
    endfunction

    task display();
        $display("%s", to_string());
    endtask

endclass

// ---------------------------------------------------------------------------
// A program block: another building-block kind. It can instantiate modules.
// ---------------------------------------------------------------------------
program pt_automatic_check (
    input logic clk,
    input logic rst_n
);

    initial begin
        $display("check started");
    end

endprogram

// ---------------------------------------------------------------------------
// A block that imports both packages, so the tree shows two package children
// before its instances.
// ---------------------------------------------------------------------------
module pt_pkg_user (
    input  logic [31:0] din,
    output logic [31:0] dout,
    output logic        valid
);
    import pt_types_pkg::*;
    import pt_math_pkg::*;

    pt_word_t word;
    pt_state_e state;

    always_comb begin
        word.data  = din;
        word.addr  = din[7:0];
        word.valid = 1'b1;
        state      = PT_EXEC;
        dout       = pt_swap_bytes(word.data);
        valid      = word.valid && (state != PT_IDLE);
    end

endmodule
