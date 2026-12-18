// Parse-test sample: state machines.
//
// Six FSMs in different styles. State machines are the densest source of
// `case` / `always_ff` / `always_comb` / enum / localparam shapes, and each
// style exercises a different parser path.
//
// See SampleRtl/README.md.

`timescale 1ns / 1ps

// ---------------------------------------------------------------------------
// A classic three-block FSM: next-state combinational, state register, output.
// ---------------------------------------------------------------------------
module pt_fsm_basic (
    input  logic       clk,     // @clock
    input  logic       rst_n,   // @reset
    input  logic       start,
    input  logic       done_i,
    output logic       busy,
    output logic [1:0] state_o
);
    typedef enum logic [1:0] {
        S_IDLE  = 2'd0,
        S_RUN   = 2'd1,
        S_WAIT  = 2'd2,
        S_ERROR = 2'd3
    } state_e;

    state_e state_q, state_d;

    always_comb begin
        state_d = state_q;
        unique case (state_q)
            S_IDLE:  if (start)  state_d = S_RUN;
            S_RUN:   if (done_i) state_d = S_WAIT;
            S_WAIT:  state_d = S_IDLE;
            S_ERROR: state_d = S_IDLE;
            default: state_d = S_IDLE;
        endcase
    end

    always_ff @(posedge clk or negedge rst_n) begin
        if (!rst_n) begin
            state_q <= S_IDLE;      // @sync:clk
        end else begin
            state_q <= state_d;     // @sync:clk
        end
    end

    assign busy    = (state_q == S_RUN) || (state_q == S_WAIT);
    assign state_o = state_q;
endmodule

// ---------------------------------------------------------------------------
// A one-hot FSM with localparam-encoded states and an explicit `default`.
// ---------------------------------------------------------------------------
module pt_fsm_onehot (
    input  logic       clk,     // @clock
    input  logic       rst_n,   // @reset
    input  logic       req,
    input  logic       ack,
    output logic       grant
);
    localparam int N_STATES = 4;
    localparam logic [N_STATES-1:0] OH_IDLE  = 4'b0001;
    localparam logic [N_STATES-1:0] OH_REQ   = 4'b0010;
    localparam logic [N_STATES-1:0] OH_GRANT = 4'b0100;
    localparam logic [N_STATES-1:0] OH_DONE  = 4'b1000;

    logic [N_STATES-1:0] state_q, state_d;

    always_comb begin
        state_d = state_q;
        case (1'b1)
            state_q[0]: state_d = req ? OH_REQ : OH_IDLE;
            state_q[1]: state_d = OH_GRANT;
            state_q[2]: state_d = ack ? OH_DONE : OH_GRANT;
            state_q[3]: state_d = OH_IDLE;
            default:    state_d = OH_IDLE;
        endcase
    end

    always_ff @(posedge clk or negedge rst_n) begin
        if (!rst_n) state_q <= OH_IDLE;   // @sync:clk
        else        state_q <= state_d;   // @sync:clk
    end

    assign grant = state_q[2];
endmodule

// ---------------------------------------------------------------------------
// A grey-coded FSM, with the encoding table as a function.
// ---------------------------------------------------------------------------
module pt_fsm_gray (
    input  logic       clk,     // @clock
    input  logic       rst_n,   // @reset
    input  logic       step,
    output logic [2:0] gray_o
);
    localparam logic [2:0] G0 = 3'b000;
    localparam logic [2:0] G1 = 3'b001;
    localparam logic [2:0] G2 = 3'b011;
    localparam logic [2:0] G3 = 3'b010;
    localparam logic [2:0] G4 = 3'b110;
    localparam logic [2:0] G5 = 3'b111;

    logic [2:0] gray_q;

    function automatic logic [2:0] gray_next(input logic [2:0] g);
        case (g)
            G0: gray_next = G1;
            G1: gray_next = G2;
            G2: gray_next = G3;
            G3: gray_next = G4;
            G4: gray_next = G5;
            default: gray_next = G0;
        endcase
    endfunction

    always_ff @(posedge clk or negedge rst_n) begin
        if (!rst_n)      gray_q <= G0;                 // @sync:clk
        else if (step)   gray_q <= gray_next(gray_q);  // @sync:clk
    end

    assign gray_o = gray_q;
endmodule

// ---------------------------------------------------------------------------
// An FSM with a counter inside: two sequential processes in one block.
// ---------------------------------------------------------------------------
module pt_fsm_counter (
    input  logic       clk,     // @clock
    input  logic       rst_n,   // @reset
    input  logic       start,
    input  logic [7:0] limit,
    output logic       expired
);
    logic [7:0] count_q;
    logic       running_q;

    always_ff @(posedge clk or negedge rst_n) begin
        if (!rst_n) begin
            count_q   <= 8'd0;      // @sync:clk
            running_q <= 1'b0;      // @sync:clk
        end else begin
            if (start) begin
                count_q   <= 8'd0;  // @sync:clk
                running_q <= 1'b1;  // @sync:clk
            end else if (running_q) begin
                if (count_q >= limit) begin
                    running_q <= 1'b0;          // @sync:clk
                end else begin
                    count_q <= count_q + 8'd1;  // @sync:clk
                end
            end
        end
    end

    assign expired = running_q && (count_q >= limit);
endmodule

// ---------------------------------------------------------------------------
// An FSM driven by a task: the state transition is written in a task body.
// ---------------------------------------------------------------------------
module pt_fsm_task (
    input  logic       clk,     // @clock
    input  logic       rst_n,   // @reset
    input  logic       go,
    output logic [1:0] phase_o
);
    localparam logic [1:0] P_A = 2'd0;
    localparam logic [1:0] P_B = 2'd1;
    localparam logic [1:0] P_C = 2'd2;

    logic [1:0] phase_q;

    task automatic advance();
        case (phase_q)
            P_A: phase_q <= P_B;
            P_B: phase_q <= P_C;
            default: phase_q <= P_A;
        endcase
    endtask

    always_ff @(posedge clk or negedge rst_n) begin
        if (!rst_n) begin
            phase_q <= P_A;         // @sync:clk
        end else if (go) begin
            advance();
        end
    end

    assign phase_o = phase_q;
endmodule

// ---------------------------------------------------------------------------
// An FSM with an invalid-state detector, so there is a warning path.
// ---------------------------------------------------------------------------
module pt_fsm_guard (
    input  logic       clk,     // @clock
    input  logic       rst_n,   // @reset
    input  logic       enable,
    output logic       locked,
    output logic       illegal_o
);
    typedef enum logic [1:0] {
        LK_FREE   = 2'd0,
        LK_TRY    = 2'd1,
        LK_LOCKED = 2'd2
    } lock_e;

    lock_e lock_q;
    logic  illegal;

    always_ff @(posedge clk or negedge rst_n) begin
        if (!rst_n) begin
            lock_q <= LK_FREE;      // @sync:clk
        end else begin
            case (lock_q)
                LK_FREE:   if (enable) lock_q <= LK_TRY;      // @sync:clk
                LK_TRY:    lock_q <= LK_LOCKED;               // @sync:clk
                LK_LOCKED: if (!enable) lock_q <= LK_FREE;    // @sync:clk
                default:   lock_q <= LK_FREE;                 // @sync:clk
            endcase
        end
    end

    // 2'd3 is not a legal state, so this is the detector.
    assign illegal   = (lock_q == 2'd3);
    assign locked    = (lock_q == LK_LOCKED);
    assign illegal_o = illegal;
endmodule
