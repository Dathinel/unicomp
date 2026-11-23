// SPDX-License-Identifier: GPL-2.0-or-later
// unicomp-mcu-esp32: un ESP32 emulado (QEMU de lcgamboa con los parches de Unicomp) como módulo aparte de Unicomp.
// Control por el protocolo de módulos v1 de Rodaje (tubería con JSON) y paso cerrado por la región compartida
// del layout 1.0 (diseno-micros-fisica.md §2.4 (rev. F1)). Un proceso por micro; QEMU (GPL-2.0) nunca entra en
// Unicomp.exe.
#include <windows.h>
#include <fcntl.h>
#include <io.h>
#include <math.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include "json.h"
#include "region.h"

#ifndef UNICOMP_PARCHES
#define UNICOMP_PARCHES "sin-parches"
#endif
#define MODULE_VERSION "0.1.0"
#define QEMU_VERSION "9.2.2"
#define FORK_COMMIT "885a6e7"
#define FLASH_BYTES 4194304
#define SPIN_TURNS 2000

// ---------------------------------------------------------------- QEMU (libqemu-xtensa.dll, por GetProcAddress)
typedef struct {
    uint32_t size;
    void (*stop_wait)(int64_t);
    void (*stop_apply)(int64_t);
    int (*adc_convert)(int, int, int, int64_t);
    void (*pad_changed)(int, int64_t);
    void (*ledc_changed)(int, int64_t);
    void (*reset)(int, int64_t);
    void (*run_state)(int, int64_t);   // parche 0005 (depurador)
    void (*unimp_touched)(const char *, int64_t);   // parche 0009
    void (*net_tx)(const uint8_t *, int, int64_t);   // parche 0010
} UnicompHooks;

typedef struct {
    void (*write_pin)(int pin, int value);
    void (*dir_pin)(int pin, int value);
    int (*i2c_event)(const uint8_t id, const uint8_t addr, const uint16_t event);
    uint8_t (*spi_event)(const uint8_t id, const uint16_t event);
    void (*uart_tx_event)(const uint8_t id, const uint8_t value);
    const short *pinmap;
    void (*rmt_event)(const uint8_t channel, const uint32_t config0, const uint32_t value);
} callbacks_t;

static void (*q_init)(int, char **);
static int (*q_main_loop)(void);
static void (*q_cleanup)(int);
static void (*q_register_cb)(void *);
static void (*q_set_pin)(int, int);
static void (*q_uart_rx)(const int, const uint8_t *, int);
static uint32_t *(*q_internals)(int);
static void (*q_shutdown_request)(int);
static void (*q_reset_request)(int);
static void (*u_register)(const UnicompHooks *);
static void (*u_set_stop)(int64_t);
static void (*u_cut)(void);
static int64_t (*u_now)(void);
static void (*u_i2c_stretch)(void);
static int64_t (*u_idle)(void);
static uint64_t (*u_instr)(void);
static int (*u_pad_state)(int, uint32_t *);
static int (*u_ledc_state)(int, uint32_t *);
static void (*u_set_strap)(uint32_t);
static int (*u_uart_can_rx)(int);
static void (*u_debug_break)(void);
static int (*u_rtcio_state)(int, uint32_t *);
static uint32_t (*u_in_sel)(int);
static void (*u_net_rx)(const uint8_t *, size_t, int);
static int layout_minor = UC_LAYOUT_MINOR;   // 2 si la libqemu no lleva el parche de la radio
#define SHUTDOWN_CAUSE_HOST_UI 5
#define SHUTDOWN_CAUSE_HOST_QMP_SYSTEM_RESET 3
#define INTERNAL_UART0_BAUD 7

// ---------------------------------------------------------------- estado
static HANDLE pipe_h, pipe_rd_ev, pipe_wr_ev;
static CRITICAL_SECTION pipe_cs, m2w_cs;
static HANDLE err_orig = INVALID_HANDLE_VALUE;
static char err_tail[4096];
static size_t err_tail_n;
static CRITICAL_SECTION err_cs;
static volatile LONG hello_done, open_answered, closing;
static int64_t open_id;
static char efuse_path[MAX_PATH + 64];

static volatile uint8_t *R;                        // región
static volatile uint8_t *cw, *cm, *creq, *crsp, *st, *pins, *ana;
static ring_t w2m, m2w;
static uint32_t analog_max;
static HANDLE ev_micro, ev_world;
static int64_t gran;                               // 2^shift ns
static uint64_t seed;
static double adc_noise;
static int trace_adc;

static uint64_t done_k, cur_k;                     // última corrida terminada (doneSeq) y la que corre
static int barrier0_done, strap_done;
static int64_t run_t0, target_ns;                  // T_m0 y T_w de la corrida en curso
static uint64_t m2w_head, w2m_tail;
static int cut_pending, end_reason;
static volatile LONG en_reset_pending;
static int en_level = -1;
static int power_on_done;
static uint64_t n_runs, n_internal, n_calls, n_adc, n_full, n_unknown, wait_wall_ns, rx_dropped[3];
static uint64_t call_seq;
static LARGE_INTEGER qpf;

static uint64_t wall_ns(void) { LARGE_INTEGER t; QueryPerformanceCounter(&t); return (uint64_t)((double)t.QuadPart * 1e9 / (double)qpf.QuadPart); }

// ---------------------------------------------------------------- tubería y mensajes
static int pipe_io(int write, void *buf, DWORD n, DWORD timeout_ms) {
    OVERLAPPED ov = {0};
    ov.hEvent = write ? pipe_wr_ev : pipe_rd_ev;
    for (DWORD done = 0; done < n;) {
        DWORD got = 0;
        ResetEvent(ov.hEvent);
        BOOL ok = write ? WriteFile(pipe_h, (char *)buf + done, n - done, NULL, &ov)
                        : ReadFile(pipe_h, (char *)buf + done, n - done, NULL, &ov);
        if (!ok && GetLastError() != ERROR_IO_PENDING) return 0;
        if (WaitForSingleObject(ov.hEvent, timeout_ms) != WAIT_OBJECT_0) {
            CancelIoEx(pipe_h, &ov);
            GetOverlappedResult(pipe_h, &ov, &got, TRUE);
            return 0;
        }
        if (!GetOverlappedResult(pipe_h, &ov, &got, FALSE) || got == 0) return 0;
        done += got;
    }
    return 1;
}

static void send_json(const char *json) {
    uint32_t n = (uint32_t)strlen(json);
    EnterCriticalSection(&pipe_cs);
    if (pipe_h) { pipe_io(1, &n, 4, 10000); pipe_io(1, (void *)json, n, 10000); }
    LeaveCriticalSection(&pipe_cs);
}

static void send_error(int64_t id, const char *code, const char *msg) {
    char q[4200], out[4400];
    if (json_quote(q, sizeof q, msg) < 0) strcpy(q, "\"(mensaje demasiado largo)\"");
    if (id > 0) snprintf(out, sizeof out, "{\"type\":\"error\",\"code\":\"%s\",\"message\":%s,\"id\":%lld}", code, q, (long long)id);
    else snprintf(out, sizeof out, "{\"type\":\"error\",\"code\":\"%s\",\"message\":%s}", code, q);
    send_json(out);
}

static void send_log(const char *level, const char *text) {
    char q[4200], out[4400];
    char t[4097];
    snprintf(t, sizeof t, "%s", text);
    if (json_quote(q, sizeof q, t) < 0) return;
    snprintf(out, sizeof out, "{\"type\":\"log\",\"level\":\"%s\",\"text\":%s}", level, q);
    send_json(out);
}

// Recibe un marco: devuelve el JSON (malloc) o NULL si la tubería se cerró (*clean = 1 si fue entre marcos).
static char *recv_frame(size_t *len, int *clean, DWORD timeout_ms) {
    int32_t n;
    *clean = 0;
    if (!pipe_io(0, &n, 4, timeout_ms)) { *clean = 1; return NULL; }
    if (n < 1 || n > (1 << 20)) return NULL;
    char *b = malloc((size_t)n + 1);
    if (!b || !pipe_io(0, b, (DWORD)n, 10000)) { free(b); return NULL; }
    b[n] = 0; *len = (size_t)n;
    return b;
}

static void delete_efuse(void) { if (efuse_path[0]) DeleteFileA(efuse_path); }

// Fallo que obliga a salir: state = 5, log de error y código 3 (§2.4.6).
static void die(int code, const char *msg) {
    if (cm) { wr32(cm + M_ERROR_CODE, (uint32_t)code); xchg32(cm + M_STATE, ST_ERROR); if (ld32_acq(cw + W_WORLD_SLEEPING)) SetEvent(ev_world); }
    send_log("error", msg);
    fprintf(stderr, "unicomp-mcu-esp32: %s\n", msg);
    if (pipe_h) FlushFileBuffers(pipe_h);
    delete_efuse();
    TerminateProcess(GetCurrentProcess(), 3);
}

// ---------------------------------------------------------------- salida de errores de QEMU → log
static DWORD WINAPI stderr_thread(void *p) {
    HANDLE rd = p;
    char buf[1024], line[4097];
    size_t ln = 0;
    DWORD n;
    while (ReadFile(rd, buf, sizeof buf, &n, NULL) && n) {
        DWORD w;
        if (err_orig != INVALID_HANDLE_VALUE) WriteFile(err_orig, buf, n, &w, NULL);
        EnterCriticalSection(&err_cs);
        for (DWORD i = 0; i < n; i++) {
            if (err_tail_n == sizeof err_tail - 1) { memmove(err_tail, err_tail + 1024, err_tail_n - 1024); err_tail_n -= 1024; }
            err_tail[err_tail_n++] = buf[i];
        }
        err_tail[err_tail_n] = 0;
        LeaveCriticalSection(&err_cs);
        for (DWORD i = 0; i < n; i++) {
            if (buf[i] == '\n' || ln == sizeof line - 1) {
                line[ln] = 0;
                if (ln && line[ln - 1] == '\r') line[--ln] = 0;
                if (ln && open_answered && !closing) send_log("warn", line);
                ln = 0;
            } else line[ln++] = buf[i];
        }
    }
    return 0;
}

static void capture_stderr(void) {
    HANDLE rd, wr;
    SECURITY_ATTRIBUTES sa = { sizeof sa, NULL, TRUE };
    DuplicateHandle(GetCurrentProcess(), GetStdHandle(STD_ERROR_HANDLE), GetCurrentProcess(), &err_orig, 0, FALSE, DUPLICATE_SAME_ACCESS);
    if (!CreatePipe(&rd, &wr, &sa, 0)) return;
    int fd = _open_osfhandle((intptr_t)wr, _O_WRONLY | _O_BINARY);
    if (fd < 0) return;
    fflush(stderr);
    _dup2(fd, 2);
    SetStdHandle(STD_ERROR_HANDLE, wr);
    setvbuf(stderr, NULL, _IONBF, 0);
    CreateThread(NULL, 0, stderr_thread, rd, 0, NULL);
}

// Si QEMU sale antes de la barrera 0 (qemu_init llama a exit ante un error), el open falla con su causa.
static void at_exit(void) {
    if (open_id > 0 && !open_answered) {
        fflush(stderr);
        Sleep(100);
        char msg[sizeof err_tail + 32];
        EnterCriticalSection(&err_cs);
        snprintf(msg, sizeof msg, "QEMU no arrancó: %s", err_tail_n ? err_tail : "sin mensaje");
        LeaveCriticalSection(&err_cs);
        send_error(open_id, "qemu-failed", msg);
        if (pipe_h) FlushFileBuffers(pipe_h);
        delete_efuse();
        TerminateProcess(GetCurrentProcess(), 3);
    }
    delete_efuse();
}

