# ParseTest — a parsing fixture

**Not a design.** This folder is a *parsing test input*: ~100 modules of
SystemVerilog whose only job is to give the parser, the RTL Hierarchy, the
semantic colours, hover and the Messages pane something with real structure to
work on. Nothing here is meant to be synthesised or simulated.

It is a fourth folder in `testRtl.code-workspace`, so it is its own project (its
own name space) alongside `Chip1Implementation`, `Chip2Implementation` and
`Test`.

```
ParseTest/
└── rtl/
    ├── pt_defs.vh        `define header (an `include leaf in the tree)
    ├── pt_leaf.sv        14 leaves: gates, mux, register, memory, decode, ...
    ├── pt_mid.sv          8 mid-level: for/if-generate, regfile, datapath
    ├── pt_blocks.sv       6 non-module kinds: packages, interfaces, class, program
    ├── pt_alu.sv         12 ALU blocks (one operator family each)
    ├── pt_fsm.sv          6 state machines (binary / one-hot / grey / task-driven)
    ├── pt_mem_family.sv   7 memories: FIFOs, RAMs, shift register, stack, matrix
    ├── pt_periph.sv      17 peripherals: CDC, UART, SPI, timer, CRC, arbiter, ...
    ├── pt_dsp.sv         12 DSP blocks: MAC, FIR, saturating add, barrel shift, ...
    ├── pt_misc.sv        16 assorted: primitives, specify, defparam, assertions
    └── pt_top.sv          the top level, instantiating all of the above
```

## Verifying it parses cleanly

**The sample must produce 0 errors.** Warnings and information messages are
intended (they are what the Messages pane and the hover popup show), but an
error means a construct the parser does not accept — and a fixture that does not
parse is worse than no fixture.

To check, open the workspace and:

1. **RTL Hierarchy** — the `ParseTest` project node must appear, expand to the
   `rtl` folder, and `pt_top.sv` must show ~13 children (the include header plus
   the top-level instances).
2. **Simulation Setup** on `pt_top.sv` — the file list must include every file
   the hierarchy reaches.
3. **Messages** — should be warnings / information only, **no errors**.

## What each file is for

| File | Constructs it exists to exercise |
|---|---|
| `pt_leaf.sv` | ANSI and non-ANSI port lists, `wire`/`reg`/`logic`, parameters, `localparam`, generate-if, functions, tasks, memories, `typedef enum`, packed struct, `case`, `@portgroup` / `@clock` / `@reset` / `@sync` annotations |
| `pt_mid.sv` | for-generate (per-element nodes), if-generate, parameter overrides (same module, different widths), instance arrays (`u_reg[1:0]`), fan-out |
| `pt_blocks.sv` | `package` (leaf + `import` child), `interface` with modports, **an interface containing module instances**, `class`, `program` |
| `pt_alu.sv` | arithmetic / shift / reduction / comparison operators, signed and unsigned, casts, concatenation, replication, part selects (`+:`), ternaries |
| `pt_fsm.sv` | three-block FSMs, one-hot, grey, counter-in-FSM, task-driven transition, illegal-state detector |
| `pt_mem_family.sv` | FIFO with pointer arithmetic, single/dual-port RAM, shift register, LIFO stack (hierarchy), 2-D array |
| `pt_periph.sv` | reset / level synchronisers, edge detect, debounce, clock divider, UART TX+RX, SPI master, timer, PWM, CRC, priority encoder, arbiter, grey converters, IRQ controller |
| `pt_dsp.sv` | saturating add, MAC, FIR tap and 2-tap FIR, integrator/comb, scaler, min/max, moving average, barrel shifter, dot product, sign extend, quantiser |
| `pt_misc.sv` | gate primitives, tri-state, `alias`, `specify`, `defparam`, body parameters, `for`/`while`/`repeat`/`fork`, assertions, `casex`, `unique case`, system tasks, nested generate |
| `pt_top.sv` | `include`, concurrent assertions, `initial` / `final`, hierarchical reference, interface instances, wide fan-out |

## Parser limits this sample works around

These were found by making the sample parse and are recorded so the next person
does not "fix" the sample into failing:

| Construct | What happens | What the sample does instead |
|---|---|---|
| A declaration **after** an instantiation inside a generate block | `illegal module item` (and then `endgenerate missing`, which cascades) | declarations come first in every generate block |
| The same net driven from an instance port **and** an `assign` | `driven by multiple module instance output ports` | each net has exactly one driver |
| Different generate branches assigning the **same** output | treated as multiple drivers | branches drive different nets, a mux selects |
| `case (PARAMETER)` in a generate | `illegal constant expression` | if-generate on the parameter |
| `WIDTH'(expr)` sizing cast in a generate branch | `illegal constant expression` | explicit concatenation with a replication |
| `##[1:8]` (delay range), `##N`, `|=>` in a property | `illegal binary Operator` / `illegal property statement` | plain `\|->` with no cycle delay |
| unpacked array **port** (`input logic [W-1:0] v [N]`) | not accepted | flat scalar ports |

If one of these is fixed in the parser, add the construct back here — that is
what the sample is for. Keep the error count at **0** either way.
