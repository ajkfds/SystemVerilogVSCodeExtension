// Parse-test sample: peripherals.
//
// Serial protocols, timers and the small glue blocks a real design is full of:
// CDC synchronisers, edge detectors, debouncers, arbiters, encoders. These add
// bit-slicing, counters with terminal counts and multi-clock domains - the
// shapes that make Connection Check and the sync annotations meaningful.
//
// See SampleRtl/README.md.

`timescale 1ns / 1ps

// ---------------------------------------------------------------------------
// A reset synchroniser: asynchronous assert, synchronous release. Two flops on
// one clock, which is the canonical CDC block.
// ---------------------------------------------------------------------------
module pt_reset_sync (
    input  logic clk,       // @clock
    input  logic rst_async_n,   // @reset
    output logic rst_sync_n
);
    logic [1:0] sync_q;

    always_ff @(posedge clk or negedge rst_async_n) begin
        if (!rst_async_n) begin
            sync_q <= 2'b00;        // @sync:clk
        end else begin
            sync_q <= {sync_q[0], 1'b1};   // @sync:clk
        end
    end

    assign rst_sync_n = sync_q[1];
endmodule

// ---------------------------------------------------------------------------
// A two-flop synchroniser for a single-bit level.
// ---------------------------------------------------------------------------
module pt_sync_bit (
    input  logic clk,       // @clock
    input  logic rst_n,     // @reset
    input  logic async_i,
    output logic sync_o
);
    logic [1:0] sync_q;

    always_ff @(posedge clk or negedge rst_n) begin
        if (!rst_n) sync_q <= 2'b00;                  // @sync:clk
        else        sync_q <= {sync_q[0], async_i};   // @sync:clk
    end

    assign sync_o = sync_q[1];
endmodule

// ---------------------------------------------------------------------------
// A rising / falling edge detector.
// ---------------------------------------------------------------------------
module pt_edge_detect (
    input  logic clk,       // @clock
    input  logic rst_n,     // @reset
    input  logic level_i,
    output logic rise_o,
    output logic fall_o
);
    logic level_q;

    always_ff @(posedge clk or negedge rst_n) begin
        if (!rst_n) level_q <= 1'b0;    // @sync:clk
        else        level_q <= level_i; // @sync:clk
    end

    assign rise_o = level_i & ~level_q;
    assign fall_o = ~level_i & level_q;
endmodule

// ---------------------------------------------------------------------------
// A debouncer: a counter that must see the input stable for N cycles.
// ---------------------------------------------------------------------------
module pt_debounce #(
    parameter int N = 1024
) (
    input  logic clk,       // @clock
    input  logic rst_n,     // @reset
    input  logic noisy_i,
    output logic clean_o
);
    localparam int CW = 16;

    logic [CW-1:0] count_q;
    logic          clean_q;

    always_ff @(posedge clk or negedge rst_n) begin
        if (!rst_n) begin
            count_q <= '0;          // @sync:clk
            clean_q <= 1'b0;        // @sync:clk
        end else if (noisy_i != clean_q) begin
            if (count_q == N[CW-1:0] - 1'b1) begin
                count_q <= '0;          // @sync:clk
                clean_q <= noisy_i;     // @sync:clk
            end else begin
                count_q <= count_q + 1'b1;  // @sync:clk
            end
        end else begin
            count_q <= '0;              // @sync:clk
        end
    end

    assign clean_o = clean_q;
endmodule

// ---------------------------------------------------------------------------
// A clock divider with a 50% duty cycle for even divisors.
// ---------------------------------------------------------------------------
module pt_clk_div #(
    parameter int DIV = 4
) (
    input  logic clk,       // @clock
    input  logic rst_n,     // @reset
    input  logic en,
    output logic clk_out
);
    localparam int CW = 8;

    logic [CW-1:0] count_q;
    logic          out_q;

    always_ff @(posedge clk or negedge rst_n) begin
        if (!rst_n) begin
            count_q <= '0;      // @sync:clk
            out_q   <= 1'b0;    // @sync:clk
        end else if (en) begin
            if (count_q == (DIV/2) - 1) begin
                count_q <= '0;      // @sync:clk
                out_q   <= ~out_q;  // @sync:clk
            end else begin
                count_q <= count_q + 1'b1;  // @sync:clk
            end
        end
    end

    assign clk_out = out_q;
endmodule

// ---------------------------------------------------------------------------
// A UART transmitter: a baud counter, a bit counter and a shift register. Three
// always blocks, which is a realistic FSM/register mix.
// ---------------------------------------------------------------------------
module pt_uart_tx #(
    parameter int CLK_PER_BIT = 16,
    parameter int CW          = 16
) (
    input  logic       clk,     // @clock
    input  logic       rst_n,   // @reset
    input  logic       start,
    input  logic [7:0] data,
    output logic       tx,
    output logic       busy
);
    typedef enum logic [1:0] {
        TX_IDLE  = 2'd0,
        TX_START = 2'd1,
        TX_DATA  = 2'd2,
        TX_STOP  = 2'd3
    } tx_state_e;

    tx_state_e     state_q;
    logic [CW-1:0] baud_q;
    logic [2:0]    bit_q;
    logic [7:0]    shift_q;

    always_ff @(posedge clk or negedge rst_n) begin
        if (!rst_n) begin
            state_q <= TX_IDLE;     // @sync:clk
            baud_q  <= '0;          // @sync:clk
            bit_q   <= '0;          // @sync:clk
            shift_q <= '0;          // @sync:clk
        end else begin
            case (state_q)
                TX_IDLE: begin
                    if (start) begin
                        state_q <= TX_START;                // @sync:clk
                        shift_q <= data;                    // @sync:clk
                        baud_q  <= '0;                      // @sync:clk
                    end
                end
                TX_START: begin
                    if (baud_q == CLK_PER_BIT[CW-1:0] - 1'b1) begin
                        baud_q  <= '0;                      // @sync:clk
                        state_q <= TX_DATA;                 // @sync:clk
                        bit_q   <= '0;                      // @sync:clk
                    end else begin
                        baud_q <= baud_q + 1'b1;            // @sync:clk
                    end
                end
                TX_DATA: begin
                    if (baud_q == CLK_PER_BIT[CW-1:0] - 1'b1) begin
                        baud_q  <= '0;                      // @sync:clk
                        shift_q <= {1'b0, shift_q[7:1]};    // @sync:clk
                        if (bit_q == 3'd7) begin
                            state_q <= TX_STOP;             // @sync:clk
                        end else begin
                            bit_q <= bit_q + 1'b1;          // @sync:clk
                        end
                    end else begin
                        baud_q <= baud_q + 1'b1;            // @sync:clk
                    end
                end
                default: begin
                    if (baud_q == CLK_PER_BIT[CW-1:0] - 1'b1) begin
                        baud_q  <= '0;                      // @sync:clk
                        state_q <= TX_IDLE;                 // @sync:clk
                    end else begin
                        baud_q <= baud_q + 1'b1;            // @sync:clk
                    end
                end
            endcase
        end
    end

    assign tx   = (state_q == TX_IDLE)    ? 1'b1 :
                  (state_q == TX_START)   ? 1'b0 :
                  (state_q == TX_DATA)    ? shift_q[0] : 1'b1;
    assign busy = (state_q != TX_IDLE);
endmodule

// ---------------------------------------------------------------------------
// A UART receiver: mid-bit sampling, with the same baud counter shape.
// ---------------------------------------------------------------------------
module pt_uart_rx #(
    parameter int CLK_PER_BIT = 16,
    parameter int CW          = 16
) (
    input  logic       clk,     // @clock
    input  logic       rst_n,   // @reset
    input  logic       rx,
    output logic [7:0] data,
    output logic       valid
);
    typedef enum logic [1:0] {
        RX_IDLE  = 2'd0,
        RX_START = 2'd1,
        RX_DATA  = 2'd2,
        RX_STOP  = 2'd3
    } rx_state_e;

    rx_state_e     state_q;
    logic [CW-1:0] baud_q;
    logic [2:0]    bit_q;
    logic [7:0]    shift_q;
    logic          valid_q;

    always_ff @(posedge clk or negedge rst_n) begin
        if (!rst_n) begin
            state_q <= RX_IDLE;     // @sync:clk
            baud_q  <= '0;          // @sync:clk
            bit_q   <= '0;          // @sync:clk
            shift_q <= '0;          // @sync:clk
            valid_q <= 1'b0;        // @sync:clk
        end else begin
            valid_q <= 1'b0;
            case (state_q)
                RX_IDLE: if (!rx) begin
                    state_q <= RX_START;            // @sync:clk
                    baud_q  <= '0;                  // @sync:clk
                end
                RX_START: if (baud_q == (CLK_PER_BIT/2)) begin
                    state_q <= RX_DATA;             // @sync:clk
                    baud_q  <= '0;                  // @sync:clk
                    bit_q   <= '0;                  // @sync:clk
                end else begin
                    baud_q <= baud_q + 1'b1;        // @sync:clk
                end
                RX_DATA: if (baud_q == CLK_PER_BIT[CW-1:0] - 1'b1) begin
                    baud_q  <= '0;                  // @sync:clk
                    shift_q <= {rx, shift_q[7:1]};  // @sync:clk
                    if (bit_q == 3'd7) begin
                        state_q <= RX_STOP;         // @sync:clk
                    end else begin
                        bit_q <= bit_q + 1'b1;      // @sync:clk
                    end
                end else begin
                    baud_q <= baud_q + 1'b1;        // @sync:clk
                end
                default: begin
                    state_q <= RX_IDLE;             // @sync:clk
                    valid_q <= 1'b1;                // @sync:clk
                end
            endcase
        end
    end

    assign data  = shift_q;
    assign valid = valid_q;
endmodule

// ---------------------------------------------------------------------------
// A SPI master: a shift register plus a clock phase counter.
// ---------------------------------------------------------------------------
module pt_spi_master #(
    parameter int W        = 8,
    parameter int CLK_DIV  = 4
) (
    input  logic         clk,     // @clock
    input  logic         rst_n,   // @reset
    input  logic         start,
    input  logic [W-1:0] mosi_data,
    input  logic         miso,
    output logic         sclk,
    output logic         mosi,
    output logic [W-1:0] miso_data,
    output logic         busy
);
    localparam int CW = 8;

    logic [CW-1:0] div_q;
    logic [3:0]    bit_q;
    logic [W-1:0]  tx_q;
    logic [W-1:0]  rx_q;
    logic          sclk_q;
    logic          active_q;

    always_ff @(posedge clk or negedge rst_n) begin
        if (!rst_n) begin
            div_q    <= '0;         // @sync:clk
            bit_q    <= '0;         // @sync:clk
            tx_q     <= '0;         // @sync:clk
            rx_q     <= '0;         // @sync:clk
            sclk_q   <= 1'b0;       // @sync:clk
            active_q <= 1'b0;       // @sync:clk
        end else if (start && !active_q) begin
            tx_q     <= mosi_data;  // @sync:clk
            bit_q    <= '0;         // @sync:clk
            div_q    <= '0;         // @sync:clk
            active_q <= 1'b1;       // @sync:clk
        end else if (active_q) begin
            if (div_q == CLK_DIV[CW-1:0] - 1'b1) begin
                div_q  <= '0;               // @sync:clk
                sclk_q <= ~sclk_q;          // @sync:clk
                if (sclk_q) begin
                    rx_q  <= {rx_q[W-2:0], miso};       // @sync:clk
                    tx_q  <= {tx_q[W-2:0], 1'b0};       // @sync:clk
                    if (bit_q == W[3:0] - 1'b1) begin
                        active_q <= 1'b0;               // @sync:clk
                    end else begin
                        bit_q <= bit_q + 1'b1;          // @sync:clk
                    end
                end
            end else begin
                div_q <= div_q + 1'b1;      // @sync:clk
            end
        end
    end

    assign sclk      = sclk_q;
    assign mosi      = tx_q[W-1];
    assign miso_data = rx_q;
    assign busy      = active_q;
endmodule

// ---------------------------------------------------------------------------
// A 32-bit timer with a compare interrupt.
// ---------------------------------------------------------------------------
module pt_timer #(
    parameter int W = 32
) (
    input  logic         clk,     // @clock
    input  logic         rst_n,   // @reset
    input  logic         en,
    input  logic         clear,
    input  logic [W-1:0] compare,
    output logic [W-1:0] value,
    output logic         match
);
    logic [W-1:0] count_q;

    always_ff @(posedge clk or negedge rst_n) begin
        if (!rst_n)        count_q <= '0;               // @sync:clk
        else if (clear)    count_q <= '0;               // @sync:clk
        else if (en)       count_q <= count_q + 1'b1;   // @sync:clk
    end

    assign value = count_q;
    assign match = (count_q == compare);
endmodule

// ---------------------------------------------------------------------------
// A PWM generator: a free-running counter and a duty comparison.
// ---------------------------------------------------------------------------
module pt_pwm #(
    parameter int W = 8
) (
    input  logic         clk,     // @clock
    input  logic         rst_n,   // @reset
    input  logic [W-1:0] duty,
    output logic         pwm
);
    logic [W-1:0] count_q;

    always_ff @(posedge clk or negedge rst_n) begin
        if (!rst_n) count_q <= '0;                      // @sync:clk
        else        count_q <= count_q + 1'b1;          // @sync:clk
    end

    assign pwm = (count_q < duty);
endmodule

// ---------------------------------------------------------------------------
// A CRC-8 (polynomial 0x07) over a byte stream, one byte per `valid`.
// ---------------------------------------------------------------------------
module pt_crc8 (
    input  logic       clk,     // @clock
    input  logic       rst_n,   // @reset
    input  logic       valid,
    input  logic [7:0] data,
    output logic [7:0] crc
);
    logic [7:0] crc_q;

    function automatic logic [7:0] crc8_next(
        input logic [7:0] c,
        input logic [7:0] d
    );
        logic [7:0] x;
        int i;
        x = c ^ d;
        for (i = 0; i < 8; i = i + 1) begin
            x = x[7] ? ((x << 1) ^ 8'h07) : (x << 1);
        end
        return x;
    endfunction

    always_ff @(posedge clk or negedge rst_n) begin
        if (!rst_n)     crc_q <= 8'hFF;                     // @sync:clk
        else if (valid) crc_q <= crc8_next(crc_q, data);    // @sync:clk
    end

    assign crc = crc_q;
endmodule

// ---------------------------------------------------------------------------
// A parity generator / checker.
// ---------------------------------------------------------------------------
module pt_parity #(
    parameter int W = 8
) (
    input  logic [W-1:0] data,
    output logic         even_parity,
    output logic         odd_parity
);
    assign even_parity = ^data;
    assign odd_parity  = ~(^data);
endmodule

// ---------------------------------------------------------------------------
// A priority encoder: the classic `casez` shape.
// ---------------------------------------------------------------------------
module pt_prio_enc #(
    parameter int W = 8,
    parameter int OW = 3
) (
    input  logic [W-1:0]  req,
    output logic [OW-1:0] idx,
    output logic          valid
);
    always_comb begin
        idx   = '0;
        valid = 1'b1;
        casez (req)
            8'b1???????: idx = 3'd7;
            8'b01??????: idx = 3'd6;
            8'b001?????: idx = 3'd5;
            8'b0001????: idx = 3'd4;
            8'b00001???: idx = 3'd3;
            8'b000001??: idx = 3'd2;
            8'b0000001?: idx = 3'd1;
            8'b00000001: idx = 3'd0;
            default: begin
                idx   = '0;
                valid = 1'b0;
            end
        endcase
    end
endmodule

// ---------------------------------------------------------------------------
// A round-robin arbiter with a rotating priority mask.
// ---------------------------------------------------------------------------
module pt_arbiter #(
    parameter int N = 4
) (
    input  logic           clk,     // @clock
    input  logic           rst_n,   // @reset
    input  logic [N-1:0]   req,
    output logic [N-1:0]   grant
);
    logic [N-1:0] last_q;

    always_ff @(posedge clk or negedge rst_n) begin
        if (!rst_n)   last_q <= '0;             // @sync:clk
        else if (|grant) last_q <= grant;       // @sync:clk
    end

    always_comb begin
        grant = '0;
        for (int i = 0; i < N; i++) begin
            // Rotate by one from the last grant so a starved request wins.
            int unsigned j;
            j = (i + last_q) % N;
            if (req[j] && (grant == '0)) begin
                grant[j] = 1'b1;
            end
        end
    end
endmodule

// ---------------------------------------------------------------------------
// A one-hot to binary encoder (the inverse of the decoder below).
// ---------------------------------------------------------------------------
module pt_onehot_to_bin #(
    parameter int N  = 8,
    parameter int OW = 3
) (
    input  logic [N-1:0]  onehot,
    output logic [OW-1:0] bin,
    output logic          valid
);
    always_comb begin
        bin   = '0;
        valid = 1'b0;
        for (int i = 0; i < N; i++) begin
            if (onehot[i]) begin
                bin   = OW'(i);
                valid = 1'b1;
            end
        end
    end
endmodule

// ---------------------------------------------------------------------------
// A binary to one-hot decoder.
// ---------------------------------------------------------------------------
module pt_bin_to_onehot #(
    parameter int N  = 8,
    parameter int IW = 3
) (
    input  logic [IW-1:0] bin,
    output logic [N-1:0]  onehot
);
    assign onehot = N'(1) << bin;
endmodule

// ---------------------------------------------------------------------------
// A grey-code converter pair: two tiny blocks that a design usually keeps
// together.
// ---------------------------------------------------------------------------
module pt_bin_to_gray #(
    parameter int W = 8
) (
    input  logic [W-1:0] bin,
    output logic [W-1:0] gray
);
    assign gray = bin ^ (bin >> 1);
endmodule

module pt_gray_to_bin #(
    parameter int W = 8
) (
    input  logic [W-1:0] gray,
    output logic [W-1:0] bin
);
    always_comb begin
        bin[W-1] = gray[W-1];
        for (int i = W-2; i >= 0; i--) begin
            bin[i] = bin[i+1] ^ gray[i];
        end
    end
endmodule

// ---------------------------------------------------------------------------
// A simple interrupt controller: OR the masked sources, latch the cause.
// ---------------------------------------------------------------------------
module pt_irq_ctrl #(
    parameter int N = 8
) (
    input  logic         clk,     // @clock
    input  logic         rst_n,   // @reset
    input  logic [N-1:0] src,
    input  logic [N-1:0] mask,
    input  logic         ack,
    output logic [N-1:0] pending,
    output logic         irq
);
    logic [N-1:0] pending_q;

    always_ff @(posedge clk or negedge rst_n) begin
        if (!rst_n) begin
            pending_q <= '0;                    // @sync:clk
        end else if (ack) begin
            pending_q <= pending_q & ~src;      // @sync:clk
        end else begin
            pending_q <= pending_q | src;       // @sync:clk
        end
    end

    assign pending = pending_q;
    assign irq     = |(pending_q & mask);
endmodule