// ---------------------------------------------------------------- espera breve y después evento (§2.4.6, «La barrera»)
static int cond_run(void *arg) { (void)arg; return closing || ld_acq(cw + W_RUN_SEQ) == done_k + 1; }
static int cond_rsp(void *arg) { return closing || ld_acq(crsp + RSP_SEQ) == *(uint64_t *)arg; }

static void wait_world(int (*cond)(void *), void *arg) {
    for (;;) {
        int spin = (ld32_acq(cw + W_FLAGS) & WF_SPIN) != 0;   // con SPIN (modo fino) no se duerme
        for (unsigned i = 0; i < SPIN_TURNS || (spin && i < (1u << 20)); i++) { if (cond(arg)) return; YieldProcessor(); }
        if (spin) continue;
        xchg32(cm + M_MICRO_SLEEPING, 1);
        if (cond(arg)) { xchg32(cm + M_MICRO_SLEEPING, 0); return; }
        WaitForSingleObject(ev_micro, 100);
        xchg32(cm + M_MICRO_SLEEPING, 0);
        if (cond(arg)) return;
    }
}

static void notify_world(void) { if (ld32_acq(cw + W_WORLD_SLEEPING)) SetEvent(ev_world); }

// ---------------------------------------------------------------- M2W: productor con orden por sello
// Los UART_TX van «en el hilo» con su propio sello (el inicio de su primer byte, que puede ser futuro si la línea
// está ocupada): un registro de UART se queda abierto mientras siga llegando texto seguido y se escribe antes que
// cualquier registro de sello mayor, así los sellos del anillo nunca decrecen.
typedef struct { int open; uint64_t t, end; uint32_t baud, frame; unsigned n; uint8_t data[UART_TX_MAX]; } uart_out;
static uart_out uo[3];
static uint8_t *ovf; static size_t ovf_n, ovf_cap = 1 << 20;   // lo que no cupo en M2W (corte anticipado)
static uint64_t last_out_t;

static void ring_emit(const uint8_t *rec, uint16_t bytes) {
    uint64_t tail = ld_acq(cw + W_M2W_TAIL);
    if (rd64(rec) < last_out_t) die(ERR_W2M_MALFORMED, "error interno: un sello de M2W retrocede");
    last_out_t = rd64(rec);
    while (ovf_n) {   // primero lo pendiente, en orden
        uint16_t b = rd16(ovf + 10);
        if (!ring_put(&m2w, &m2w_head, tail, ovf, b)) break;
        memmove(ovf, ovf + b, ovf_n - b); ovf_n -= b;
    }
    if (!ovf_n && ring_put(&m2w, &m2w_head, tail, rec, bytes)) return;
    if (ovf_n + bytes > ovf_cap) die(ERR_W2M_MALFORMED, "M2W lleno y la reserva también: el mundo no consume");
    memcpy(ovf + ovf_n, rec, bytes); ovf_n += bytes;
    if (!cut_pending) { cut_pending = 1; u_cut(); }   // corte anticipado: la corrida termina aquí
}

static void uart_close(int u) {
    uint8_t rec[REC_HDR + 16 + UART_TX_MAX];
    uint16_t b = uc_uart_tx(rec, uo[u].t, (unsigned)u, uo[u].baud, uo[u].frame, uo[u].data, uo[u].n);
    uo[u].open = 0;
    ring_emit(rec, b);
}

static void uart_close_upto(uint64_t t) {
    for (;;) {
        int best = -1;
        for (int u = 0; u < 3; u++) if (uo[u].open && uo[u].t <= t && (best < 0 || uo[u].t < uo[best].t)) best = u;
        if (best < 0) return;
        uart_close(best);
    }
}

static void emit(uint64_t t, uint16_t kind, uint32_t a, const void *payload, unsigned plen) {
    uint8_t rec[REC_MAX];
    uint16_t bytes = rec_round(REC_HDR + plen);
    memset(rec, 0, bytes);
    rec_header(rec, t, kind, bytes, a);
    if (plen) memcpy(rec + REC_HDR, payload, plen);
    EnterCriticalSection(&m2w_cs);
    uart_close_upto(t);
    ring_emit(rec, bytes);
    LeaveCriticalSection(&m2w_cs);
}

static void cb_uart_tx(const uint8_t id, const uint8_t v) {
    if (id > 2) return;
    uint64_t now = (uint64_t)u_now();
    uint32_t baud = *q_internals(INTERNAL_UART0_BAUD + id);
    if (!baud) baud = 115200;
    uint32_t frame = (uint32_t)((10e9 + baud / 2) / baud);
    EnterCriticalSection(&m2w_cs);
    uart_out *o = &uo[id];
    uint64_t start = now > o->end ? now : o->end;
    if (o->open && (start != o->t + (uint64_t)o->n * o->frame || o->n == UART_TX_MAX || o->baud != baud)) uart_close_upto(o->t);
    if (!o->open) { o->open = 1; o->t = start; o->n = 0; o->baud = baud; o->frame = frame; }
    o->data[o->n++] = v;
    o->end = start + frame;
    LeaveCriticalSection(&m2w_cs);
}

// ---------------------------------------------------------------- pines
static uint32_t pin_cache[40], pwm_cache[40][8];
static int pin_exists(int g) { return g >= 0 && g < 40 && !(g >= 6 && g <= 11) && g != 20 && g != 24 && !(g >= 28 && g <= 31); }

// Señal de salida de una función directa del IO_MUX (MCU_SEL != 2), 256 si no se conoce.
// Salidas del IO_MUX según io_mux_reg.h y gpio_sig_map.h del núcleo 3.3.12 (las de entrada, como U0RXD o MISO, no manejan
// el pad: siguen como GPIO). shortcut: sin EMAC, SD ni los WP/HD de SPI; se añaden cuando un montaje los use.
static unsigned iomux_direct_signal(int g, unsigned fn) {
    static const struct { uint8_t g, fn; uint16_t sig; } t[] = {
        { 1, 0, 14 },  { 17, 4, 198 }, { 22, 3, 15 },                                      // U0TXD, U2TXD, U0RTS
        { 18, 1, 63 }, { 23, 1, 65 },  { 5, 1, 68 },  { 19, 1, 64 },                       // VSPI CLK, D, CS0, Q
        { 14, 1, 8 },  { 13, 1, 10 },  { 15, 1, 11 }, { 12, 1, 9 },                        // HSPI CLK, D, CS0, Q
    };
    for (size_t i = 0; i < sizeof t / sizeof t[0]; i++) if (t[i].g == g && t[i].fn == fn) return t[i].sig;
    return 256;
}

// La UART que lee su RX de este pad (U0RXD 14, U1RXD 17, U2RXD 198): por la matriz (SIG_IN_SEL, bit 7 de GPIO_FUNCn_IN_SEL_CFG)
// o por el IO_MUX en su pad de siempre (G3, G9, G16). 256 si ninguna.
static unsigned uart_rx_signal(int g) {
    static const unsigned sig[3] = { 14, 17, 198 }, pad[3] = { 3, 9, 16 };
    for (int u = 0; u < 3; u++) {
        uint32_t r = u_in_sel((int)sig[u]);
        if ((r & 0x80) ? (int)(r & 0x3F) == g : (int)pad[u] == g) return sig[u];
    }
    return 256;
}

static uint32_t pin_state_now(int g, uint32_t *out_sel_sig) {
    uint32_t r[4];
    if (!pin_exists(g) || !u_pad_state(g, r)) return 0xFFFFFFFFu;
    unsigned en = r[0] & 1, out = (r[0] >> 1) & 1;
    unsigned iomux = r[2], fn = (iomux >> 12) & 7;
    unsigned signal = fn == 2 ? (r[1] & 0x1FF) : iomux_direct_signal(g, fn);
    if (fn != 2 && signal < 256) en = 1;   // la función directa maneja el pad
    unsigned mode = !en ? PM_INPUT : signal >= 256 ? PM_GPIO_OUT : PM_PERIPH_OUT;
    unsigned od = (r[3] >> 2) & 1;
    unsigned level = out;
    unsigned pu = (iomux >> 8) & 1, pd = (iomux >> 7) & 1, ie = (iomux >> 9) & 1, drv = (iomux >> 10) & 3;
    // Pads RTC (parche 0005): los pulls y la intensidad solo los da RTC_IO; con MUX_SEL en RTC el pad es una RTC GPIO
    // (FUN_SEL 0, con su salida propia) o analógico (ADC, DAC, táctil).
    uint32_t rt[4];
    if (u_rtcio_state(g, rt)) {
        unsigned has_pulls = (rt[0] >> 2) & 1;
        pu = has_pulls & (rt[0] >> 3); pd = has_pulls & (rt[0] >> 4); drv = (rt[0] >> 5) & 3;
        if (rt[0] & 1) {
            ie = (rt[0] >> 1) & 1;
            signal = 256; od = 0;
            if (((rt[0] >> 8) & 3) == 0 && rt[1]) { mode = PM_GPIO_OUT; level = rt[2]; }
            else mode = ie ? PM_INPUT : PM_ANALOG;
        }
    }
    if (mode == PM_INPUT && signal == 256) signal = uart_rx_signal(g);   // el RX de una UART: su señal, como la del TX
    if (mode == PM_PERIPH_OUT) {
        level = 0;
        if (signal == 11 || signal == 68) level = 1;                                        // CS0 de HSPI y VSPI
        if (signal == 14 || signal == 17 || signal == 198) level = 1;                       // TX de UART0/1/2
        else if (signal == 29 || signal == 30 || signal == 95 || signal == 96) level = 1;   // SCL/SDA de I2C0 e I2C1
        else if (signal >= 71 && signal <= 86) {
            uint32_t l[4];
            if (u_ledc_state((int)signal - 71, l)) level = (l[0] >> 3) & 1;   // idle_lv
        }
    }
    *out_sel_sig = signal;
    return uc_pin_state((unsigned)g, mode, od, level, pu, pd, ie, drv, signal);
}

static void pwm_update(int g, unsigned signal, uint64_t now) {
    if (signal < 71 || signal > 86) return;
    int ch = (int)signal - 71;
    uint32_t l[4], r[4];
    if (!u_ledc_state(ch, l) || !u_pad_state(g, r)) return;
    uint8_t p[32] = {0};
    uint64_t period = l[1] ? (uint64_t)(1e12 / l[1] + 0.5) : 0;
    uint64_t high = (uint64_t)((double)period * l[2] / 100000.0 + 0.5);
    uint32_t flags = ((l[0] >> 2) & 1) | ((l[0] >> 3) & 1) << 1 | ((r[1] >> 10) & 1) << 2;
    wr64(p, period); wr64(p + 8, high); wr64(p + 16, 0); wr32(p + 24, l[3]); wr32(p + 28, flags);
    uint32_t a = (uint32_t)g | (uint32_t)(ch & 7) << 8 | (uint32_t)(ch >= 8) << 12;
    uint32_t key[8] = { (uint32_t)period, (uint32_t)(period >> 32), (uint32_t)high, (uint32_t)(high >> 32), l[3], flags, a, 1 };
    if (!memcmp(pwm_cache[g], key, sizeof key)) return;
    memcpy(pwm_cache[g], key, sizeof key);
    emit(now, K_PWM, a, p, sizeof p);
}

