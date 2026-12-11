// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

/* Prueba del dispositivo ESP32 real; dobles solo para FIFO, reloj, bus y objetos de QEMU. */
#include <assert.h>
#include <stdbool.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <stdarg.h>
typedef void Object;
typedef void ObjectClass;
typedef int ResetType;
typedef int SysBusDevice;
typedef int MemoryRegion;
typedef int qemu_irq;
typedef int I2CBus;
typedef uint64_t hwaddr;
typedef struct { uint8_t data[32]; unsigned used; } Fifo8;
static void fifo8_reset(Fifo8 *f) { f->used = 0; }
static unsigned fifo8_num_used(Fifo8 *f) { return f->used; }
static unsigned fifo8_num_free(Fifo8 *f) { return 32 - f->used; }
static uint8_t fifo8_pop(Fifo8 *f) { assert(f->used); uint8_t v = f->data[0]; memmove(f->data, f->data + 1, --f->used); return v; }
static void fifo8_push(Fifo8 *f, uint8_t b) { assert(f->used < 32); f->data[f->used++] = b; }
static void fifo8_create(Fifo8 *f, int size) { fifo8_reset(f); }
static uint8_t fifo8_peek(Fifo8 *f) { assert(f->used); return f->data[0]; }
typedef struct QEMUTimer { void (*cb)(void *); void *opaque; int64_t due; bool pending; } QEMUTimer;
static int64_t now;
#define QEMU_CLOCK_VIRTUAL 0
static int64_t qemu_clock_get_ns(int clock) { return now; }
static QEMUTimer *timer_new_ns(int clock, void (*cb)(void *), void *arg) { QEMUTimer *t = calloc(1, sizeof(*t)); t->cb = cb; t->opaque = arg; return t; }
static void timer_mod(QEMUTimer *t, int64_t at) { t->pending = true; t->due = at; }
static void timer_del(QEMUTimer *t) { if (t) t->pending = false; }
static void timer_free(QEMUTimer *t) { free(t); }
static void tick(QEMUTimer *t) { assert(t->pending); now = t->due; t->pending = false; t->cb(t->opaque); }
#define MIN(a,b) ((a) < (b) ? (a) : (b))
#define MAX(a,b) ((a) > (b) ? (a) : (b))
#define REG32(reg, addr) enum { A_##reg = addr }
#define FIELD(reg, name, shift, width) enum { R_##reg##_##name##_SHIFT = shift }; static const uint32_t R_##reg##_##name##_MASK = ((UINT32_C(1) << width) - 1) << shift
#define FIELD_EX32(v,reg,name) (((v) & R_##reg##_##name##_MASK) >> R_##reg##_##name##_SHIFT)
#define FIELD_DP32(v,reg,name,n) (((v) & ~R_##reg##_##name##_MASK) | ((uint32_t)(n) << R_##reg##_##name##_SHIFT))
#define OBJECT_CHECK(type,obj,name) ((type *)(obj))
#define SYS_BUS_DEVICE(o) ((SysBusDevice *)(o))
#define DEVICE(o) (o)
#define TYPE_SYS_BUS_DEVICE "sysbus"
#define DEVICE_LITTLE_ENDIAN 0
typedef struct { uint64_t (*read)(void *,hwaddr,unsigned); void (*write)(void *,hwaddr,uint64_t,unsigned); int endianness; } MemoryRegionOps;
typedef struct { struct { void (*hold)(Object *,ResetType); } phases; } ResettableClass;
#define RESETTABLE_CLASS(o) ((ResettableClass *)(o))
typedef struct { const char *name, *parent; size_t instance_size; void (*instance_init)(Object *); void (*instance_finalize)(Object *); void (*class_init)(ObjectClass *,void *); } TypeInfo;
static void type_register_static(const TypeInfo *t) { }
#define type_init(fn)
static void memory_region_init_io(MemoryRegion *m,Object *o,const MemoryRegionOps *ops,void *s,const char *name,int size) { }
static void sysbus_init_mmio(SysBusDevice *s,MemoryRegion *m) { }
static void sysbus_init_irq(SysBusDevice *s,qemu_irq *irq) { }
static I2CBus *i2c_init_bus(void *s,const char *name) { return NULL; }
static void qemu_set_irq(qemu_irq irq,int level) { }
static void error_report(const char *f, ...) { }
static bool stretch;
static bool address_stretch;
static bool u_i2c_stretch = true;
#define CALL_I2C 1
static int writes, reads, stops, ack_seen;
static uint32_t call(uint32_t kind,uint32_t a,uint32_t b) {
    switch ((a >> 16) & 255) {
    case 0: case 1: return address_stretch ? 2 : 0;
    case 3: stops++; return 0;
    case 5: if (stretch) return 2; writes++; return 0;
    case 6: if (stretch) return 256; reads++; ack_seen = b; return 0xA5;
    default: return 0;
    }
}
#include "bridge.c"
static int callback(uint8_t id,uint8_t addr,uint16_t event) { return cb_i2c(id,addr,event); }
int (*picsimlab_i2c_event)(uint8_t,uint8_t,uint16_t) = callback;
static int i2c_start_transfer(I2CBus *b,uint8_t a,uint8_t r) { return 0; }
static void i2c_end_transfer(I2CBus *b) { stops++; }
static int i2c_send(I2CBus *b,uint8_t v) { return callback(0,8,(v << 8) | 5); }
static uint8_t i2c_recv(I2CBus *b) { return callback(0,8,6); }
#include "device.h"
#include "device.c"

