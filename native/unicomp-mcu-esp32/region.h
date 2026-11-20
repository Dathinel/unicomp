// SPDX-License-Identifier: MIT
// Región compartida entre Unicomp y unicomp-mcu-esp32, layout 1.3 (diseno-micros-fisica.md §2.4.6; 1.1 añade el depurador, F3;
// 1.2, los pines de bus: 1-Wire y SPI por llamadas; 1.3, la radio: NET_RX y NET_TX de ESP-NOW).
// La usan el módulo y tools\qemu-anfitrion\mundo-prueba.c; el lado C# tiene sus propias constantes.
#pragma once
#include <stdint.h>
#include <string.h>

#define UC_MAGIC 0x534D4355u   // «UCMS»
#define UC_LAYOUT_MAJOR 1
#define UC_LAYOUT_MINOR 3
#define UC_REGION_BYTES 0x54000u

// Cabecera
#define HDR_MAGIC 0x00
#define HDR_MAJOR 0x04
#define HDR_MINOR 0x06
#define HDR_REGION_BYTES 0x08
#define HDR_OFF_CTRL_W 0x10
#define HDR_OFF_CTRL_M 0x14
#define HDR_OFF_CALL_REQ 0x18
#define HDR_OFF_CALL_RSP 0x1C
#define HDR_OFF_STATS 0x20
#define HDR_OFF_PINS 0x24
#define HDR_OFF_ANALOG 0x28
#define HDR_ANALOG_BYTES 0x2C
#define HDR_OFF_W2M 0x30
#define HDR_W2M_BYTES 0x34
#define HDR_OFF_M2W 0x38
#define HDR_M2W_BYTES 0x3C
#define HDR_ANALOG_MAX_SAMPLES 0x40
#define HDR_ANALOG_PINS 0x44

// CTRL_W
#define W_RUN_SEQ 0x00
#define W_TARGET_NS 0x08
#define W_W2M_HEAD 0x10
#define W_M2W_TAIL 0x18
#define W_FLAGS 0x20
#define W_WORLD_SLEEPING 0x24
#define WF_SPIN 1u
#define WF_TRACE_ADC 2u

// CTRL_M
#define M_DONE_SEQ 0x00
#define M_REACHED_NS 0x08
#define M_M2W_HEAD 0x10
#define M_W2M_TAIL 0x18
#define M_END_REASON 0x20
#define M_MICRO_SLEEPING 0x24
#define M_STATE 0x28
#define M_ERROR_CODE 0x2C
#define M_HEARTBEAT 0x30
#define M_HALTED_NS 0x38   // 1.1: instante virtual en que paró el depurador (con state = 3)
enum { ST_STARTING, ST_BARRIER, ST_RUNNING, ST_DEBUG, ST_CLOSING, ST_ERROR };
enum { ERR_W2M_MALFORMED = 1, ERR_ANALOG_COVERAGE = 2, ERR_TARGET = 3 };

// CALL_REQ / CALL_RSP
#define REQ_SEQ 0x00
#define REQ_T 0x08
#define REQ_KIND 0x10
#define REQ_A 0x14
#define REQ_B 0x18
#define RSP_SEQ 0x00
#define RSP_STATUS 0x08
#define RSP_VALUE 0x0C
#define CALL_I2C 1
#define CALL_SPI 2       // 1.2
#define CALL_ONEWIRE 3   // 1.2

// STATS
#define S_INSTRUCTIONS 0x00
#define S_RUNS 0x08
#define S_INTERNAL_STOPS 0x10
#define S_CALLS 0x18
#define S_ADC_CONVERSIONS 0x20
#define S_M2W_FULL_ENDS 0x28
#define S_UNKNOWN_RECORDS 0x30
#define S_WAIT_WALL_NS 0x38
#define S_IDLE_VIRTUAL_NS 0x40
#define S_UART_BAUD 0x48
#define S_UART_RX_DROPPED 0x54

// ANALOG
#define A_T0_NS 0x00
#define A_DT_NS 0x08
#define A_COUNT 0x0C
#define A_DATA 0x40
#define ANALOG_PINS 18
#define ANALOG_AIR INT32_MIN

// Registros
#define REC_HDR 16
#define REC_MAX 4096
enum {
    K_PAD = 0x0000,
    K_PIN_LEVEL = 0x0101, K_UART_RX = 0x0102, K_EN_LEVEL = 0x0103, K_NET_RX = 0x0104, K_DEBUG = 0x0105, K_BUS_PINS = 0x0106,
    K_PIN_STATE = 0x0201, K_PWM = 0x0202, K_UART_TX = 0x0203, K_ADC_CONV = 0x0204, K_RESET = 0x0205,
    K_NOTICE = 0x0206, K_NET_TX = 0x0207,
};
// DEBUG (1.1): a = 1 parar en t; a = 2 puntos de parada por pin, carga u64 bajada y u64 subida (un bit por GPIO)
enum { DBG_BREAK = 1, DBG_PIN_MASKS = 2 };
// BUS_PINS (1.2): a = 1 los GPIO con 1-Wire, a = 2 los CS de dispositivos SPI; carga u64 máscara y u64 reservado
enum { BUS_ONEWIRE = 1, BUS_SPI_CS = 2 };
// NET_RX / NET_TX (1.3): a = interfaz (0 = Wi-Fi); carga i32 rssi (dBm; en NET_TX, 0), u32 n (14 a 1518), u64 reservado y la trama
// Ethernet que esp32_wifi manda o recibe (ESP-NOW y su ACK; el resto del Wi-Fi sigue por SLIRP)
#define NET_HDR 16
#define NET_MAX 1518
#define UART_TX_MAX 4064
#define UART_RX_MAX 4080