// Puntos de parada por pin (F3): un bit por GPIO para la bajada y otro para la subida, de entrada (PIN_LEVEL) o de salida.
static uint64_t break_fall, break_rise;
static int last_in[40];

static void pin_break(int g, int from, int to) {
    if (from == to || from < 0 || to < 0) return;
    if (((to ? break_rise : break_fall) >> g) & 1) u_debug_break();
}

static int out_level(uint32_t s) { unsigned m = (s >> 8) & 3; return s == 0xFFFFFFFFu || (m != PM_GPIO_OUT && m != PM_PERIPH_OUT) ? -1 : (int)((s >> 11) & 1); }

// ---------------------------------------------------------------- 1-Wire y CS de SPI por llamadas (layout 1.2)
// En un GPIO con 1-Wire el módulo hace de la línea: cada vez que el maestro la baja y la suelta llama al mundo, y lo que el
// dispositivo contesta (bajar la línea desde «desde» hasta «hasta») lo pone en la entrada del pin con el instante exacto. Así
// la presencia y los bits leídos no esperan al retraso L de la corrida (§2.4.4, «respuesta agendada en el módulo»).
// shortcut: la línea suelta lee 1 (el pull-up del bus se da por puesto); se mira en el mundo si un montaje lo olvida.
static uint32_t call(uint32_t kind, uint32_t a, uint32_t b);
static uint64_t ow_mask, spi_cs_mask;
static int ow_low[40], ow_in[40];
static int64_t ow_fall[40], ow_from[40], ow_until[40], cur_stop;

static int ow_level(int g, int64_t now) { return !(now >= ow_from[g] && now < ow_until[g]); }

// La entrada que ve el micro en un pin de 1-Wire suelto: alta salvo mientras el dispositivo la baja.
static void ow_refresh(int g, int64_t now) {
    int lv = ow_level(g, now);
    if (!ow_low[g] && lv != ow_in[g]) { ow_in[g] = lv; q_set_pin(g + 1, lv); }
}

static int64_t ow_next(int64_t now) {
    int64_t t = INT64_MAX;
    for (int g = 0; g < 40; g++) {
        if (!((ow_mask >> g) & 1)) continue;
        if (ow_from[g] > now && ow_from[g] < t) t = ow_from[g];
        if (ow_until[g] > now && ow_until[g] < t) t = ow_until[g];
    }
    return t;
}

// La respuesta del mundo: bit 0 baja la línea, bits 8-19 desde (µs tras ahora), bits 20-31 cuánto (µs).
static void ow_answer(int g, int64_t now, uint32_t v) {
    if (!(v & 1)) return;
    ow_from[g] = now + (int64_t)((v >> 8) & 0xFFF) * 1000;
    ow_until[g] = ow_from[g] + (int64_t)((v >> 20) & 0xFFF) * 1000;
    if (ow_next(now) < cur_stop) u_cut();   // la corrida para cuando la línea cambie
}

static void ow_update(int g, uint32_t s, int64_t now) {
    int low = out_level(s) == 0;
    if (low == ow_low[g]) return;
    ow_low[g] = low;
    if (low) {
        ow_fall[g] = now;
        ow_in[g] = 0;   // el pad lee su propia salida
        ow_answer(g, now, call(CALL_ONEWIRE, (uint32_t)g, 0));
    } else {
        ow_answer(g, now, call(CALL_ONEWIRE, (uint32_t)g | 1u << 8, (uint32_t)(now - ow_fall[g])));
        ow_in[g] = -1;
        ow_refresh(g, now);
    }
}

// El GPIO con el CS bajo entre los de spi_cs_mask (el de número menor), o -1.
static int spi_selected(void) {
    for (int g = 0; g < 40; g++) if (((spi_cs_mask >> g) & 1) && out_level(pin_cache[g]) == 0) return g;
    return -1;
}

static void pin_update(int g, uint64_t now, int force) {
    uint32_t sig = 256, s = pin_state_now(g, &sig);
    if (s == 0xFFFFFFFFu) return;
    if (force || s != pin_cache[g]) {
        int before = out_level(pin_cache[g]), after = out_level(s);
        pin_break(g, before, after);
        pin_cache[g] = s; emit(now, K_PIN_STATE, s, NULL, 0);
        // El CS de un dispositivo SPI le llega en el acto, antes de los bytes que siguen (evento 1: bits 16-23 GPIO, 24 bajo).
        if (((spi_cs_mask >> g) & 1) && (before == 0) != (after == 0))
            call(CALL_SPI, 1u << 8 | (uint32_t)g << 16 | (uint32_t)(after == 0) << 24, 0);
    }
    if ((ow_mask >> g) & 1) ow_update(g, s, (int64_t)now);
    pwm_update(g, sig, now);
}

static void hk_pad_changed(int g, int64_t now) { pin_update(g, (uint64_t)now, 0); }

static void hk_ledc_changed(int ch, int64_t now) {
    for (int g = 0; g < 40; g++) {
        uint32_t sig = 256;
        if (pin_state_now(g, &sig) == 0xFFFFFFFFu) continue;
        if (sig >= 71 && sig <= 86 && (ch < 0 || (int)sig - 71 == ch)) pwm_update(g, sig, (uint64_t)now);
    }
}

static void hk_reset(int reason, int64_t now) {
    for (int g = 0; g < 40; g++) { ow_low[g] = 0; ow_until[g] = 0; }   // el reinicio suelta las líneas de 1-Wire sin llamar al mundo
    if (InterlockedExchange(&en_reset_pending, 0)) reason = 2;
    else if (!power_on_done) reason = 1;
    power_on_done = 1;
    emit((uint64_t)now, K_RESET, (uint32_t)reason, NULL, 0);
    for (int g = 0; g < 40; g++) pin_update(g, (uint64_t)now, 1);
}

static void cb_write_pin(int pin, int v) { (void)pin; (void)v; }
static void cb_dir_pin(int pin, int v) { (void)pin; (void)v; }
// Los GPIO que un bus SPI (0 HSPI, 1 VSPI) tiene ahora en SCK, MOSI y MISO, más uno cada uno (0 si ninguno), en los bits 0-7, 8-15
// y 16-23: SCK y MOSI son los pads cuya salida lleva la señal CLK y D del bus (por la matriz o por el IO_MUX); MISO es el pad que
// elige la entrada del bus (la matriz, o su pad de siempre: G12 de HSPI, G19 de VSPI).
static uint32_t spi_pads(int bus) {
    static const unsigned clk[2] = { 8, 63 }, mosi[2] = { 10, 65 }, miso_in[2] = { 9, 64 }, miso_pad[2] = { 12, 19 };
    uint32_t sck = 0, d = 0;
    for (int g = 0; g < 40; g++) {
        uint32_t sig = 256, s = pin_state_now(g, &sig);
        if (s == 0xFFFFFFFFu || ((s >> 8) & 3) != PM_PERIPH_OUT) continue;
        if (sig == clk[bus] && !sck) sck = (uint32_t)g + 1;
        if (sig == mosi[bus] && !d) d = (uint32_t)g + 1;
    }
    uint32_t r = u_in_sel((int)miso_in[bus]);
    uint32_t miso = ((r & 0x80) ? (r & 0x3F) : miso_pad[bus]) + 1u;
    return sck | (d << 8) | (miso << 16);
}

// SPI (layout 1.2): cada byte es una llamada con el bus (0 HSPI, 1 VSPI) y el CS bajo (el de número menor); el mundo contesta el byte
// de MISO. Con el byte de MOSI van los pines del bus (spi_pads, en los bits 8-31): el dispositivo tiene que estar en esas redes.
// shortcut: el CS por hardware de lcgamboa (SPI.setHwCs) no llega al mundo; se añade si un montaje lo usa.
static uint8_t cb_spi(const uint8_t id, const uint16_t ev) {
    if ((ev & 0xFF) != 0) return 0;   // cambio del CS por hardware
    int sel = spi_selected();
    return (uint8_t)call(CALL_SPI, (uint32_t)(id & 0xFF) | (uint32_t)(sel + 1) << 16, (uint32_t)(ev >> 8) | (spi_pads(id & 1) << 8));
}

// NOTICE 3 (parche 0009): el programa toca un periférico que el ESP32 emulado no tiene. Solo los que usa un programa (contador
// de pulsos, MCPWM, TWAI, SDIO); los de radio, el del reloj y el I2S los toca el núcleo en cada arranque. Una vez por periférico.
static void hk_unimp(const char *name, int64_t now) {
    static const struct { const char *id, *text; } t[] = {
        { "esp32.pcnt", "el contador de pulsos (PCNT)" },
        { "esp32.mcpwm0", "MCPWM0" }, { "esp32.mcpwm1", "MCPWM1" }, { "esp32.twai", "el bus CAN (TWAI)" },
        { "esp32.hinf", "el esclavo SDIO" }, { "esp32.slc", "el esclavo SDIO" }, { "esp32.slchost", "el esclavo SDIO" },
    };
    static uint32_t told;
    size_t n = strlen(name);
    if (n > 4 && !strcmp(name + n - 4, "-apb")) n -= 4;
    for (unsigned i = 0; i < sizeof t / sizeof t[0]; i++) {
        if (strlen(t[i].id) != n || strncmp(t[i].id, name, n) || ((told >> i) & 1)) continue;
        told |= 1u << i;
        char txt[200];
        int k = snprintf(txt, sizeof txt, "El programa usa %s, que el ESP32 emulado no tiene: lee 0 y lo que escribe no hace nada", t[i].text);
        emit((uint64_t)now, K_NOTICE, 3, txt, (unsigned)k);
    }
}
static void cb_rmt(const uint8_t c, const uint32_t a, const uint32_t b) { (void)c; (void)a; (void)b; }

// ---------------------------------------------------------------- llamadas síncronas (I²C)
static uint32_t call(uint32_t kind, uint32_t a, uint32_t b) {
    uint64_t n = ++call_seq;
    wr64(creq + REQ_T, (uint64_t)u_now()); wr32(creq + REQ_KIND, kind); wr32(creq + REQ_A, a); wr32(creq + REQ_B, b);
    xchg64(creq + REQ_SEQ, n);
    notify_world();
    wait_world(cond_rsp, &n);
    n_calls++;
    if (closing) return 1;
    return rd32(crsp + RSP_STATUS) ? 1 : rd32(crsp + RSP_VALUE);
}

static int cb_i2c(const uint8_t id, const uint8_t addr, const uint16_t event) {
    unsigned ev = event & 0xFF, data = event >> 8;
    if (ev == 2) ev = 1;   // START_SEND_ASYNC
    uint32_t v = call(CALL_I2C, (uint32_t)(id & 1) | (uint32_t)(addr & 0x7F) << 8 | ev << 16, (ev == 5 || ev == 6) ? data : 0);
    if (u_i2c_stretch && (((ev == 0 || ev == 1 || ev == 5) && v == 2) || (ev == 6 && v == 256))) return (int)v;
    if (ev == 6) return (int)(v & 0xFF);
    if (ev == 3 || ev == 4) return 0;
    return v ? 1 : 0;
}