static uint32_t command(int op,int bytes) { return ((uint32_t)op << 11) | bytes; }
int main(void) {
    address_stretch = true;
    for (int ev = 0; ev <= 2; ev++) {
        if (cb_i2c(0,8,ev) != 2) {
            fprintf(stderr,"FALLO N1: el puente convierte la espera de direccion en NACK (evento %d)\n",ev); return 1;
        }
    }
    u_i2c_stretch = false; assert(cb_i2c(0,8,1) == 1); u_i2c_stretch = true;
    address_stretch = false;
    Esp32I2CState s = {0}; esp32_i2c_init((Object *)&s);
#ifdef SCL_PATCH
    qemu_unicomp_i2c_stretch();
#endif
    esp32_i2c_reset_hold((Object *)&s,0);
    fifo8_push(&s.tx_fifo,16); fifo8_push(&s.tx_fifo,0x42);
    s.cmd_reg[0] = command(I2C_OPCODE_WRITE,2); s.cmd_reg[1] = command(I2C_OPCODE_STOP,0);
    stretch = true;
    esp32_i2c_write(&s,A_I2C_CTR,0x30,4);
    if (fifo8_num_used(&s.tx_fifo) != 1 || (s.cmd_reg[0] >> 31) || s.int_raw_reg || writes) {
        fprintf(stderr,"FALLO: el maestro consumió el byte o terminó mientras SCL seguía bajo\n"); return 1;
    }
#ifdef SCL_PATCH
    // SLA+W y SLA+R con ACK_CHECK: la direccion queda en FIFO hasta que el AVR alcance su sello.
    for (int read = 0; read <= 1; read++) {
        esp32_i2c_reset_hold((Object *)&s,0);
        fifo8_push(&s.tx_fifo,16 | read);
        s.cmd_reg[0] = command(I2C_OPCODE_WRITE,1) | (1 << 8);
        s.cmd_reg[1] = command(I2C_OPCODE_STOP,0);
        address_stretch = true;
        esp32_i2c_write(&s,A_I2C_CTR,0x30,4);
        assert(s.tx_fifo.used == 1 && !s.int_raw_reg && !(s.cmd_reg[0] >> 31));
        tick(s.stretch_timer); assert(s.tx_fifo.used == 1 && !s.int_raw_reg);
        address_stretch = false; tick(s.stretch_timer);
        assert(s.tx_fifo.used == 0 && FIELD_EX32(s.int_raw_reg,I2C_INT_RAW,TRANS_COMPLETE));
    }
    esp32_i2c_reset_hold((Object *)&s,0);
    fifo8_push(&s.tx_fifo,16); fifo8_push(&s.tx_fifo,0x42);
    s.cmd_reg[0] = command(I2C_OPCODE_WRITE,2); s.cmd_reg[1] = command(I2C_OPCODE_STOP,0);
    esp32_i2c_write(&s,A_I2C_CTR,0x30,4);
    tick(s.stretch_timer); assert(writes == 0 && s.tx_fifo.used == 1);
    stretch = false; tick(s.stretch_timer);
    assert(writes == 1 && s.tx_fifo.used == 0 && !s.stretch_timer->pending);
    assert(FIELD_EX32(s.int_raw_reg,I2C_INT_RAW,TRANS_COMPLETE));
    esp32_i2c_reset_hold((Object *)&s,0);
    fifo8_push(&s.tx_fifo,17);
    s.cmd_reg[0] = command(I2C_OPCODE_WRITE,1);
    s.cmd_reg[1] = command(I2C_OPCODE_READ,1) | (1 << 10); // NACK final, transportado al esclavo.
    s.cmd_reg[2] = command(I2C_OPCODE_STOP,0);
    stretch = true; esp32_i2c_write(&s,A_I2C_CTR,0x30,4);
    assert(s.rx_fifo.used == 0 && reads == 0 && !(s.cmd_reg[1] >> 31));
    tick(s.stretch_timer); assert(s.rx_fifo.used == 0);
    stretch = false; tick(s.stretch_timer);
    assert(reads == 1 && ack_seen == 1 && fifo8_pop(&s.rx_fifo) == 0xA5);
    // Cancelación: reset impide que el temporizador reanude una transacción vieja.
    esp32_i2c_reset_hold((Object *)&s,0);
    fifo8_push(&s.tx_fifo,16); fifo8_push(&s.tx_fifo,1);
    s.cmd_reg[0] = command(I2C_OPCODE_WRITE,2);
    stretch = true; esp32_i2c_write(&s,A_I2C_CTR,0x30,4);
    assert(s.stretch_timer->pending);
    esp32_i2c_reset_hold((Object *)&s,0);
    assert(!s.stretch_timer->pending && !s.trans_ongoing);
    // Límite programado: TIME_OUT sin ACK ni DONE falsos.
    s.timeout_reg = 80; fifo8_push(&s.tx_fifo,16); fifo8_push(&s.tx_fifo,1);
    s.cmd_reg[0] = command(I2C_OPCODE_WRITE,2);
    esp32_i2c_write(&s,A_I2C_CTR,0x30,4);
    tick(s.stretch_timer);
    assert(FIELD_EX32(s.int_raw_reg,I2C_INT_RAW,TIME_OUT));
    assert(!s.stretch_timer->pending && !(s.cmd_reg[0] >> 31));
    timer_free(s.stretch_timer);
#endif
    puts("SCL: puente, direccion SLA+W/R, escritura, lectura/NACK, reintento, reset y timeout correctos");
    return 0;
}
