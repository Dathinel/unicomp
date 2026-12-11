// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

// Arnés del oráculo rp2040js (MIT, solo pruebas): corre en rp2040js la misma flash que el RP2040 propio y saca, en JSON, los cambios
// de los pines pedidos y lo que sale por el USB CDC y las UART. Uso: node oraculo.mjs config.json
//
// La bootrom: rp2040js necesita una y la oficial no está (ni se baja). La prueba le pasa la de Unicomp (Rp2040Rom.Build(): cabecera,
// tablas de funciones y de datos, 'SF'/'SD') con cada trozo de 0x100 + 2·n cambiado por «BKPT #n»; aquí onBreak atiende cada trozo
// como Rp2040Rom.Call en C# y vuelve por LR. Así las funciones de la ROM son nuestras en los dos lados y el oráculo no las comprueba;
// lo demás (CPU, PIO, GPIO, temporizador, USB, UART, relojes) es de rp2040js. Una función sin portar detiene la corrida con su nombre.
//
// Tres arreglos del arnés a rp2040js, los tres por la hoja del RP2040:
// - El PIO de rp2040js avanza a tandas de 1000 pasos con setTimeout, sin mirar el tiempo simulado. Aquí run() no hace nada y el bucle
//   da un paso a cada máquina activa por ciclo de clk_sys (§3.4.1: una instrucción por ciclo; §3.5.5: con CLKDIV 1, cada ciclo).
// - rp2040js da paso a las cuatro máquinas aunque estén paradas; aquí solo a las de CTRL.SM_ENABLE (§3.7, CTRL: parada, no ejecuta).
// - rp2040js arranca con clk_sys a 125 MHz hasta que el programa toca CLOCKS; tras el reinicio clk_sys sale de clk_ref, que sale del
//   ROSC (§2.15 y §2.17: ~6,5 MHz, el valor que usan los dos emuladores): aquí empieza en mcu.roscFreq.
// Lo que rp2040js no modela y el oráculo no puede ver: el retardo [n] de las instrucciones del PIO y su divisor de reloj (los cuenta
// pero no espera; el parpadeo por PIO no usa ninguno), la XIP (cada lectura de flash cuesta un ciclo, sin caché ni QSPI: el arranque a
// ROSC desde la flash le sale ~18 ms más corto) y XIP_CTRL / IO_QSPI (avisos). Y en el USB marca un IN como hecho (BUFF_STATUS) al
// armarlo, antes de que el anfitrión lo lea (§4.1.2.5: el controlador lo completa al terminar la transacción).
import { readFileSync } from 'node:fs';
import { pathToFileURL } from 'node:url';
import { join } from 'node:path';

const cfg = JSON.parse(readFileSync(process.argv[2], 'utf8'));
const { RP2040, USBCDC } = await import(pathToFileURL(join(cfg.rp2040js, 'dist', 'esm', 'index.js')).href);

const out = { pins: [], serial: [], uart: [[], []], usbConnectedNs: null, romCalls: {}, warnings: [], endNs: 0, error: null };
const mcu = new RP2040();
mcu.logger = {
  debug() {}, info() {},
  warn(c, m) { if (out.warnings.length < 50) out.warnings.push(`[${c}] ${m}`); },
  error(c, m) { throw new Error(`[${c}] ${m}`); },
};
const rom = readFileSync(cfg.rom);
mcu.loadBootrom(new Uint32Array(rom.buffer, rom.byteOffset, rom.length / 4)); // reset() borra la flash: va antes que ella
mcu.flash.set(readFileSync(cfg.flash));
const core = mcu.core;
// Lo que hace Rp2040Chip.Reset (§2.8.1): el boot2 de los primeros 256 B a 0x20041F00, llamado con LR = 0 y la pila en SRAM4.
mcu.sram.set(mcu.flash.subarray(0, 256), 0x41f00);
core.SP = 0x20041000;
core.LR = 0;
core.PC = 0x20041f00;

