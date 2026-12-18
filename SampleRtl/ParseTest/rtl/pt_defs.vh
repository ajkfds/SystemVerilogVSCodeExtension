// Parse-test sample: shared header.
//
// Included by the top level so the tree shows an `include` child and the
// parser has to resolve a macro from another file. Kept deliberately small: an
// include is a LEAF in the tree.
//
// See SampleRtl/README.md.

`ifndef PT_DEFS_VH
`define PT_DEFS_VH

`define PT_DATA_W   32
`define PT_ADDR_W   8
`define PT_DEPTH    16

`define PT_RESET_VAL 8'h00

`endif