// ---------------------------------------------------------------- ADC: tensión de la pista y cuenta (§2.4.7)
static uint64_t xs[4];
static uint64_t splitmix(uint64_t *x) { uint64_t z = (*x += 0x9E3779B97F4A7C15ull); z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9ull; z = (z ^ (z >> 27)) * 0x94D049BB133111EBull; return z ^ (z >> 31); }
static uint64_t rotl(uint64_t x, int k) { return (x << k) | (x >> (64 - k)); }
static uint64_t xoshiro(void) {
    uint64_t r = rotl(xs[1] * 5, 7) * 9, t = xs[1] << 17;
    xs[2] ^= xs[0]; xs[3] ^= xs[1]; xs[1] ^= xs[2]; xs[0] ^= xs[3]; xs[2] ^= t; xs[3] = rotl(xs[3], 45);
    return r;
}
static double uniform01(void) { return (double)(xoshiro() >> 11) * 0x1.0p-53; }
static double gauss(void) { double u = uniform01(), v = uniform01(); if (u < 1e-300) u = 1e-300; return sqrt(-2 * log(u)) * cos(2 * M_PI * v); }

// Sin la tabla medida (adc-esp32-vref1100.csv junto al exe): la inversa del ajuste lineal del IDF (esp_adc_cal, Vref 1100 mV;
// los coeficientes de ADC1 también para ADC2).
static const double adc_a[4] = { 57431.0 * 1100 / 4096, 76236.0 * 1100 / 4096, 105481.0 * 1100 / 4096, 196602.0 * 1100 / 4096 };
static const double adc_b[4] = { 75, 78, 107, 142 };
static uint32_t air_notice;

// La tabla medida con barrido_adc (§2.4.7, «La tabla» y «La inversa»): por columna (ADC1 a0-a3, ADC2 a0-a3), los puntos (mV, media
// de las cuentas que dan ese mV) en orden creciente.
static double tbl_mv[8][4096], tbl_raw[8][4096];
static int tbl_n[8];
static char tbl_desc[160] = "ajuste lineal del IDF (falta adc-esp32-vref1100.csv), vref 1100";

static void load_adc_table(const char *dir) {
    char path[MAX_PATH + 40];
    snprintf(path, sizeof path, "%s\\adc-esp32-vref1100.csv", dir);
    FILE *f = fopen(path, "r");
    if (!f) return;
    static int raw_of[8][4096], mv_of[8][4096];
    int rows = 0;
    char line[256], version[120] = "";
    while (fgets(line, sizeof line, f)) {
        if (line[0] == '#') { if (!version[0] && sscanf(line, "# arduino-esp32 %100[^,]", version) != 1) version[0] = 0; continue; }
        int r, m[8];
        if (sscanf(line, "%d,%d,%d,%d,%d,%d,%d,%d,%d", &r, &m[0], &m[1], &m[2], &m[3], &m[4], &m[5], &m[6], &m[7]) != 9 || r < 0 || r > 4095) continue;
        for (int c = 0; c < 8; c++) { raw_of[c][rows] = r; mv_of[c][rows] = m[c]; }
        rows++;
    }
    fclose(f);
    if (rows != 4096) return;
    for (int c = 0; c < 8; c++) {
        int n = 0;
        for (int i = 0; i < rows;) {
            if (mv_of[c][i] < 0) { i++; continue; }
            int j = i; double sum = 0;
            while (j < rows && mv_of[c][j] == mv_of[c][i]) sum += raw_of[c][j++];
            if (n > 0 && mv_of[c][i] <= tbl_mv[c][n - 1]) { i = j; continue; }   // no creciente: se salta (no pasa con el ajuste del IDF)
            tbl_mv[c][n] = mv_of[c][i]; tbl_raw[c][n] = sum / (j - i); n++;
            i = j;
        }
        tbl_n[c] = n;
    }
    snprintf(tbl_desc, sizeof tbl_desc, "arduino-esp32 %s medida con barrido_adc, vref 1100", version[0] ? version : "?");
}

// La cuenta (sin redondear) que da mv por la columna c; < 0 si la columna no tiene tabla.
static double adc_inverse(int c, double mv) {
    int n = tbl_n[c];
    if (n < 2) return -1;
    if (mv <= tbl_mv[c][0]) return 0;
    if (mv >= tbl_mv[c][n - 1]) return 4095;
    int lo = 0, hi = n - 1;
    while (hi - lo > 1) { int mid = (lo + hi) / 2; if (tbl_mv[c][mid] <= mv) lo = mid; else hi = mid; }
    double f = (mv - tbl_mv[c][lo]) / (tbl_mv[c][hi] - tbl_mv[c][lo]);
    return tbl_raw[c][lo] + f * (tbl_raw[c][hi] - tbl_raw[c][lo]);
}

static int hk_adc_convert(int unit, int ch, int atten, int64_t now) {
    int row = unit == 1 ? ch : 8 + ch;
    if (ch < 0 || (unit == 1 && ch > 7) || (unit == 2 && ch > 9) || atten < 0 || atten > 3) return 0;
    uint64_t t0 = rd64(ana + A_T0_NS); uint32_t dt = rd32(ana + A_DT_NS), count = rd32(ana + A_COUNT);
    double x = ((double)now - (double)t0) / dt;
    uint32_t i = x <= 0 ? 0 : (uint32_t)x;
    if (i >= count - 1) i = count - 2;
    double f = x - i;
    int32_t u0 = (int32_t)rd32(ana + A_DATA + 4 * (row * analog_max + i)), u1 = (int32_t)rd32(ana + A_DATA + 4 * (row * analog_max + i + 1));
    int raw;
    double uv = 0;
    n_adc++;
    if (u0 == ANALOG_AIR || u1 == ANALOG_AIR) {
        raw = (int)(xoshiro() % 4096);
        if (!(air_notice & (1u << row))) {
            air_notice |= 1u << row;
            static const int gp[18] = { 36, 37, 38, 39, 32, 33, 34, 35, 4, 0, 2, 15, 13, 12, 14, 27, 25, 26 };
            char txt[128];
            int n = snprintf(txt, sizeof txt, "ADC%d canal %d (G%d) al aire: la lectura es aleatoria", unit, ch, gp[row]);
            emit((uint64_t)now, K_NOTICE, 1 | (uint32_t)gp[row] << 8, txt, (unsigned)n);
        }
    } else {
        uv = u0 + f * ((double)u1 - u0);
        double mv = uv / 1000.0;
        double xr = adc_inverse((unit - 1) * 4 + atten, mv);
        if (xr < 0) xr = (mv - adc_b[atten]) * 65536.0 / adc_a[atten];
        if (adc_noise > 0) xr += adc_noise * gauss();
        xr = nearbyint(xr);   // redondeo a par con el modo por omisión
        raw = xr < 0 ? 0 : xr > 4095 ? 4095 : (int)xr;
    }
    if (ld32_acq(cw + W_FLAGS) & WF_TRACE_ADC || trace_adc) {
        uint8_t p[16] = {0};
        wr32(p, (uint32_t)(int32_t)uv);
        emit((uint64_t)now, K_ADC_CONV, (uint32_t)row | (uint32_t)atten << 8 | (uint32_t)raw << 16, p, sizeof p);
    }
    return raw;
}

// ---------------------------------------------------------------- entradas W2M
static uint8_t *inq; static size_t inq_n, inq_off;    // registros W2M copiados, aún sin aplicar
typedef struct { uint64_t t[UART_RX_MAX * 4]; uint8_t b[UART_RX_MAX * 4]; unsigned head, n; } rx_fifo;
static rx_fifo rx[3];
static int initial_level[40];

static void read_w2m(void) {
    uint64_t head = ld_acq(cw + W_W2M_HEAD), last_t = run_t0;
    if (head < w2m_tail || head - w2m_tail > w2m.cap) die(ERR_W2M_MALFORMED, "W2M: cabeza incoherente");
    while (w2m_tail < head) {
        uint32_t pos = (uint32_t)(w2m_tail & (w2m.cap - 1));
        if (head - w2m_tail < REC_HDR) die(ERR_W2M_MALFORMED, "W2M: registro cortado");
        const volatile uint8_t *r = w2m.base + pos;
        uint64_t t = rd64(r); uint16_t kind = rd16(r + 8), bytes = rd16(r + 10); uint32_t a = rd32(r + 12);
        char why[160] = "";
        if (bytes < REC_HDR || bytes % 16 || (kind != K_PAD && bytes > REC_MAX) || bytes > head - w2m_tail || pos + bytes > w2m.cap)
            snprintf(why, sizeof why, "W2M: registro de %u bytes inválido", bytes);
        else if (kind != K_PAD && (t < last_t || (int64_t)t < run_t0 || (int64_t)t >= target_ns))
            snprintf(why, sizeof why, "W2M: sello %llu fuera de la corrida [%lld, %lld) o hacia atrás", (unsigned long long)t, (long long)run_t0, (long long)target_ns);
        else if (kind == K_PIN_LEVEL && ((a & 0xFF) > 39 || bytes != 16))
            snprintf(why, sizeof why, "W2M: PIN_LEVEL con GPIO %u", a & 0xFF);
        else if (kind == K_UART_RX && ((a & 0xFF) > 2 || ((a >> 8) & 0xFFF) < 1 || ((a >> 8) & 0xFFF) > UART_RX_MAX || bytes != rec_round(REC_HDR + ((a >> 8) & 0xFFF))))
            snprintf(why, sizeof why, "W2M: UART_RX incoherente");
        else if (kind == K_EN_LEVEL && bytes != 16)
            snprintf(why, sizeof why, "W2M: EN_LEVEL incoherente");
        else if (kind == K_DEBUG && !((a == DBG_BREAK && bytes == 16) || (a == DBG_PIN_MASKS && bytes == 32)))
            snprintf(why, sizeof why, "W2M: DEBUG incoherente");
        else if (kind == K_BUS_PINS && !((a == BUS_ONEWIRE || a == BUS_SPI_CS) && bytes == 32))
            snprintf(why, sizeof why, "W2M: BUS_PINS incoherente");
        else if (kind == K_NET_RX && (a != 0 || bytes < REC_HDR + NET_HDR + 16 || rd32(r + REC_HDR + 4) < 14 || rd32(r + REC_HDR + 4) > NET_MAX ||
                                      bytes != rec_round(REC_HDR + NET_HDR + rd32(r + REC_HDR + 4))))
            snprintf(why, sizeof why, "W2M: NET_RX incoherente");
        if (why[0]) die(ERR_W2M_MALFORMED, why);
        if (kind == K_PIN_LEVEL || kind == K_UART_RX || kind == K_EN_LEVEL || kind == K_DEBUG || kind == K_BUS_PINS || kind == K_NET_RX) {
            if (inq_off && inq_off == inq_n) inq_off = inq_n = 0;
            if (inq_n + bytes > 4 * (size_t)w2m.cap) { memmove(inq, inq + inq_off, inq_n - inq_off); inq_n -= inq_off; inq_off = 0; }
            if (inq_n + bytes > 4 * (size_t)w2m.cap) die(ERR_W2M_MALFORMED, "W2M: demasiadas entradas sin aplicar");
            memcpy(inq + inq_n, (const void *)r, bytes); inq_n += bytes;
            last_t = t;
        } else if (kind != K_PAD) {
            n_unknown++;
            last_t = t;
        }
        w2m_tail += bytes;
    }
    st_rel(cm + M_W2M_TAIL, w2m_tail);
}