const clock = mcu.clock;
mcu.clkSys = mcu.roscFreq;
mcu.ppb.systickTimer.frequency = mcu.clkSys;
for (const pio of mcu.pio) pio.run = () => {};
let pinClock = null; // el instante de un paso del PIO (si no, el del reloj)
for (const g of cfg.pins) mcu.gpio[g].addListener((v) => { if (v <= 1) out.pins.push([pinClock ?? clock.nanos, g, v]); });
mcu.uart[0].onByte = (b) => out.uart[0].push(b);
mcu.uart[1].onByte = (b) => out.uart[1].push(b);
const cdc = new USBCDC(mcu.usbCtrl);
cdc.onDeviceConnected = () => { out.usbConnectedNs ??= clock.nanos; };
cdc.onSerialData = (buf) => out.serial.push(...buf);

// ── La ROM (port de Rp2040Rom.Call) ─────────────────────────────────────────────────────────────────────────────────────
const names = { 0: 'lookup', 1: 'vector', 2: 'popcount', 3: 'reverse', 4: 'clz', 5: 'ctz', 6: 'memset', 7: 'memset4', 8: 'memcpy', 9: 'memcpy44',
  10: 'reset_usb_boot', 11: 'connect_internal_flash', 12: 'flash_exit_xip', 13: 'flash_range_erase', 14: 'flash_range_program',
  15: 'flash_flush_cache', 16: 'flash_enter_cmd_xip', 17: 'debug_trampoline', 18: 'debug_trampoline_end', 19: 'wait_for_vector' };
const r = core.registers;
const rom8 = new Uint8Array(rom.buffer, rom.byteOffset, rom.length);
const rom16 = (a) => rom8[a] | (rom8[a + 1] << 8);
const cyclesFor = (seconds) => Math.min(0x7fffffff, Math.floor(seconds * mcu.clkSys));
let romCycles = 0;

function romCall(id) {
  switch (id) {
    case 0: { // rom_table_lookup(table, code)
      const table = r[0], code = r[1] & 0xffff;
      r[0] = 0;
      for (let a = table; a < rom8.length; a += 4) {
        const k = rom16(a);
        if (k === 0) break;
        if (k === code) { r[0] = rom16(a + 2); break; }
      }
      return 30;
    }
    case 2: { let v = r[0], c = 0; while (v) { v &= v - 1; c++; } r[0] = c; return 10; }
    case 3: { let v = r[0], o = 0; for (let i = 0; i < 32; i++) { o = (o << 1) | (v & 1); v >>>= 1; } r[0] = o >>> 0; return 10; }
    case 4: r[0] = Math.clz32(r[0]); return 10;
    case 5: r[0] = r[0] === 0 ? 32 : 31 - Math.clz32(r[0] & -r[0]); return 10;
    case 6: case 7: { const p = r[0], v = r[1] & 0xff, n = r[2]; for (let i = 0; i < n; i++) mcu.writeUint8(p + i, v); return 10 + Math.floor(n / 4); }
    case 8: case 9: { const d = r[0], s = r[1], n = r[2]; for (let i = 0; i < n; i++) mcu.writeUint8(d + i, mcu.readUint8(s + i)); return 10 + Math.floor(n / 2); }
    case 11: case 12: case 15: case 16: return 50;
    case 13: { // flash_range_erase(addr, count, block, cmd): bloques de 64 KiB alineados si caben, si no sectores de 4 KiB
      const addr = r[0], count = r[1], block = r[2];
      let seconds = 0;
      for (let a = addr; a < addr + count && a < mcu.flash.length;) {
        const big = block >= 0x10000 && a % 0x10000 === 0 && addr + count - a >= 0x10000;
        const size = big ? 0x10000 : 0x1000;
        mcu.flash.fill(0xff, a, Math.min(a + size, mcu.flash.length));
        seconds += big ? 0.150 : 0.045;
        a += size;
      }
      return cyclesFor(seconds) + 100;
    }
    case 14: { // flash_range_program(addr, data, count)
      const addr = r[0], data = r[1], count = r[2];
      for (let i = 0; i < count && addr + i < mcu.flash.length; i++) mcu.flash[addr + i] &= mcu.readUint8(data + i);
      return cyclesFor(0.0004 * Math.ceil(count / 256)) + 100;
    }
  }
  // shortcut: sin coma flotante ('SF'/'SD'), reset_usb_boot ni núcleo 1 (los tres programas no los llaman); portarlos de Rp2040Rom.cs si otro programa los pide.
  return null;
}

