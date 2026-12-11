// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

// Parpadeo por PIO en la Pico (F10): el programa blink.pio de los ejemplos del pico-sdk, ensamblado a mano, hace parpadear el LED de
// la placa (GP25) a 2 Hz sin el procesador, que solo le da el retardo por la FIFO y se queda dormido en delay().
#include <hardware/pio.h>
#include <hardware/clocks.h>

// pull block; out y, 32; .wrap_target; mov x, y; set pins, 1; lp1: jmp x-- lp1; mov x, y; set pins, 0; lp2: jmp x-- lp2; .wrap
static const uint16_t blink_program_instructions[] = { 0x80a0, 0x6040, 0xa022, 0xe001, 0x0044, 0xa022, 0xe000, 0x0047 };
static const struct pio_program blink_program = { .instructions = blink_program_instructions, .length = 8, .origin = -1 };

void setup() {
  PIO pio = pio0;
  uint offset = pio_add_program(pio, &blink_program);
  uint sm = pio_claim_unused_sm(pio, true);
  pio_gpio_init(pio, LED_BUILTIN);
  pio_sm_set_consecutive_pindirs(pio, sm, LED_BUILTIN, 1, true);
  pio_sm_config c = pio_get_default_sm_config();
  sm_config_set_wrap(&c, offset + 2, offset + 7);
  sm_config_set_set_pins(&c, LED_BUILTIN, 1);
  pio_sm_init(pio, sm, offset, &c);
  pio_sm_set_enabled(pio, sm, true);
  // Cada mitad del periodo son y + 3 ciclos: y = clk_sys / (2·frecuencia) − 3.
  pio->txf[sm] = (clock_get_hz(clk_sys) / (2 * 2)) - 3;
}

void loop() {
  delay(1000);
}