static void apply_inputs(int64_t now) {
    while (inq_off < inq_n && (int64_t)rd64(inq + inq_off) <= now) {
        uint8_t *r = inq + inq_off;
        uint64_t t = rd64(r); uint16_t kind = rd16(r + 8), bytes = rd16(r + 10); uint32_t a = rd32(r + 12);
        if (kind == K_PIN_LEVEL) {
            int g = (int)(a & 0xFF), lv = (a >> 8) & 1;
            if (t == 0) initial_level[g] = lv;
            if (!((ow_mask >> g) & 1)) q_set_pin(g + 1, lv);   // en 1-Wire la entrada la pone el módulo
            if (t > 0) pin_break(g, last_in[g], lv);
            last_in[g] = lv;
        } else if (kind == K_UART_RX) {
            int u = (int)(a & 0xFF); unsigned n = (a >> 8) & 0xFFF;
            uint32_t baud = *q_internals(INTERNAL_UART0_BAUD + u);
            if (!baud) baud = 115200;
            uint64_t frame = (uint64_t)((10e9 + baud / 2) / baud);
            rx_fifo *f = &rx[u];
            if (f->n + n > sizeof f->b) die(ERR_W2M_MALFORMED, "W2M: UART_RX más rápida que la línea");
            for (unsigned i = 0; i < n; i++) {
                unsigned k = (f->head + f->n) % sizeof f->b;
                f->t[k] = t + i * frame; f->b[k] = r[REC_HDR + i]; f->n++;
            }
        } else if (kind == K_EN_LEVEL) {
            int lv = (int)(a & 1);
            if (en_level == 0 && lv == 1) { InterlockedExchange(&en_reset_pending, 1); q_reset_request(SHUTDOWN_CAUSE_HOST_QMP_SYSTEM_RESET); }
            en_level = lv;
        } else if (kind == K_DEBUG) {
            if (a == DBG_BREAK) u_debug_break();
            else { break_fall = rd64(r + REC_HDR); break_rise = rd64(r + REC_HDR + 8); }
        } else if (kind == K_NET_RX) {
            if (u_net_rx) u_net_rx(r + REC_HDR + NET_HDR, rd32(r + REC_HDR + 4), (int)(int32_t)rd32(r + REC_HDR));
        } else if (kind == K_BUS_PINS) {
            uint64_t m = rd64(r + REC_HDR) & ((1ull << 40) - 1);
            if (a == BUS_SPI_CS) spi_cs_mask = m;
            else {
                uint64_t added = m & ~ow_mask;
                ow_mask = m;
                for (int g = 0; g < 40; g++)
                    if ((added >> g) & 1) { ow_low[g] = out_level(pin_cache[g]) == 0; ow_in[g] = -1; ow_refresh(g, (int64_t)t); }
            }
        }
        inq_off += bytes;
    }
    for (int u = 0; u < 3; u++) {
        rx_fifo *f = &rx[u];
        while (f->n && (int64_t)f->t[f->head] <= now) {
            if (u_uart_can_rx(u) > 0) q_uart_rx(u, &f->b[f->head], 1);
            else rx_dropped[u]++;
            f->head = (f->head + 1) % sizeof f->b; f->n--;
        }
    }
}

static int64_t next_input(void) {
    int64_t t = INT64_MAX;
    if (inq_off < inq_n) t = (int64_t)rd64(inq + inq_off);
    for (int u = 0; u < 3; u++) if (rx[u].n && (int64_t)rx[u].t[rx[u].head] < t) t = (int64_t)rx[u].t[rx[u].head];
    return t;
}

// ---------------------------------------------------------------- la parada (hilo de la vCPU)
static void publish_stats(void) {
    wr64(st + S_INSTRUCTIONS, u_instr()); wr64(st + S_RUNS, n_runs); wr64(st + S_INTERNAL_STOPS, n_internal);
    wr64(st + S_CALLS, n_calls); wr64(st + S_ADC_CONVERSIONS, n_adc); wr64(st + S_M2W_FULL_ENDS, n_full);
    wr64(st + S_UNKNOWN_RECORDS, n_unknown); wr64(st + S_WAIT_WALL_NS, wait_wall_ns); wr64(st + S_IDLE_VIRTUAL_NS, (uint64_t)u_idle());
    for (int u = 0; u < 3; u++) { wr32(st + S_UART_BAUD + 4 * u, *q_internals(INTERNAL_UART0_BAUD + u)); wr32(st + S_UART_RX_DROPPED + 4 * u, (uint32_t)rx_dropped[u]); }
    for (int g = 0; g < 40; g++) wr32(pins + 4 * g, pin_exists(g) ? pin_cache[g] : 0xFFFFFFFFu);
}

static void send_open_result(void) {
    char out[600];
    snprintf(out, sizeof out,
             "{\"type\":\"result\",\"id\":%lld,\"value\":{\"layoutMinor\":%d,\"module\":\"%s\",\"qemu\":\"%s\",\"fork\":\"%s\","
             "\"patches\":\"%s\",\"stopGranularityNs\":%lld,\"adcTable\":\"%s\",\"i2cStretch\":%s}}",
             (long long)open_id, layout_minor, MODULE_VERSION, QEMU_VERSION, FORK_COMMIT, UNICOMP_PARCHES, (long long)gran, tbl_desc,
             u_i2c_stretch ? "true" : "false");
    send_json(out);
    InterlockedExchange(&open_answered, 1);
}

// El latido (§2.4.6) lo sube la vCPU en cada parada: si QEMU se cuelga (la vCPU no llega a la parada), el mundo lo ve.
static void beat(void) { wr64(cm + M_HEARTBEAT, rd64(cm + M_HEARTBEAT) + 1); }

static void hk_stop_wait(int64_t now) {
    beat();
    if (closing || en_reset_pending) { Sleep(1); return; }
    if (now < target_ns && !cut_pending) { n_internal++; return; }
    // fin de la corrida run_k + 1 (o barrera 0)
    EnterCriticalSection(&m2w_cs);
    uart_close_upto((uint64_t)now);
    LeaveCriticalSection(&m2w_cs);
    end_reason = cut_pending && now < target_ns ? 1 : 0;
    if (end_reason) n_full++;
    cut_pending = 0;
    if (barrier0_done) done_k = cur_k;
    n_runs = done_k;
    publish_stats();
    st_rel(cm + M_M2W_HEAD, m2w_head);
    wr64(cm + M_REACHED_NS, (uint64_t)now);
    wr32(cm + M_END_REASON, (uint32_t)end_reason);
    xchg32(cm + M_STATE, ST_BARRIER);
    xchg64(cm + M_DONE_SEQ, done_k);
    if (!barrier0_done) { barrier0_done = 1; send_open_result(); }
    notify_world();
    uint64_t w0 = wall_ns();
    wait_world(cond_run, NULL);
    wait_wall_ns += wall_ns() - w0;
    if (closing) return;
    cur_k = done_k + 1;
    xchg32(cm + M_STATE, ST_RUNNING);
    if (ovf_n) {   // lo que no cupo en la corrida cortada, ahora que el mundo consumió M2W
        EnterCriticalSection(&m2w_cs);
        uint64_t tail = ld_acq(cw + W_M2W_TAIL);
        while (ovf_n) {
            uint16_t b = rd16(ovf + 10);
            if (!ring_put(&m2w, &m2w_head, tail, ovf, b)) break;
            memmove(ovf, ovf + b, ovf_n - b); ovf_n -= b;
        }
        LeaveCriticalSection(&m2w_cs);
    }
    int64_t t = (int64_t)rd64(cw + W_TARGET_NS);
    if (t <= now || t % gran) {
        char m[160];
        snprintf(m, sizeof m, "objetivo inválido: %lld ns con el micro en %lld (debe ser mayor y múltiplo de %lld)", (long long)t, (long long)now, (long long)gran);
        die(ERR_TARGET, m);
    }
    run_t0 = now; target_ns = t;
    read_w2m();
    uint64_t t0 = rd64(ana + A_T0_NS); uint32_t dt = rd32(ana + A_DT_NS), count = rd32(ana + A_COUNT);
    if (!dt || count < 2 || count > analog_max || (int64_t)t0 > now || (double)t0 + (double)(count - 1) * dt < (double)t)
        die(ERR_ANALOG_COVERAGE, "la pista analógica no cubre la corrida");
}

static void hk_stop_apply(int64_t now) {
    beat();
    if (closing || en_reset_pending) { u_set_stop(now); return; }
    apply_inputs(now);
    if (en_reset_pending) { u_set_stop(now); return; }   // ni una instrucción más hasta que QEMU reinicie
    if (!strap_done) {
        strap_done = 1;   // registro de arranque desde G0, G2, G4, G5, G12 y G15 antes de la primera instrucción
        uint32_t s = (uint32_t)initial_level[5] | (uint32_t)initial_level[15] << 1 | (uint32_t)initial_level[4] << 2 |
                     (uint32_t)initial_level[2] << 3 | (uint32_t)initial_level[0] << 4 | (uint32_t)initial_level[12] << 5;
        u_set_strap(s);
    }
    for (int g = 0; g < 40; g++) if ((ow_mask >> g) & 1) ow_refresh(g, now);
    int64_t next = next_input(), ow = ow_next(now);
    if (ow < next) next = ow;
    if (next > target_ns) next = target_ns;
    uint64_t used = m2w_head - ld_acq(cw + W_M2W_TAIL);
    if (m2w.cap - used < 2 * REC_MAX || ovf_n) { cut_pending = 1; next = now; }   // M2W sin sitio: corte anticipado
    cur_stop = next < now ? now : next;
    u_set_stop(cur_stop);
}

// La VM parada por gdb (un punto de parada, un paso, la conexión) o en marcha otra vez (bucle principal de QEMU). Parado
// por el depurador, el mundo espera congelado sin darlo por colgado (state = 3, §2.4.6); el instante va en haltedNs.
static void hk_run_state(int running, int64_t now) {
    if (!cm || closing) return;
    if (running) { __atomic_compare_exchange_n((volatile uint32_t *)(cm + M_STATE), &(uint32_t){ ST_DEBUG }, ST_RUNNING, 0, __ATOMIC_SEQ_CST, __ATOMIC_SEQ_CST); return; }
    wr64(cm + M_HALTED_NS, (uint64_t)now);
    uint32_t expected = ST_RUNNING;
    if (__atomic_compare_exchange_n((volatile uint32_t *)(cm + M_STATE), &expected, ST_DEBUG, 0, __ATOMIC_SEQ_CST, __ATOMIC_SEQ_CST)) notify_world();
}

// ESP-NOW (parche 0010): la trama que el invitado manda (o el ACK que contesta) sale al mundo con el instante virtual en que el
// controlador la entrega a la radio; el concentrador de Unicomp decide quién la oye, con qué RSSI y cuándo.
static void hk_net_tx(const uint8_t *frame, int len, int64_t now) {
    if (len < 14 || len > NET_MAX) return;
    uint8_t p[NET_HDR + NET_MAX] = {0};
    wr32(p, 0); wr32(p + 4, (uint32_t)len);
    memcpy(p + NET_HDR, frame, (size_t)len);
    emit((uint64_t)now, K_NET_TX, 0, p, NET_HDR + (unsigned)len);
}

static UnicompHooks hooks = { sizeof(UnicompHooks), hk_stop_wait, hk_stop_apply, hk_adc_convert, hk_pad_changed, hk_ledc_changed, hk_reset, hk_run_state,
                              hk_unimp, hk_net_tx };

// ---------------------------------------------------------------- hilo de control
static void request_close(void) {
    if (InterlockedExchange(&closing, 1)) return;
    if (cm) { xchg32(cm + M_STATE, ST_CLOSING); SetEvent(ev_micro); }
    if (q_shutdown_request) q_shutdown_request(SHUTDOWN_CAUSE_HOST_UI);
}