mcu.onBreak = (id) => {
  const pc = (core.PC - 2) >>> 0;
  const name = names[id] ?? (id >= 64 ? `double[${id - 64}]` : id >= 32 ? `float[${id - 32}]` : `#${id}`);
  if (pc !== 0x100 + 2 * id) throw new Error(`BKPT #${id} fuera de la ROM, en 0x${pc.toString(16)}`);
  const cycles = romCall(id);
  if (cycles === null) throw new Error(`la ROM del arnés no tiene ${name} (llamada desde LR=0x${core.LR.toString(16)}): pórtala de Rp2040Rom.cs`);
  out.romCalls[name] = (out.romCalls[name] ?? 0) + 1;
  romCycles += cycles;
  core.PC = core.LR & ~1;
};

// ── El bucle: CPU, PIO por ciclo de clk_sys y las alarmas del reloj ─────────────────────────────────────────────────────
const machines = mcu.pio.flatMap((p) => p.machines);
let pioCycles = 0; // los ciclos de clk_sys que el PIO debe aún (con decimales: el reloj de rp2040js va en ns)
function stepPio(ns) {
  const active = machines.filter((m) => m.enabled);
  if (active.length === 0) return;
  pioCycles += ns * mcu.clkSys / 1e9;
  const steps = Math.floor(pioCycles + 1e-6);
  pioCycles -= steps;
  const t0 = clock.nanos, cycleNs = 1e9 / mcu.clkSys;
  for (let c = 0; c < steps; c++) {
    pinClock = t0 + c * cycleNs; // cada paso con su instante, no el del principio del tramo
    for (const m of active) m.step();
    for (const p of mcu.pio) p.checkChangedPins();
  }
  pinClock = null;
}
function runUntil(ns) {
  while (clock.nanos < ns) {
    if (core.waiting) {
      // Dormido: hasta la próxima alarma (o hasta ns); con el PIO en marcha, de 1 µs en 1 µs para que avance con su reloj.
      const next = clock.nanosToNextAlarm;
      let dt = Math.min(next > 0 ? next : ns - clock.nanos, ns - clock.nanos);
      if (machines.some((m) => m.enabled)) dt = Math.min(dt, 1000);
      stepPio(dt);
      clock.tick(dt);
      continue;
    }
    romCycles = 0;
    const dt = (core.executeInstruction() + romCycles) * 1e9 / mcu.clkSys;
    stepPio(dt);
    clock.tick(dt);
  }
}

try {
  const end = cfg.seconds * 1e9;
  let t = 0;
  for (const step of cfg.script ?? []) {
    // Como Rp2040MicroPythonTests: el CDC abierto (de 10 en 10 ms, hasta 3 s), y cada envío esperando su respuesta hasta 3 s.
    while (out.usbConnectedNs === null && t < 3e9) runUntil(t += 1e7);
    const start = out.serial.length;
    for (const b of Buffer.from(step.send, 'utf8')) cdc.sendSerialByte(b);
    for (let i = 0; i < 300; i++) {
      runUntil(t += 1e7);
      if (Buffer.from(out.serial.slice(start)).toString('utf8').includes(step.until)) break;
    }
  }
  runUntil(Math.max(t, end));
} catch (e) {
  out.error = `${e.message} (PC=0x${core.PC.toString(16)}, t=${(clock.nanos / 1e6).toFixed(3)} ms)`;
}
out.endNs = clock.nanos;
out.clkSys = mcu.clkSys;
out.serial = Buffer.from(out.serial).toString('utf8');
out.uart = out.uart.map((u) => Buffer.from(u).toString('utf8'));
process.stdout.write(JSON.stringify(out) + '\n');