static inline uint64_t rd64(const volatile uint8_t *p) { uint64_t v; memcpy(&v, (const void *)p, 8); return v; }
static inline uint32_t rd32(const volatile uint8_t *p) { uint32_t v; memcpy(&v, (const void *)p, 4); return v; }
static inline uint16_t rd16(const volatile uint8_t *p) { uint16_t v; memcpy(&v, (const void *)p, 2); return v; }
static inline void wr64(volatile uint8_t *p, uint64_t v) { memcpy((void *)p, &v, 8); }
static inline void wr32(volatile uint8_t *p, uint32_t v) { memcpy((void *)p, &v, 4); }
static inline void wr16(volatile uint8_t *p, uint16_t v) { memcpy((void *)p, &v, 2); }
static inline uint64_t ld_acq(const volatile uint8_t *p) { return __atomic_load_n((const volatile uint64_t *)p, __ATOMIC_ACQUIRE); }
static inline void st_rel(volatile uint8_t *p, uint64_t v) { __atomic_store_n((volatile uint64_t *)p, v, __ATOMIC_RELEASE); }
static inline void xchg64(volatile uint8_t *p, uint64_t v) { __atomic_exchange_n((volatile uint64_t *)p, v, __ATOMIC_SEQ_CST); }
static inline uint32_t ld32_acq(const volatile uint8_t *p) { return __atomic_load_n((const volatile uint32_t *)p, __ATOMIC_ACQUIRE); }
static inline void xchg32(volatile uint8_t *p, uint32_t v) { __atomic_exchange_n((volatile uint32_t *)p, v, __ATOMIC_SEQ_CST); }

// Cabecera 1.0 tal como la escribe Unicomp (la región no cambia en 1.1: el menor que habla el módulo va en el resultado de open)
static inline void uc_write_header(volatile uint8_t *r) {
    static const uint32_t w[] = { UC_MAGIC, UC_LAYOUT_MAJOR, UC_REGION_BYTES, 0,
        0x100, 0x140, 0x180, 0x1C0, 0x200, 0x300, 0x1000, 0x2000, 0x4000, 0x10000, 0x14000, 0x40000, 64, ANALOG_PINS };
    for (unsigned i = 0; i < sizeof w / sizeof w[0]; i++) wr32(r + 4 * i, w[i]);
}

// Cabecera de registro: t, kind, bytes, a
static inline void rec_header(uint8_t *p, uint64_t t, uint16_t kind, uint16_t bytes, uint32_t a) {
    wr64(p, t); wr16(p + 8, kind); wr16(p + 10, bytes); wr32(p + 12, a);
}
static inline uint16_t rec_round(uint32_t n) { return (uint16_t)((n + 15) & ~15u); }

// PIN_STATE: todo el estado eléctrico de un pin en un u32
enum { PM_INPUT, PM_GPIO_OUT, PM_PERIPH_OUT, PM_ANALOG };
static inline uint32_t uc_pin_state(unsigned gpio, unsigned mode, unsigned od, unsigned level, unsigned pu, unsigned pd,
                                    unsigned ie, unsigned drv, unsigned signal) {
    return (gpio & 0xFF) | (mode & 3) << 8 | (od & 1) << 10 | (level & 1) << 11 | (pu & 1) << 12 | (pd & 1) << 13 |
           (ie & 1) << 14 | (drv & 3) << 16 | (signal & 0x1FF) << 18;
}

// UART_TX: cabecera + baud, frameNs, 8 B reservados y los bytes; devuelve el tamaño
static inline uint16_t uc_uart_tx(uint8_t *rec, uint64_t t, unsigned uart, uint32_t baud, uint32_t frame_ns,
                                  const uint8_t *data, unsigned n) {
    uint16_t bytes = rec_round(REC_HDR + 16 + n);
    memset(rec, 0, bytes);
    rec_header(rec, t, K_UART_TX, bytes, (uart & 0xFF) | (n & 0xFFF) << 8);
    wr32(rec + 16, baud); wr32(rec + 20, frame_ns);
    memcpy(rec + 32, data, n);
    return bytes;
}

// Anillo de productor único: escribe un registro (con PAD si no cabe hasta el final). 0 si no hay sitio.
typedef struct { volatile uint8_t *base; uint32_t cap; } ring_t;
static inline int ring_put(ring_t *r, uint64_t *head, uint64_t tail, const uint8_t *rec, uint16_t bytes) {
    uint32_t pos = (uint32_t)(*head & (r->cap - 1)), to_end = r->cap - pos;
    uint32_t need = bytes + (to_end < bytes ? to_end : 0);
    if (r->cap - (*head - tail) < need) return 0;
    if (to_end < bytes) {
        uint8_t pad[REC_HDR];
        rec_header(pad, rd64(rec), K_PAD, (uint16_t)to_end, 0);   // con el sello del que sigue: no decrece
        memcpy((void *)(r->base + pos), pad, REC_HDR);
        *head += to_end; pos = 0;
    }
    memcpy((void *)(r->base + pos), rec, bytes);
    *head += bytes;
    return 1;
}