// Atiende un mensaje del editor. Devuelve 0 si hay que cerrar.
static int on_message(const jnode *m, int (*on_invoke)(const jnode *)) {
    const jnode *type = json_get(m, "type");
    if (!type || type->type != J_STRING) { send_error(0, "malformed", "Falta «type»."); return -1; }
    const char *t = type->str;
    if (!strcmp(t, "ping")) {
        const jnode *id = json_get(m, "id");
        if (!id || id->type != J_NUMBER || !id->is_int) { send_error(0, "malformed", "«ping» sin id entero."); return -1; }
        char out[96]; snprintf(out, sizeof out, "{\"type\":\"pong\",\"id\":%lld}", (long long)id->i64);
        send_json(out);
        return 1;
    }
    if (!strcmp(t, "shutdown")) return 0;
    if (!strcmp(t, "cancel")) return 1;   // open no es cancelable; un cancel de algo que no existe se ignora
    if (!strcmp(t, "invoke")) {
        const jnode *id = json_get(m, "id"), *fn = json_get(m, "function");
        if (!id || id->type != J_NUMBER || !id->is_int || id->i64 <= 0 || !fn || fn->type != J_STRING || !json_is_identifier(fn->str)) {
            send_error(0, "malformed", "Mensaje «invoke» inválido."); return -1;
        }
        return on_invoke(m);
    }
    if (!strcmp(t, "hello")) { send_error(0, "malformed", "«hello» repetido."); return -1; }
    if (json_is_identifier(t) && strcmp(t, "welcome") && strcmp(t, "result") && strcmp(t, "error") && strcmp(t, "progress") &&
        strcmp(t, "pong") && strcmp(t, "log")) return 1;   // tipo futuro: se salta
    char msg[160]; snprintf(msg, sizeof msg, "El editor no manda «%.60s».", t);
    send_error(0, "malformed", msg);
    return -1;
}

static int invoke_after_open(const jnode *m) {
    const jnode *id = json_get(m, "id"), *fn = json_get(m, "function");
    if (!strcmp(fn->str, "open")) send_error(id->i64, "invalid-parameters", "El micro ya está abierto: «open» va una sola vez por proceso.");
    else { char msg[160]; snprintf(msg, sizeof msg, "El módulo no tiene la función «%s».", fn->str); send_error(id->i64, "unknown-function", msg); }
    return 1;
}

static DWORD WINAPI control_thread(void *p) {
    (void)p;
    for (;;) {
        size_t n; int clean;
        char *b = recv_frame(&n, &clean, INFINITE);
        if (!b) break;
        char err[200];
        jnode *m = json_parse(b, n, err, sizeof err);
        free(b);
        if (!m) { char msg[260]; snprintf(msg, sizeof msg, "JSON inválido: %s.", err); send_error(0, "malformed", msg); break; }
        int r = on_message(m, invoke_after_open);
        json_free(m);
        if (r <= 0) break;
    }
    request_close();
    return 0;
}

// ---------------------------------------------------------------- open
typedef struct { char region[160], ev_m[160], ev_w[160], flash[MAX_PATH * 3]; int64_t region_bytes, major, minor, shift; uint8_t mac[6];
                 char netargs[2048]; char wifi_password[160]; char wifi_ssid[80]; int64_t gdb_port, ack_timeout_ms; } open_params;

static const jnode *field(const jnode *o, const char *k, jtype t, char *why, size_t wn) {
    const jnode *v = json_get(o, k);
    if (!v || (v->type != t && !(t == J_TRUE && v->type == J_FALSE))) { snprintf(why, wn, "Falta «%s» o no es del tipo esperado.", k); return NULL; }
    return v;
}

static int valid_region_name(const char *s) {
    size_t n = strlen(s);
    if (n < 1 || n > 128) return 0;
    for (size_t i = 0; i < n; i++) { char c = s[i]; if (!((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '.' || c == '-' || c == '_')) return 0; }
    return 1;
}

static int int_field(const jnode *o, const char *k, int64_t lo, int64_t hi, int64_t *out, char *why, size_t wn) {
    const jnode *v = field(o, k, J_NUMBER, why, wn);
    if (!v) return 0;
    if (!v->is_int || v->i64 < lo || v->i64 > hi) { snprintf(why, wn, "«%s» fuera de rango (%lld a %lld).", k, (long long)lo, (long long)hi); return 0; }
    *out = v->i64;
    return 1;
}

static int parse_open(const jnode *p, open_params *o, char *why, size_t wn) {
    const jnode *v;
    if (!p || p->type != J_OBJECT) { snprintf(why, wn, "Faltan los parámetros de «open»."); return 0; }
    if (!int_field(p, "layoutMajor", 0, 65535, &o->major, why, wn) || !int_field(p, "layoutMinor", 0, 65535, &o->minor, why, wn)) return 0;
    if (!(v = field(p, "region", J_STRING, why, wn))) return 0;
    if (!valid_region_name(v->str)) { snprintf(why, wn, "Nombre de región inválido."); return 0; }
    snprintf(o->region, sizeof o->region, "%s", v->str);
    if (!int_field(p, "regionBytes", 1, 1 << 30, &o->region_bytes, why, wn)) return 0;
    if (!(v = field(p, "eventMicro", J_STRING, why, wn)) || !valid_region_name(v->str)) { if (!why[0]) snprintf(why, wn, "«eventMicro» inválido."); return 0; }
    snprintf(o->ev_m, sizeof o->ev_m, "%s", v->str);
    if (!(v = field(p, "eventWorld", J_STRING, why, wn)) || !valid_region_name(v->str)) { if (!why[0]) snprintf(why, wn, "«eventWorld» inválido."); return 0; }
    snprintf(o->ev_w, sizeof o->ev_w, "%s", v->str);
    if (!(v = field(p, "flash", J_STRING, why, wn))) return 0;
    if (v->len >= sizeof o->flash || strlen(v->str) != v->len) { snprintf(why, wn, "«flash» inválido."); return 0; }
    snprintf(o->flash, sizeof o->flash, "%s", v->str);
    if (!int_field(p, "icountShift", 0, 10, &o->shift, why, wn)) return 0;
    if (!(v = field(p, "seed", J_STRING, why, wn))) return 0;
    {
        const char *s = v->str; char *e;
        if (strncmp(s, "0x", 2) || strlen(s) < 3 || strlen(s) > 18) { snprintf(why, wn, "«seed» debe ser un u64 en hexadecimal («0x…»)."); return 0; }
        seed = strtoull(s + 2, &e, 16);
        if (*e) { snprintf(why, wn, "«seed» debe ser un u64 en hexadecimal («0x…»)."); return 0; }
    }
    if (!(v = field(p, "mac", J_STRING, why, wn))) return 0;
    {
        unsigned b[6]; char extra;
        if (sscanf(v->str, "%2x:%2x:%2x:%2x:%2x:%2x%c", &b[0], &b[1], &b[2], &b[3], &b[4], &b[5], &extra) != 6 || strlen(v->str) != 17) {
            snprintf(why, wn, "«mac» debe ser XX:XX:XX:XX:XX:XX."); return 0;
        }
        for (int i = 0; i < 6; i++) o->mac[i] = (uint8_t)b[i];
    }
    int64_t vref;
    if (!int_field(p, "adcVrefMv", 0, 10000, &vref, why, wn)) return 0;
    if (vref != 1100) { snprintf(why, wn, "Solo se admite adcVrefMv = 1100 (la tabla del ADC es para ese valor)."); return 0; }
    if (!(v = field(p, "adcNoiseCounts", J_NUMBER, why, wn))) return 0;
    if (!(v->num >= 0) || v->num > 4096) { snprintf(why, wn, "«adcNoiseCounts» debe ser ≥ 0."); return 0; }
    adc_noise = v->num;
    if (!(v = field(p, "traceAdc", J_TRUE, why, wn))) return 0;
    trace_adc = v->type == J_TRUE;
    const jnode *net = field(p, "network", J_OBJECT, why, wn);
    if (!net) return 0;
    if (!(v = field(net, "mode", J_STRING, why, wn))) return 0;
    int internet = !strcmp(v->str, "internet");
    if (!internet && strcmp(v->str, "isolated") && strcmp(v->str, "forward")) { snprintf(why, wn, "«network.mode» debe ser isolated, forward o internet."); return 0; }
    // ipv6=off: SLIRP manda anuncios de router IPv6 a intervalos de su g_rand sin semilla, que el invitado recibe en instantes
    // distintos en cada corrida (rompían el determinismo); el firmware del ESP32 no usa IPv6.
    size_t k = (size_t)snprintf(o->netargs, sizeof o->netargs, "user,model=esp32_wifi,net=192.168.4.0/24,ipv6=off%s", internet ? "" : ",restrict=on");
    // La clave WPA2 del softAP del firmware (parche 0003): con ella la estación del PC hace el saludo de 4 vías.
    const jnode *pw = json_get(net, "softApPassword");
    if (pw) {
        if (pw->type != J_STRING || pw->len < 8 || pw->len > 63 || strlen(pw->str) != pw->len) {
            snprintf(why, wn, "«network.softApPassword» debe tener de 8 a 63 caracteres."); return 0;
        }
        size_t k2 = 0;
        for (const char *c = pw->str; *c; c++) {
            if ((unsigned char)*c < 0x20 || (unsigned char)*c > 0x7e) { snprintf(why, wn, "«network.softApPassword» solo admite ASCII imprimible."); return 0; }
            if (*c == ',') o->wifi_password[k2++] = ',';   // la coma se dobla en las opciones de QEMU
            o->wifi_password[k2++] = *c;
        }
        o->wifi_password[k2] = 0;
    }
    // La red Wi-Fi del montaje (parche 0010): la única que ve la estación del invitado.
    const jnode *ss = json_get(net, "ssid");
    if (ss) {
        if (ss->type != J_STRING || ss->len < 1 || ss->len > 32 || strlen(ss->str) != ss->len) {
            snprintf(why, wn, "«network.ssid» debe tener de 1 a 32 caracteres."); return 0;
        }
        size_t k2 = 0;
        for (const char *c = ss->str; *c; c++) {
            if ((unsigned char)*c < 0x20 || (unsigned char)*c > 0x7e) { snprintf(why, wn, "«network.ssid» solo admite ASCII imprimible."); return 0; }
            if (*c == ',') o->wifi_ssid[k2++] = ',';
            o->wifi_ssid[k2++] = *c;
        }
        o->wifi_ssid[k2] = 0;
    }
    o->ack_timeout_ms = 0;
    if (json_get(net, "ackTimeoutMs") && !int_field(net, "ackTimeoutMs", 1, 10000, &o->ack_timeout_ms, why, wn)) return 0;
    const jnode *fw = json_get(net, "forwards");
    if (fw && fw->type != J_ARRAY) { snprintf(why, wn, "«network.forwards» debe ser una lista."); return 0; }
    int nf = 0;
    for (const jnode *f = fw ? fw->child : NULL; f; f = f->next) {
        int64_t h, g;
        if (++nf > 16) { snprintf(why, wn, "Como mucho 16 reenvíos."); return 0; }
        if (f->type != J_OBJECT || !int_field(f, "host", 1, 65535, &h, why, wn) || !int_field(f, "guest", 1, 65535, &g, why, wn)) { if (!why[0]) snprintf(why, wn, "Reenvío inválido."); return 0; }
        k += (size_t)snprintf(o->netargs + k, sizeof o->netargs - k, ",hostfwd=tcp:127.0.0.1:%lld-192.168.4.1:%lld", (long long)h, (long long)g);
    }
    // Aislada y sin reenvíos, la Wi-Fi va a un concentrador sin nadie más, sin SLIRP: el bucle principal de QEMU entrega a
    // destiempo paquetes propios de SLIRP (según el reloj de pared), y sin él la traza es determinista (§2.4.2).
    if (!strcmp(v->str, "isolated") && nf == 0) snprintf(o->netargs, sizeof o->netargs, "hubport,hubid=0,model=esp32_wifi");
    // La MAC de la tarjeta es la del eFuse (parche 0010): ESP-NOW compara con ella el origen y el destino de cada trama.
    snprintf(o->netargs + strlen(o->netargs), sizeof o->netargs - strlen(o->netargs), ",mac=%02x:%02x:%02x:%02x:%02x:%02x", o->mac[0], o->mac[1], o->mac[2], o->mac[3], o->mac[4], o->mac[5]);
    // Depurador (F3, layout 1.1): el gdbstub de QEMU en 127.0.0.1:gdbPort; gdb se conecta con la VM en la barrera.
    const jnode *dbg = json_get(p, "debug");
    if (dbg) {
        if (dbg->type != J_OBJECT) { snprintf(why, wn, "«debug» debe ser un objeto."); return 0; }
        if (!int_field(dbg, "gdbPort", 1024, 65535, &o->gdb_port, why, wn)) return 0;
    }
    return 1;
}

// Los eFuse de módulos que ya no corren (matados antes de borrar el suyo): <pid>.efuse sin un proceso vivo con ese pid.
static void delete_orphan_efuses(const char *dir) {
    char pattern[MAX_PATH + 48], path[MAX_PATH + 300];
    WIN32_FIND_DATAA fd;
    snprintf(pattern, sizeof pattern, "%s\\*.efuse", dir);
    HANDLE f = FindFirstFileA(pattern, &fd);
    if (f == INVALID_HANDLE_VALUE) return;
    do {
        char *end;
        unsigned long pid = strtoul(fd.cFileName, &end, 10);
        if (strcmp(end, ".efuse") || pid == GetCurrentProcessId()) continue;
        HANDLE p = OpenProcess(SYNCHRONIZE, FALSE, (DWORD)pid);
        int alive = p && WaitForSingleObject(p, 0) == WAIT_TIMEOUT;
        if (p) CloseHandle(p);
        if (alive) continue;
        snprintf(path, sizeof path, "%s\\%s", dir, fd.cFileName);
        DeleteFileA(path);
    } while (FindNextFileA(f, &fd));
    FindClose(f);
}

// eFuse de 124 B: la MAC de fábrica con su CRC8 y ADC_VREF = 1100 mV (como tools\qemu-anfitrion\efuse.py).
static int write_efuse(const uint8_t mac[6]) {
    uint8_t e[124] = {0}, c = 0;
    for (int i = 0; i < 6; i++) { e[4 + i] = mac[5 - i]; c ^= mac[i]; for (int b = 0; b < 8; b++) c = (c & 1) ? (uint8_t)((c >> 1) ^ 0x8C) : (uint8_t)(c >> 1); }
    e[10] = c;
    e[17] = 0x10;
    char dir[MAX_PATH + 32];
    GetTempPathA(MAX_PATH, dir);
    strcat(dir, "unicomp-mcu-esp32");
    CreateDirectoryA(dir, NULL);
    delete_orphan_efuses(dir);
    snprintf(efuse_path, sizeof efuse_path, "%s\\%lu.efuse", dir, GetCurrentProcessId());
    FILE *f = fopen(efuse_path, "wb");
    if (!f) return 0;
    int ok = fwrite(e, 1, sizeof e, f) == sizeof e;
    return fclose(f) == 0 && ok;
}

static int check_layout(char *why, size_t wn, const open_params *o) {
    uint32_t off[9], sz[9];
    if (rd32(R + HDR_MAGIC) != UC_MAGIC) { snprintf(why, wn, "La región no empieza con «UCMS»."); return 0; }
    if (rd16(R + HDR_MAJOR) != UC_LAYOUT_MAJOR || o->major != UC_LAYOUT_MAJOR) { snprintf(why, wn, "Layout %u.x; el módulo habla el 1.x.", rd16(R + HDR_MAJOR)); return 0; }
    if (rd16(R + HDR_MINOR) > UC_LAYOUT_MINOR || o->minor != rd16(R + HDR_MINOR)) { snprintf(why, wn, "Layout menor %u; el módulo llega al %d.", rd16(R + HDR_MINOR), UC_LAYOUT_MINOR); return 0; }
    uint32_t total = rd32(R + HDR_REGION_BYTES);
    if ((int64_t)total != o->region_bytes) { snprintf(why, wn, "regionBytes no coincide con la cabecera."); return 0; }
    analog_max = rd32(R + HDR_ANALOG_MAX_SAMPLES);
    static const int ho[9] = { HDR_OFF_CTRL_W, HDR_OFF_CTRL_M, HDR_OFF_CALL_REQ, HDR_OFF_CALL_RSP, HDR_OFF_STATS, HDR_OFF_PINS, HDR_OFF_ANALOG, HDR_OFF_W2M, HDR_OFF_M2W };
    for (int i = 0; i < 9; i++) off[i] = rd32(R + ho[i]);
    sz[0] = sz[1] = sz[2] = sz[3] = 0x40; sz[4] = sz[5] = 0x100;
    sz[6] = rd32(R + HDR_ANALOG_BYTES); sz[7] = rd32(R + HDR_W2M_BYTES); sz[8] = rd32(R + HDR_M2W_BYTES);
    if (rd32(R + HDR_ANALOG_PINS) != ANALOG_PINS || analog_max < 2 || (uint64_t)sz[6] < 0x40 + (uint64_t)ANALOG_PINS * analog_max * 4) { snprintf(why, wn, "La pista analógica no cuadra."); return 0; }
    if (sz[7] < 16384 || (sz[7] & (sz[7] - 1)) || sz[8] < 65536 || (sz[8] & (sz[8] - 1))) { snprintf(why, wn, "W2M y M2W deben ser potencias de dos de al menos 16 y 64 KiB."); return 0; }
    for (int i = 0; i < 9; i++) {
        if ((uint64_t)off[i] + sz[i] > total || off[i] < 0x100 || (i < 6 && off[i] % 64)) { snprintf(why, wn, "Sección %d fuera de la región o desalineada.", i); return 0; }
        for (int j = 0; j < i; j++)
            if (off[i] < off[j] + sz[j] && off[j] < off[i] + sz[i]) { snprintf(why, wn, "Las secciones %d y %d se solapan.", j, i); return 0; }
    }
    cw = R + off[0]; cm = R + off[1]; creq = R + off[2]; crsp = R + off[3]; st = R + off[4]; pins = R + off[5]; ana = R + off[6];
    w2m.base = R + off[7]; w2m.cap = sz[7]; m2w.base = R + off[8]; m2w.cap = sz[8];
    return 1;
}

static void *sym(HMODULE m, const char *n) {
    void *p = (void *)GetProcAddress(m, n);
    if (!p) { fprintf(stderr, "unicomp-mcu-esp32: falta %s en libqemu-xtensa.dll\n", n); }
    return p;
}

static int load_qemu(const char *dir, char *why, size_t wn) {
    char dll[MAX_PATH];
    snprintf(dll, sizeof dll, "%s\\libqemu-xtensa.dll", dir);
    SetDllDirectoryA(dir);
    HMODULE m = LoadLibraryA(dll);
    if (!m) { snprintf(why, wn, "No se pudo cargar libqemu-xtensa.dll (error %lu).", GetLastError()); return 0; }
    void **slots[] = { (void **)&q_init, (void **)&q_main_loop, (void **)&q_cleanup, (void **)&q_register_cb, (void **)&q_set_pin,
        (void **)&q_uart_rx, (void **)&q_internals, (void **)&q_shutdown_request, (void **)&q_reset_request, (void **)&u_register,
        (void **)&u_set_stop, (void **)&u_cut, (void **)&u_now, (void **)&u_idle, (void **)&u_instr, (void **)&u_pad_state,
        (void **)&u_ledc_state, (void **)&u_set_strap, (void **)&u_uart_can_rx, (void **)&u_debug_break, (void **)&u_rtcio_state, (void **)&u_in_sel };
    const char *names[] = { "qemu_init", "qemu_main_loop", "qemu_cleanup", "qemu_picsimlab_register_callbacks", "qemu_picsimlab_set_pin",
        "qemu_picsimlab_uart_receive", "qemu_picsimlab_get_internals", "qemu_system_shutdown_request", "qemu_system_reset_request",
        "qemu_unicomp_register", "qemu_unicomp_set_stop", "qemu_unicomp_cut", "qemu_unicomp_now_ns", "qemu_unicomp_idle_ns",
        "qemu_unicomp_instructions", "qemu_unicomp_pad_state", "qemu_unicomp_ledc_state", "qemu_unicomp_set_strap", "qemu_unicomp_uart_can_receive",
        "qemu_unicomp_debug_break", "qemu_unicomp_rtcio_state", "qemu_unicomp_in_sel" };
    for (size_t i = 0; i < sizeof slots / sizeof slots[0]; i++)
        if (!(*slots[i] = sym(m, names[i]))) { snprintf(why, wn, "libqemu-xtensa.dll no tiene %s: no lleva los parches de Unicomp.", names[i]); return 0; }
    // La radio (parche 0010) es opcional: con una libqemu de antes el módulo habla el layout 1.2, sin NET_RX/NET_TX ni red del montaje, y todo lo demás funciona.
    *(void **)&u_net_rx = (void *)GetProcAddress(m, "qemu_unicomp_net_rx");
    *(void **)&u_i2c_stretch = (void *)GetProcAddress(m, "qemu_unicomp_i2c_stretch");
    if (u_i2c_stretch) u_i2c_stretch();
    if (!u_net_rx) {
        layout_minor = 2;
        fprintf(stderr, "unicomp-mcu-esp32: libqemu-xtensa.dll no lleva el parche 0010: sin radio (ESP-NOW ni red Wi-Fi del montaje); layout 1.2\n");
    }
    return 1;
}

static wchar_t *widen(const char *s) {
    int n = MultiByteToWideChar(CP_UTF8, MB_ERR_INVALID_CHARS, s, -1, NULL, 0);
    wchar_t *w = n > 0 ? malloc(sizeof(wchar_t) * (size_t)n) : NULL;
    if (w) MultiByteToWideChar(CP_UTF8, 0, s, -1, w, n);
    return w;
}

static char qargs_store[40][2200];

// Una ruta dentro de las opciones de QEMU: la coma separa opciones, así que se dobla (como en la clave WPA2).
static const char *qemu_opt_path(char *out, size_t n, const char *path) {
    size_t k = 0;
    for (const char *c = path; *c && k + 2 < n; c++) { if (*c == ',') out[k++] = ','; out[k++] = *c; }
    out[k] = 0;
    return out;
}
static short pinmap[41];

// Prepara todo; si algo falla, contesta el error y sale con 3.
static void do_open(const jnode *m, const char *dir) {
    const jnode *idn = json_get(m, "id");
    int64_t id = idn->i64;
    open_params o; memset(&o, 0, sizeof o);
    char why[1200] = "";
#define FAIL(code) do { send_error(id, code, why); if (pipe_h) FlushFileBuffers(pipe_h); delete_efuse(); ExitProcess(3); } while (0)
    if (!parse_open(json_get(m, "parameters"), &o, why, sizeof why)) FAIL("invalid-parameters");
    wchar_t name[200];
    swprintf(name, 200, L"Local\\%hs", o.region);
    HANDLE map = OpenFileMappingW(FILE_MAP_ALL_ACCESS, FALSE, name);
    if (!map) { snprintf(why, sizeof why, "No se pudo abrir la región «%s» (error %lu).", o.region, GetLastError()); FAIL("invalid-parameters"); }
    R = MapViewOfFile(map, FILE_MAP_ALL_ACCESS, 0, 0, 0);
    MEMORY_BASIC_INFORMATION mi;
    if (!R || !VirtualQuery((void *)R, &mi, sizeof mi) || (int64_t)mi.RegionSize < o.region_bytes || o.region_bytes < 0x100) {
        snprintf(why, sizeof why, "La región «%s» mide menos de regionBytes.", o.region); FAIL("invalid-parameters");
    }
    if (!check_layout(why, sizeof why, &o)) { cw = cm = NULL; FAIL("layout-incompatible"); }
    if (!(inq = malloc(4 * (size_t)w2m.cap))) { snprintf(why, sizeof why, "Sin memoria."); FAIL("qemu-failed"); }
    swprintf(name, 200, L"Local\\%hs", o.ev_m);
    ev_micro = OpenEventW(EVENT_MODIFY_STATE | SYNCHRONIZE, FALSE, name);
    swprintf(name, 200, L"Local\\%hs", o.ev_w);
    ev_world = OpenEventW(EVENT_MODIFY_STATE | SYNCHRONIZE, FALSE, name);
    if (!ev_micro || !ev_world) { snprintf(why, sizeof why, "No se pudieron abrir los eventos de la barrera (error %lu).", GetLastError()); FAIL("invalid-parameters"); }
    wchar_t *wf = widen(o.flash);
    HANDLE fh = wf ? CreateFileW(wf, GENERIC_READ | GENERIC_WRITE, FILE_SHARE_READ, NULL, OPEN_EXISTING, 0, NULL) : INVALID_HANDLE_VALUE;
    LARGE_INTEGER fs = {0};
    if (fh == INVALID_HANDLE_VALUE || !GetFileSizeEx(fh, &fs) || fs.QuadPart != FLASH_BYTES) {
        if (fh != INVALID_HANDLE_VALUE) CloseHandle(fh);
        snprintf(why, sizeof why, "La imagen «%s» no se abre o no mide 4 MiB.", o.flash); FAIL("flash-invalid");
    }
    CloseHandle(fh); free(wf);
    if (!write_efuse(o.mac)) { snprintf(why, sizeof why, "No se pudo escribir el eFuse en %%TEMP%%."); FAIL("qemu-failed"); }
    if (!load_qemu(dir, why, sizeof why)) FAIL("qemu-failed");
    load_adc_table(dir);
    gran = 1LL << o.shift;
    uint64_t sm = seed;
    for (int i = 0; i < 4; i++) xs[i] = splitmix(&sm);
    for (int g = 0; g < 40; g++) { pin_cache[g] = 0xFFFFFFFFu; initial_level[g] = g == 0 || g == 5 || g == 15; last_in[g] = -1; }   // los pulls de arranque de la placa
    wr64(cm + M_HEARTBEAT, 0);
    xchg32(cm + M_STATE, ST_STARTING);

    // la línea de F0 (docs/evidencia/f0-qemu), armada aquí
    const char *a[40]; int n = 0;
#define ARG(...) (snprintf(qargs_store[n], sizeof qargs_store[n], __VA_ARGS__), a[n] = qargs_store[n], n++)
    ARG("qemu-system-xtensa"); ARG("-M"); ARG("esp32-picsimlab"); ARG("-m"); ARG("4M"); ARG("-nographic"); ARG("-monitor"); ARG("none");
    ARG("-serial"); ARG("null"); ARG("-L"); ARG("%s", dir);
    char flash_opt[sizeof o.flash * 2], efuse_opt[sizeof efuse_path * 2];
    ARG("-drive"); ARG("file=%s,if=mtd,format=raw", qemu_opt_path(flash_opt, sizeof flash_opt, o.flash));
    ARG("-drive"); ARG("file=%s,if=none,format=raw,id=efuse", qemu_opt_path(efuse_opt, sizeof efuse_opt, efuse_path));
    ARG("-global"); ARG("driver=nvram.esp32.efuse,property=drive,value=efuse");
    ARG("-global"); ARG("driver=timer.esp32.timg,property=wdt_disable,value=true");
    ARG("-icount"); ARG("shift=%lld,sleep=off", (long long)o.shift);
    ARG("-seed"); ARG("%llu", (unsigned long long)seed);
    ARG("-nic"); ARG("%s", o.netargs);
    if (o.wifi_password[0]) { ARG("-global"); ARG("driver=esp32_wifi,property=softap-password,value=%s", o.wifi_password); }
    if (o.wifi_ssid[0] && u_net_rx) { ARG("-global"); ARG("driver=esp32_wifi,property=ap-ssid,value=%s", o.wifi_ssid); }
    if (o.ack_timeout_ms && u_net_rx) { ARG("-global"); ARG("driver=esp32_wifi,property=ack-timeout-ms,value=%lld", (long long)o.ack_timeout_ms); }
    if (o.gdb_port) { ARG("-gdb"); ARG("tcp:127.0.0.1:%lld", (long long)o.gdb_port); }
#undef ARG
    open_id = id;
    pinmap[0] = 40;
    for (int p = 1; p <= 40; p++) pinmap[p] = (short)(p - 1);   // pin p = GPIO p-1
    static callbacks_t cb;
    callbacks_t c = { cb_write_pin, cb_dir_pin, cb_i2c, cb_spi, cb_uart_tx, pinmap, cb_rmt };
    cb = c;
    q_register_cb(&cb);
    u_register(&hooks);
    u_set_stop(0);   // barrera 0 antes de la primera instrucción
    CreateThread(NULL, 0, control_thread, NULL, 0, NULL);
    q_init(n, (char **)a);
}

// ---------------------------------------------------------------- saludo
static int handshake(void) {
    size_t n; int clean;
    char *b = recv_frame(&n, &clean, 30000);
    if (!b) return 0;
    char err[200];
    jnode *m = json_parse(b, n, err, sizeof err);
    free(b);
    if (!m) { char msg[260]; snprintf(msg, sizeof msg, "JSON inválido: %s.", err); send_error(0, "malformed", msg); return 0; }
    const jnode *t = json_get(m, "type");
    if (!t || t->type != J_STRING || strcmp(t->str, "hello")) { send_error(0, "malformed", "Lo primero tiene que ser «hello»."); json_free(m); return 0; }
    const jnode *mn = json_get(m, "minProtocol"), *mx = json_get(m, "maxProtocol"), *app = json_get(m, "app"), *av = json_get(m, "appVersion"), *cu = json_get(m, "culture");
    if (!mn || !mx || mn->type != J_NUMBER || mx->type != J_NUMBER || !mn->is_int || !mx->is_int || mn->i64 < 1 || mx->i64 < mn->i64 ||
        !app || app->type != J_STRING || app->utf16 > 64 || !av || av->type != J_STRING || av->utf16 > 64 ||
        (cu && cu->type != J_NULL && (cu->type != J_STRING || cu->utf16 > 64))) {
        send_error(0, "malformed", "Mensaje «hello» inválido."); json_free(m); return 0;
    }
    if (mn->i64 > 1 || mx->i64 < 1) {
        char msg[200]; snprintf(msg, sizeof msg, "El módulo habla el protocolo 1–1 y el editor %lld–%lld.", (long long)mn->i64, (long long)mx->i64);
        send_error(0, "version-incompatible", msg); json_free(m); return 0;
    }
    json_free(m);
    send_json("{\"type\":\"welcome\",\"protocol\":1,\"module\":{\"id\":\"unicomp-mcu-esp32\",\"version\":\"" MODULE_VERSION "\","
              "\"name\":\"ESP32 emulado\",\"functions\":[{\"id\":\"open\",\"name\":\"Abrir el micro\",\"cancellable\":false,"
              "\"reportsProgress\":false}],\"device\":\"cpu\"}}");
    InterlockedExchange(&hello_done, 1);
    return 1;
}

static const char *open_dir;
static int invoke_before_open(const jnode *m) {
    const jnode *id = json_get(m, "id"), *fn = json_get(m, "function");
    if (strcmp(fn->str, "open")) { char msg[160]; snprintf(msg, sizeof msg, "El módulo no tiene la función «%s».", fn->str); send_error(id->i64, "unknown-function", msg); return 1; }
    do_open(m, open_dir);
    return 2;
}

int main(int argc, char **argv) {
    QueryPerformanceFrequency(&qpf);
    InitializeCriticalSection(&pipe_cs); InitializeCriticalSection(&m2w_cs); InitializeCriticalSection(&err_cs);
    const char *pipe_name = NULL;
    for (int i = 1; i + 1 < argc; i++) if (!strcmp(argv[i], "--rodaje-pipe")) pipe_name = argv[i + 1];
    if (!pipe_name) {
        fprintf(stderr, "Este programa es un módulo de Unicomp (el ESP32 emulado); lo abre Unicomp.\n");
        return 64;
    }
    if (!valid_region_name(pipe_name)) { fprintf(stderr, "Nombre de tubería inválido.\n"); return 2; }
    char dir[MAX_PATH];
    GetModuleFileNameA(NULL, dir, MAX_PATH);
    *strrchr(dir, '\\') = 0;
    open_dir = dir;
    ovf = malloc(ovf_cap);
    if (!ovf) return 2;
    char path[300];
    snprintf(path, sizeof path, "\\\\.\\pipe\\%s", pipe_name);
    for (int i = 0; i < 100; i++) {   // 10 s, como el anfitrión de C#
        pipe_h = CreateFileA(path, GENERIC_READ | GENERIC_WRITE, 0, NULL, OPEN_EXISTING, FILE_FLAG_OVERLAPPED, NULL);
        if (pipe_h != INVALID_HANDLE_VALUE) break;
        pipe_h = NULL;
        if (GetLastError() == ERROR_PIPE_BUSY) WaitNamedPipeA(path, 100); else Sleep(100);
    }
    if (!pipe_h) { fprintf(stderr, "No se pudo conectar a la tubería %s.\n", pipe_name); return 2; }
    pipe_rd_ev = CreateEventA(NULL, TRUE, FALSE, NULL); pipe_wr_ev = CreateEventA(NULL, TRUE, FALSE, NULL);
    capture_stderr();
    atexit(at_exit);
    if (!handshake()) return 2;
    for (;;) {   // hasta el open: ping, shutdown y nada más
        size_t n; int clean;
        char *b = recv_frame(&n, &clean, INFINITE);
        if (!b) return clean ? 0 : 2;
        char err[200];
        jnode *m = json_parse(b, n, err, sizeof err);
        free(b);
        if (!m) { char msg[260]; snprintf(msg, sizeof msg, "JSON inválido: %s.", err); send_error(0, "malformed", msg); return 2; }
        int r = on_message(m, invoke_before_open);
        json_free(m);
        if (r == 0) return 0;
        if (r < 0) return 2;
        if (r == 2) break;
    }
    int status = q_main_loop();
    q_cleanup(status);   // cierra los discos: la NVS queda en la flash
    delete_efuse();
    if (pipe_h) FlushFileBuffers(pipe_h);
    TerminateProcess(GetCurrentProcess(), 0);
    return 0;
}
