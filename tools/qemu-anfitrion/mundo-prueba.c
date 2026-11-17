// SPDX-License-Identifier: GPL-2.0-or-later
// Mundo mínimo para probar unicomp-mcu-esp32 sin Unicomp (diseno-micros-fisica.md §2.4.6, «Reparto de las pruebas»):
// hace de editor (tubería, región, eventos), abre el módulo, saluda, llama a «open», suelta corridas con entradas
// guionadas, atiende las llamadas I²C, valida M2W y saca el texto de la UART0.
//
//   mundo-prueba.exe --modulo <unicomp-mcu-esp32.exe> --flash <imagen.merged.bin> [opciones]
//   --segundos S         tiempo virtual a simular (10)
//   --cuanto NS          Q de cada corrida en ns (1000000)
//   --medir A_MS,B_MS    factor de tiempo real entre los ms virtuales A y B
//   --cuanto-ventana NS  otro Q solo dentro de la ventana de --medir (el arranque va con --cuanto)
//   --paradas-ventana NS un PIN_LEVEL de G26 (sin cambiar su nivel) cada NS dentro de la ventana: paradas internas
//                        sin barrera, para medir el corte solo
//   --spin               CTRL_W.flags SPIN (espera activa en los dos lados)
//   --i2c 38,77          direcciones que hacen ACK (lecturas: 0x00); el resto, NACK
//   --adc G=MV           tensión constante en un pin del ADC (G32..G39, G0, G2, G4, G12..G15, G25..G27); repetible
//   --pulsos G,HZ        onda cuadrada desde t = 1 s (empieza bajando: como el KY-024 con el imán)
//   --enviar MS:TEXTO    UART_RX de TEXTO+\n a la UART0 en MS; repetible
//   --reenvio H:G        network.forwards con host H y guest G (mode «forward»)
//   --tcp MS             a los MS virtuales conecta a 127.0.0.1:<H>, manda «hola» y cuenta lo que recibe
//   --uart ARCHIVO       el texto de la UART0 a un archivo (si no, a stdout)
//   --semilla N          seed del open (1234)
//   --sha                imprime el SHA-256 de M2W (determinismo)
//   --traza ARCHIVO      cada registro de M2W («R sello tipo a») y cada corrida («C k reachedNs instrucciones»): para
//                        buscar dónde divergen dos corridas
//   --vectores           solo comprueba los vectores de conformidad del §2.4.6 y sale
//   --tumbar MS          a los MS virtuales mata el proceso del módulo (vigilancia)
//   --reiniciar MS       EN baja en MS y sube 100 µs después (EN_LEVEL): el firmware arranca de nuevo
// Sale con 0 si todo cuadra; 1 si algo falla (y lo dice).
#include <winsock2.h>
#include <windows.h>
#include <bcrypt.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include "region.h"

static HANDLE pipe_h, ev_m, ev_w, proc;
static volatile uint8_t *R, *cw, *cm, *creq, *crsp, *st, *pins, *ana;
static ring_t w2m, m2w;
static uint64_t w2m_head, m2w_tail, last_call;
static int fails;
static LARGE_INTEGER qpf;
static double now_s(void) { LARGE_INTEGER t; QueryPerformanceCounter(&t); return (double)t.QuadPart / qpf.QuadPart; }
#define FAIL(...) do { fprintf(stderr, "FALLO: " __VA_ARGS__); fputc('\n', stderr); fails++; } while (0)

// ---------------------------------------------------------------- vectores (§2.4.6)
static int vectores(void) {
    static uint8_t reg[0x100];
    static const uint8_t hdr[72] = {
        0x55,0x43,0x4D,0x53,0x01,0x00,0x00,0x00,0x00,0x40,0x05,0x00,0x00,0x00,0x00,0x00, 0x00,0x01,0x00,0x00,0x40,0x01,0x00,0x00,0x80,0x01,0x00,0x00,0xC0,0x01,0x00,0x00,
        0x00,0x02,0x00,0x00,0x00,0x03,0x00,0x00,0x00,0x10,0x00,0x00,0x00,0x20,0x00,0x00, 0x00,0x40,0x00,0x00,0x00,0x00,0x01,0x00,0x00,0x40,0x01,0x00,0x00,0x00,0x04,0x00,
        0x40,0x00,0x00,0x00,0x12,0x00,0x00,0x00 };
    static const uint8_t ps[16] = { 0x40,0x42,0x0F,0x00,0x00,0x00,0x00,0x00, 0x01,0x02, 0x10,0x00, 0x1B,0x50,0x02,0x04 };
    static const uint8_t pl[16] = { 0xA0,0x25,0x26,0x00,0x00,0x00,0x00,0x00, 0x01,0x01, 0x10,0x00, 0x1B,0x00,0x00,0x00 };
    static const uint8_t ut[48] = { 0x40,0x4B,0x4C,0x00,0x00,0x00,0x00,0x00, 0x03,0x02, 0x30,0x00, 0x00,0x02,0x00,0x00,
        0x00,0xC2,0x01,0x00, 0x16,0x53,0x01,0x00, 0,0,0,0,0,0,0,0, 0x41,0x0A,0,0,0,0,0,0, 0,0,0,0,0,0,0,0 };
    uint8_t r[64];
    uc_write_header(reg);
    if (memcmp(reg, hdr, 72)) FAIL("la cabecera 1.0 no da el vector");
    for (int i = 72; i < 0x100; i++) if (reg[i]) { FAIL("la cabecera tiene bytes de más"); break; }
    rec_header(r, 1000000, K_PIN_STATE, 16, uc_pin_state(27, PM_INPUT, 0, 0, 1, 0, 1, 2, 256));
    if (memcmp(r, ps, 16)) FAIL("PIN_STATE no da el vector");
    rec_header(r, 2500000, K_PIN_LEVEL, 16, 27);
    if (memcmp(r, pl, 16)) FAIL("PIN_LEVEL no da el vector");
    if (uc_uart_tx(r, 5000000, 0, 115200, (uint32_t)((10e9 + 57600) / 115200), (const uint8_t *)"A\n", 2) != 48 || memcmp(r, ut, 48)) FAIL("UART_TX no da el vector");
    // lectura: los mismos bytes dan los campos
    if (rd32(ps + 12) != 0x0402501B || rd16(ut + 10) != 48 || rd32(ut + 20) != 86806) FAIL("la lectura de los vectores no cuadra");
    // anillo: un registro que no cabe hasta el final deja un PAD con el sello del siguiente
    static uint8_t buf[65536]; ring_t rg = { buf, sizeof buf };
    uint64_t h = sizeof buf - 32, tail = h;
    uint8_t big[48]; memcpy(big, ut, 48);
    if (!ring_put(&rg, &h, tail, big, 48) || rd16(buf + sizeof buf - 32 + 8) != K_PAD || rd16(buf + sizeof buf - 32 + 10) != 32 ||
        rd64(buf + sizeof buf - 32) != 5000000 || memcmp(buf, ut, 48) || h != sizeof buf + 48) FAIL("el PAD del anillo no cuadra");
    printf("vectores: %s\n", fails ? "FALLAN" : "bien");
    return fails ? 1 : 0;
}

// ---------------------------------------------------------------- tubería
static OVERLAPPED ovr, ovw;
static int pipe_io(int write, void *b, DWORD n, DWORD ms) {
    OVERLAPPED *ov = write ? &ovw : &ovr;
    for (DWORD done = 0; done < n;) {
        DWORD got = 0;
        ResetEvent(ov->hEvent);
        BOOL ok = write ? WriteFile(pipe_h, (char *)b + done, n - done, NULL, ov) : ReadFile(pipe_h, (char *)b + done, n - done, NULL, ov);
        if (!ok && GetLastError() != ERROR_IO_PENDING) return 0;
        if (WaitForSingleObject(ov->hEvent, ms) != WAIT_OBJECT_0) { CancelIoEx(pipe_h, ov); GetOverlappedResult(pipe_h, ov, &got, TRUE); return 0; }
        if (!GetOverlappedResult(pipe_h, ov, &got, FALSE) || !got) return 0;
        done += got;
    }
    return 1;
}
static void send_msg(const char *j) { uint32_t n = (uint32_t)strlen(j); pipe_io(1, &n, 4, 5000); pipe_io(1, (void *)j, n, 5000); }
static char *recv_msg(DWORD ms) {
    int32_t n;
    if (!pipe_io(0, &n, 4, ms) || n < 1 || n > (1 << 20)) return NULL;
    char *b = malloc((size_t)n + 1);
    if (!pipe_io(0, b, (DWORD)n, 5000)) { free(b); return NULL; }
    b[n] = 0;
    return b;
}
// Espera un mensaje cuyo «type» sea el pedido; los log se imprimen.
static char *expect(const char *type, DWORD ms) {
    char want[64]; snprintf(want, sizeof want, "\"type\":\"%s\"", type);
    for (;;) {
        char *m = recv_msg(ms);
        if (!m) return NULL;
        if (strstr(m, want)) return m;
        fprintf(stderr, "[módulo] %s\n", m);
        int other = !strstr(m, "\"type\":\"log\"");
        free(m);
        if (other) return NULL;
    }
}

// ---------------------------------------------------------------- guion de entradas
static int i2c_ack[128], adc_mv[40], pulse_g = -1;
static double pulse_hz;
static struct { int64_t ns; char txt[200]; } envios[16];
static int n_envios, fw_host, fw_guest;
static int64_t tcp_ns = -1, kill_ns = -1, en_ns = -1, stops_ns, win_a = -1, win_b;
static const int adc_row_gpio[18] = { 36, 37, 38, 39, 32, 33, 34, 35, 4, 0, 2, 15, 13, 12, 14, 27, 25, 26 };
static int pin_level_init(int g) { return g == 0 || g == 5 || g == 15 || g == 27 || g == 1 || g == 3; }   // pulls de la placa y del KY-024
static int exists(int g) { return !(g >= 6 && g <= 11) && g != 20 && g != 24 && !(g >= 28 && g <= 31) && g < 40; }

// Las entradas de una corrida se juntan y se escriben ordenadas por sello (en W2M los sellos no decrecen).
static uint8_t stage_buf[0x10000];
static size_t stage_off[4096], n_stage, stage_n;
static void put_w2m(uint8_t *rec, uint16_t bytes) {
    if (n_stage == 4096 || stage_n + bytes > sizeof stage_buf) { FAIL("W2M lleno"); exit(1); }
    memcpy(stage_buf + stage_n, rec, bytes); stage_off[n_stage++] = stage_n; stage_n += bytes;
}
static void flush_w2m(void) {
    for (size_t i = 1; i < n_stage; i++)   // inserción: estable
        for (size_t j = i; j > 0 && rd64(stage_buf + stage_off[j - 1]) > rd64(stage_buf + stage_off[j]); j--) {
            size_t x = stage_off[j]; stage_off[j] = stage_off[j - 1]; stage_off[j - 1] = x;
        }
    uint64_t tail = ld_acq(cm + M_W2M_TAIL);
    for (size_t i = 0; i < n_stage; i++)
        if (!ring_put(&w2m, &w2m_head, tail, stage_buf + stage_off[i], rd16(stage_buf + stage_off[i] + 10))) { FAIL("W2M lleno"); exit(1); }
    n_stage = stage_n = 0;
}

// Entradas con sello en [desde, t1); las que caen antes de t0 (el micro paró hasta 3 ns después del objetivo
// anterior) salen con sello t0, que es donde se aplican: s' en [s, s + 4 ns), como dice el §2.4.3.
static int64_t prev_target;
static void fill_run(int64_t t0, int64_t t1, int first) {
    uint8_t r[REC_MAX];
    int64_t desde = prev_target < t0 ? prev_target : t0;
    prev_target = t1;
    if (first) {
        for (int g = 0; g < 40; g++) if (exists(g)) { rec_header(r, 0, K_PIN_LEVEL, 16, (uint32_t)g | (uint32_t)pin_level_init(g) << 8); put_w2m(r, 16); }
        rec_header(r, 0, K_EN_LEVEL, 16, 1); put_w2m(r, 16);
    }
    for (int e = 0; e < 2 && en_ns >= 0; e++) {
        int64_t t = en_ns + e * 100000;
        if (t >= desde && t < t1) { rec_header(r, (uint64_t)(t < t0 ? t0 : t), K_EN_LEVEL, 16, (uint32_t)e); put_w2m(r, 16); }
    }
    if (pulse_g >= 0) {
        double half = 5e8 / pulse_hz;
        int64_t i0 = desde < 1000000000 ? 0 : (int64_t)((desde - 1000000000) / half);
        for (int64_t i = i0;; i++) {
            int64_t t = 1000000000 + (int64_t)(i * half);
            if (t >= t1) break;
            if (t < desde) continue;
            rec_header(r, (uint64_t)(t < t0 ? t0 : t), K_PIN_LEVEL, 16, (uint32_t)pulse_g | (uint32_t)(i & 1) << 8);
            put_w2m(r, 16);
        }
    }
    if (stops_ns > 0 && win_a >= 0)
        for (int64_t t = (desde > win_a ? desde : win_a) + stops_ns - 1; t < t1 && t < win_b; t += stops_ns) {
            t -= t % stops_ns;
            if (t < desde) continue;
            rec_header(r, (uint64_t)(t < t0 ? t0 : t), K_PIN_LEVEL, 16, 26); put_w2m(r, 16);
        }
    for (int k = 0; k < n_envios; k++) if (envios[k].ns >= desde && envios[k].ns < t1) {
        size_t n = strlen(envios[k].txt);
        memset(r, 0, sizeof r);
        memcpy(r + REC_HDR, envios[k].txt, n); r[REC_HDR + n] = '\n'; n++;
        rec_header(r, (uint64_t)(envios[k].ns < t0 ? t0 : envios[k].ns), K_UART_RX, rec_round(REC_HDR + (uint32_t)n), (uint32_t)(n << 8));
        put_w2m(r, rec_round(REC_HDR + (uint32_t)n));
        fprintf(stderr, "[%.3f ms] UART0 <- %s\n", envios[k].ns / 1e6, envios[k].txt);
    }
    flush_w2m();
    st_rel(cw + W_W2M_HEAD, w2m_head);
    // pista analógica: constante en la corrida (dos muestras bastan; si la corrida es larga, más muestras)
    uint32_t count = 2;
    uint64_t span = (uint64_t)(t1 - t0);
    while (span / (count - 1) > 0xFFFFFFFFull) count++;
    uint32_t dt = (uint32_t)((span + count - 2) / (count - 1));
    if (!dt) dt = 1;
    wr64(ana + A_T0_NS, (uint64_t)t0); wr32(ana + A_DT_NS, dt); wr32(ana + A_COUNT, count);
    for (int row = 0; row < 18; row++) {
        int g = adc_row_gpio[row];
        for (uint32_t i = 0; i < count; i++) wr32(ana + A_DATA + 4 * (row * 64 + i), adc_mv[g] ? (uint32_t)(adc_mv[g] * 1000) : (uint32_t)ANALOG_AIR);
    }
}

// ---------------------------------------------------------------- llamadas
static int i2c_reads, i2c_starts;
static void serve_call(void) {
    uint64_t n = ld_acq(creq + REQ_SEQ);
    if (n == last_call) return;
    last_call = n;
    uint32_t kind = rd32(creq + REQ_KIND), a = rd32(creq + REQ_A);
    uint32_t status = 0, value = 0;
    if (kind == CALL_I2C) {
        unsigned addr = (a >> 8) & 0x7F, ev = (a >> 16) & 0xFF;
        if (ev == 0 || ev == 1) { i2c_starts++; value = i2c_ack[addr] ? 0 : 1; }
        else if (ev == 5) value = i2c_ack[addr] ? 0 : 1;
        else if (ev == 6) { i2c_reads++; value = i2c_ack[addr] ? 0x00 : 0xFF; }
    } else status = 1;
    wr32(crsp + RSP_STATUS, status); wr32(crsp + RSP_VALUE, value);
    xchg64(crsp + RSP_SEQ, n);
    if (ld32_acq(cm + M_MICRO_SLEEPING)) SetEvent(ev_m);
}

// ---------------------------------------------------------------- M2W
static FILE *uart_out, *trace_out;
static BCRYPT_HASH_HANDLE sha;
static uint64_t m2w_last_t, n_rec[16], uart_bytes;

static void consume_m2w(int64_t run_t0, int64_t run_t1) {
    uint64_t head = ld_acq(cm + M_M2W_HEAD);
    if (head < m2w_tail || head - m2w_tail > m2w.cap) { FAIL("M2W: cabeza incoherente"); exit(1); }
    while (m2w_tail < head) {
        uint32_t pos = (uint32_t)(m2w_tail & (m2w.cap - 1));
        const volatile uint8_t *r = m2w.base + pos;
        uint64_t t = rd64(r); uint16_t kind = rd16(r + 8), bytes = rd16(r + 10); uint32_t a = rd32(r + 12);
        if (bytes < 16 || bytes % 16 || bytes > head - m2w_tail || pos + bytes > m2w.cap || (kind && bytes > REC_MAX)) { FAIL("M2W: registro de %u bytes", bytes); exit(1); }
        if (t < m2w_last_t) FAIL("M2W: sello que retrocede (%llu < %llu, tipo 0x%04X)", (unsigned long long)t, (unsigned long long)m2w_last_t, kind);
        m2w_last_t = t;
        if (kind && (int64_t)t < run_t0 - 0) { /* las salidas son de esta corrida o, en la UART, de su cola */ }
        (void)run_t1;
        if (kind) {
            BCryptHashData(sha, (PUCHAR)r, bytes, 0);
            n_rec[kind & 0xF]++;
            if (trace_out) fprintf(trace_out, "R %llu %04x %08x\n", (unsigned long long)t, kind, a);
        }
        if (kind == K_UART_TX) {
            unsigned u = a & 0xFF, n = (a >> 8) & 0xFFF;
            if (n < 1 || n > UART_TX_MAX || bytes != rec_round(32 + n)) FAIL("M2W: UART_TX incoherente");
            else if (u == 0) { fwrite((const void *)(r + 32), 1, n, uart_out); fflush(uart_out); uart_bytes += n; }
        } else if (kind == K_RESET) fprintf(stderr, "[%.3f ms] RESET motivo %u\n", t / 1e6, a);
        else if (kind == K_NOTICE) fprintf(stderr, "[%.3f ms] aviso %u: %.*s\n", t / 1e6, a & 0xFF, (int)(bytes - 16), (const char *)(r + 16));
        else if (kind == K_PIN_STATE && ((a & 0xFF) > 39)) FAIL("M2W: PIN_STATE con GPIO %u", a & 0xFF);
        m2w_tail += bytes;
    }
    st_rel(cw + W_M2W_TAIL, m2w_tail);
}

// ---------------------------------------------------------------- TCP por el reenvío
static volatile LONG tcp_got;
static DWORD WINAPI tcp_thread(void *p) {
    (void)p;
    WSADATA w; WSAStartup(MAKEWORD(2, 2), &w);
    SOCKET s = socket(AF_INET, SOCK_STREAM, 0);
    struct sockaddr_in a = { 0 }; a.sin_family = AF_INET; a.sin_port = htons((u_short)fw_host); a.sin_addr.s_addr = htonl(INADDR_LOOPBACK);
    DWORD to = 20000; setsockopt(s, SOL_SOCKET, SO_RCVTIMEO, (const char *)&to, sizeof to);
    if (connect(s, (struct sockaddr *)&a, sizeof a)) { fprintf(stderr, "[tcp] no conecta (%d)\n", WSAGetLastError()); return 0; }
    send(s, "hola\n", 5, 0);
    char b[512];
    for (int k = 0; k < 4; k++) {
        int n = recv(s, b, sizeof b - 1, 0);
        if (n <= 0) break;
        b[n] = 0; InterlockedAdd(&tcp_got, n);
        fprintf(stderr, "[tcp] <- %s", b);
    }
    closesocket(s);
    return 0;
}

static void guid_hex(char out[33]) {
    UCHAR b[16]; BCryptGenRandom(NULL, b, 16, BCRYPT_USE_SYSTEM_PREFERRED_RNG);
    for (int i = 0; i < 16; i++) sprintf(out + 2 * i, "%02x", b[i]);
}

int main(int argc, char **argv) {
    QueryPerformanceFrequency(&qpf);
    const char *modulo = NULL, *flash = NULL, *uart_path = NULL;
    double segundos = 10, med_a = -1, med_b = -1;
    int64_t q = 1000000, q_win = 0;
    int spin = 0, want_sha = 0;
    unsigned long long semilla = 1234;
    int gdb_port = 0;   /* F3: el gdbstub de QEMU en 127.0.0.1:gdb_port; el mundo espera parado mientras gdb tiene el micro parado */
    for (int i = 1; i < argc; i++) {
        const char *a = argv[i], *v = i + 1 < argc ? argv[i + 1] : "";
        if (!strcmp(a, "--vectores")) return vectores();
        else if (!strcmp(a, "--modulo")) { modulo = v; i++; }
        else if (!strcmp(a, "--flash")) { flash = v; i++; }
        else if (!strcmp(a, "--segundos")) { segundos = atof(v); i++; }
        else if (!strcmp(a, "--cuanto")) { q = _atoi64(v); i++; }
        else if (!strcmp(a, "--cuanto-ventana")) { q_win = _atoi64(v); i++; }
        else if (!strcmp(a, "--paradas-ventana")) { stops_ns = _atoi64(v); i++; }
        else if (!strcmp(a, "--medir")) { sscanf(v, "%lf,%lf", &med_a, &med_b); i++; }
        else if (!strcmp(a, "--spin")) spin = 1;
        else if (!strcmp(a, "--sha")) want_sha = 1;
        else if (!strcmp(a, "--traza")) { trace_out = fopen(v, "w"); i++; }
        else if (!strcmp(a, "--i2c")) { char *e; for (const char *p = v; *p; p = *e ? e + 1 : e) { long d = strtol(p, &e, 16); if (d > 0 && d < 128) i2c_ack[d] = 1; if (e == p) break; } i++; }
        else if (!strcmp(a, "--adc")) { int g, mv; if (sscanf(v, "%d=%d", &g, &mv) == 2 && g >= 0 && g < 40) adc_mv[g] = mv; i++; }
        else if (!strcmp(a, "--pulsos")) { sscanf(v, "%d,%lf", &pulse_g, &pulse_hz); i++; }
        else if (!strcmp(a, "--enviar") && n_envios < 16) { long long ms; int k; if (sscanf(v, "%lld:%n", &ms, &k) >= 1) { envios[n_envios].ns = ms * 1000000; snprintf(envios[n_envios].txt, 200, "%s", v + k); n_envios++; } i++; }
        else if (!strcmp(a, "--reenvio")) { sscanf(v, "%d:%d", &fw_host, &fw_guest); i++; }
        else if (!strcmp(a, "--tcp")) { tcp_ns = _atoi64(v) * 1000000; i++; }
        else if (!strcmp(a, "--uart")) { uart_path = v; i++; }
        else if (!strcmp(a, "--semilla")) { semilla = strtoull(v, NULL, 10); i++; }
        else if (!strcmp(a, "--gdb")) { gdb_port = atoi(v); i++; }
        else if (!strcmp(a, "--tumbar")) { kill_ns = _atoi64(v) * 1000000; i++; }
        else if (!strcmp(a, "--reiniciar")) { en_ns = _atoi64(v) * 1000000; i++; }
        else { fprintf(stderr, "opción desconocida: %s\n", a); return 2; }
    }
    if (!modulo || !flash) { fprintf(stderr, "faltan --modulo y --flash\n"); return 2; }
    if (q <= 0 || q % 4) { fprintf(stderr, "--cuanto debe ser múltiplo de 4 ns\n"); return 2; }
    uart_out = uart_path ? fopen(uart_path, "wb") : stdout;
    BCryptCreateHash(BCRYPT_SHA256_ALG_HANDLE, &sha, NULL, 0, NULL, 0, 0);

    // tubería, región y eventos, como ModuleClient.CreateRegion y ModuleProcess
    char g1[33], g2[33], pipe_name[64], region[64], evm[80], evw[80];
    guid_hex(g1); guid_hex(g2);
    snprintf(pipe_name, sizeof pipe_name, "Rodaje.Mod.pipe.%s", g1);
    snprintf(region, sizeof region, "Rodaje.Mod.%s", g2);
    snprintf(evm, sizeof evm, "%s.m", region); snprintf(evw, sizeof evw, "%s.w", region);
    char path[128]; snprintf(path, sizeof path, "\\\\.\\pipe\\%s", pipe_name);
    pipe_h = CreateNamedPipeA(path, PIPE_ACCESS_DUPLEX | FILE_FLAG_OVERLAPPED | FILE_FLAG_FIRST_PIPE_INSTANCE,
                              PIPE_TYPE_BYTE | PIPE_READMODE_BYTE | PIPE_WAIT | PIPE_REJECT_REMOTE_CLIENTS, 1, 65536, 65536, 0, NULL);
    char name[128];
    snprintf(name, sizeof name, "Local\\%s", region);
    HANDLE map = CreateFileMappingA(INVALID_HANDLE_VALUE, NULL, PAGE_READWRITE, 0, UC_REGION_BYTES, name);
    R = MapViewOfFile(map, FILE_MAP_ALL_ACCESS, 0, 0, UC_REGION_BYTES);
    snprintf(name, sizeof name, "Local\\%s", evm); ev_m = CreateEventA(NULL, FALSE, FALSE, name);
    snprintf(name, sizeof name, "Local\\%s", evw); ev_w = CreateEventA(NULL, FALSE, FALSE, name);
    if (pipe_h == INVALID_HANDLE_VALUE || !R || !ev_m || !ev_w) { fprintf(stderr, "no se pudo crear la tubería, la región o los eventos\n"); return 1; }
    uc_write_header(R);
    cw = R + 0x100; cm = R + 0x140; creq = R + 0x180; crsp = R + 0x1C0; st = R + 0x200; pins = R + 0x300; ana = R + 0x1000;
    w2m.base = R + 0x4000; w2m.cap = 0x10000; m2w.base = R + 0x14000; m2w.cap = 0x40000;
    ovr.hEvent = CreateEventA(NULL, TRUE, FALSE, NULL); ovw.hEvent = CreateEventA(NULL, TRUE, FALSE, NULL);

    // copia de trabajo de la flash (QEMU escribe en ella)
    char flash_copy[MAX_PATH + 64], tmp[MAX_PATH];
    GetTempPathA(MAX_PATH, tmp);
    snprintf(flash_copy, sizeof flash_copy, "%smundo-prueba-%lu.bin", tmp, GetCurrentProcessId());
    if (!CopyFileA(flash, flash_copy, FALSE)) { fprintf(stderr, "no se pudo copiar %s\n", flash); return 1; }

    char cmd[1024], dir[MAX_PATH], full[MAX_PATH];
    if (!GetFullPathNameA(modulo, MAX_PATH, full, NULL)) { fprintf(stderr, "ruta inválida: %s\n", modulo); return 2; }
    for (char *c = full; *c; c++) if (*c == '/') *c = '\\';
    modulo = full;
    snprintf(dir, sizeof dir, "%s", modulo);
    char *sl = strrchr(dir, '\\'); if (!sl) sl = strrchr(dir, '/'); if (sl) *sl = 0; else strcpy(dir, ".");
    snprintf(cmd, sizeof cmd, "\"%s\" --rodaje-pipe %s", modulo, pipe_name);
    STARTUPINFOA si; PROCESS_INFORMATION pi;
    memset(&si, 0, sizeof si); si.cb = sizeof si;
    double t_start = now_s();
    if (!CreateProcessA(NULL, cmd, NULL, NULL, FALSE, CREATE_NO_WINDOW, NULL, dir, &si, &pi)) { fprintf(stderr, "no arranca el módulo (%lu)\n", GetLastError()); return 1; }
    proc = pi.hProcess;
    OVERLAPPED oc = { 0 }; oc.hEvent = CreateEventA(NULL, TRUE, FALSE, NULL);
    if (!ConnectNamedPipe(pipe_h, &oc) && GetLastError() == ERROR_IO_PENDING) {
        HANDLE hs[2] = { oc.hEvent, proc };
        if (WaitForMultipleObjects(2, hs, FALSE, 30000) != WAIT_OBJECT_0) { FAIL("el módulo no se conectó"); return 1; }
    }

    send_msg("{\"type\":\"hello\",\"minProtocol\":1,\"maxProtocol\":1,\"app\":\"unicomp\",\"appVersion\":\"0.0.0\",\"culture\":\"es-CO\"}");
    char *m = expect("welcome", 30000);
    if (!m || !strstr(m, "\"id\":\"unicomp-mcu-esp32\"") || !strstr(m, "\"protocol\":1")) { FAIL("welcome: %s", m ? m : "(nada)"); return 1; }
    free(m);
    send_msg("{\"type\":\"ping\",\"id\":7}");
    if (!(m = expect("pong", 5000)) || !strstr(m, "\"id\":7")) { FAIL("ping sin pong"); return 1; }
    free(m);

    char fl[MAX_PATH * 2], open[4096], fw[128] = "";
    size_t k = 0;
    for (const char *p = flash_copy; *p; p++) { if (*p == '\\' || *p == '"') fl[k++] = '\\'; fl[k++] = *p; }
    fl[k] = 0;
    if (fw_host) snprintf(fw, sizeof fw, "{\"host\":%d,\"guest\":%d}", fw_host, fw_guest);
    char gdb_opt[64] = "";
    if (gdb_port) snprintf(gdb_opt, sizeof gdb_opt, ",\"debug\":{\"gdbPort\":%d}", gdb_port);
    snprintf(open, sizeof open,
             "{\"type\":\"invoke\",\"id\":1,\"function\":\"open\",\"parameters\":{\"layoutMajor\":1,\"layoutMinor\":0,"
             "\"region\":\"%s\",\"regionBytes\":%u,\"eventMicro\":\"%s\",\"eventWorld\":\"%s\",\"flash\":\"%s\","
             "\"icountShift\":2,\"seed\":\"0x%016llx\",\"mac\":\"24:0A:C4:00:00:01\",\"adcVrefMv\":1100,\"adcNoiseCounts\":0.0,"
             "\"traceAdc\":false,\"network\":{\"mode\":\"%s\",\"forwards\":[%s]}%s}}",
             region, UC_REGION_BYTES, evm, evw, fl, semilla, fw_host ? "forward" : "isolated", fw, gdb_opt);
    send_msg(open);
    double t_open = now_s();
    if (!(m = expect("result", 60000))) { FAIL("open no respondió"); DWORD c; GetExitCodeProcess(proc, &c); fprintf(stderr, "código %lu\n", c); return 1; }
    fprintf(stderr, "open: %.0f ms (proceso a barrera 0: %.0f ms) -> %s\n", (now_s() - t_open) * 1e3, (now_s() - t_start) * 1e3, m);
    free(m);
    if (ld_acq(cm + M_DONE_SEQ) != 0 || ld32_acq(cm + M_STATE) != ST_BARRIER || rd64(cm + M_REACHED_NS) != 0) FAIL("la barrera 0 no está en t = 0");
    consume_m2w(0, 0);

    int64_t end_ns = (int64_t)(segundos * 1e9), reached = 0, max_err = 0;
    uint64_t runs = 0, cuts = 0;
    double w_a = 0, w_b = 0;
    int64_t a_ns = med_a >= 0 ? (int64_t)(med_a * 1e6) : -1, b_ns = (int64_t)(med_b * 1e6);
    win_a = a_ns; win_b = b_ns;
    uint64_t instr_a = 0, idle_a = 0, wait_a = 0, runs_a = 0;
    int64_t r_a = 0;
    HANDLE wait_h[2] = { ev_w, proc };
    for (uint64_t kseq = 1; reached < end_ns; kseq++) {
        int64_t target = reached + (q_win && a_ns >= 0 && reached >= a_ns && reached < b_ns ? q_win : q);
        target -= target % 4;
        if (target <= reached) target = reached + 4;
        if (target > end_ns) target = end_ns + (4 - end_ns % 4) % 4;
        if (kill_ns >= 0 && reached >= kill_ns) {
            TerminateProcess(proc, 9);
            WaitForSingleObject(proc, 5000);
            DWORD c; GetExitCodeProcess(proc, &c);
            fprintf(stderr, "módulo tumbado a propósito en %.3f s virtuales: código %lu\n", reached / 1e9, c);
            HANDLE hs[2] = { ev_w, proc };
            DWORD w = WaitForMultipleObjects(2, hs, FALSE, 1000);
            if (w != WAIT_OBJECT_0 + 1) FAIL("la espera de la barrera no ve el proceso muerto");
            else fprintf(stderr, "la barrera ve el proceso muerto en el acto (WaitForMultipleObjects)\n");
            return fails ? 1 : 0;
        }
        fill_run(reached, target, kseq == 1);
        wr64(cw + W_TARGET_NS, (uint64_t)target);
        wr32(cw + W_FLAGS, spin ? WF_SPIN : 0);
        xchg64(cw + W_RUN_SEQ, kseq);
        if (ld32_acq(cm + M_MICRO_SLEEPING)) SetEvent(ev_m);
        if (tcp_ns >= 0 && reached >= tcp_ns) { tcp_ns = -1; CreateThread(NULL, 0, tcp_thread, NULL, 0, NULL); }
        for (;;) {
            if (ld_acq(cm + M_DONE_SEQ) == kseq) break;
            serve_call();
            int ok = 0;
            for (int i = 0; i < 2000 || spin; i++) {
                if (ld_acq(cm + M_DONE_SEQ) == kseq || ld_acq(creq + REQ_SEQ) != last_call) { ok = 1; break; }
                YieldProcessor();
                if (spin && i > (1 << 22)) break;
            }
            if (ok) continue;
            if (ld32_acq(cm + M_STATE) == ST_ERROR) { FAIL("el módulo está en error (código %u)", rd32(cm + M_ERROR_CODE)); goto fin; }
            xchg32(cw + W_WORLD_SLEEPING, 1);
            if (ld_acq(cm + M_DONE_SEQ) == kseq || ld_acq(creq + REQ_SEQ) != last_call) { xchg32(cw + W_WORLD_SLEEPING, 0); continue; }
            DWORD w = WaitForMultipleObjects(2, wait_h, FALSE, 5000);
            xchg32(cw + W_WORLD_SLEEPING, 0);
            if (w == WAIT_OBJECT_0 + 1) { DWORD c; GetExitCodeProcess(proc, &c); FAIL("el módulo se cerró (código %lu)", c); goto fin; }
            if (w == WAIT_TIMEOUT && ld32_acq(cm + M_STATE) == ST_RUNNING) {
                static uint64_t hb_prev; uint64_t hb = rd64(cm + M_HEARTBEAT);
                if (hb == hb_prev) { FAIL("el módulo no responde (latido quieto)"); goto fin; }
                hb_prev = hb;
            }
        }
        if (ld32_acq(cm + M_STATE) == ST_ERROR) { FAIL("el módulo está en error (código %u)", rd32(cm + M_ERROR_CODE)); goto fin; }
        int64_t got = (int64_t)rd64(cm + M_REACHED_NS);
        uint32_t why = rd32(cm + M_END_REASON);
        if (why == 1) { cuts++; if (got < reached || got >= target) FAIL("corte anticipado fuera de la corrida"); }
        else {
            int64_t e = got - target;
            if (e < 0 || e >= 4) FAIL("reachedNs - targetNs = %lld ns en la corrida %llu", (long long)e, (unsigned long long)kseq);
            if (e > max_err) max_err = e;
        }
        consume_m2w(reached, target);
        if (trace_out) fprintf(trace_out, "C %llu %lld %llu\n", (unsigned long long)kseq, (long long)got, (unsigned long long)rd64(st + S_INSTRUCTIONS));
        reached = got;
        runs++;
        if (a_ns >= 0 && !w_a && reached >= a_ns) { w_a = now_s(); r_a = reached; runs_a = runs; instr_a = rd64(st + S_INSTRUCTIONS); idle_a = rd64(st + S_IDLE_VIRTUAL_NS); wait_a = rd64(st + S_WAIT_WALL_NS); }
        if (a_ns >= 0 && w_a && !w_b && reached >= b_ns) {
            w_b = now_s();
            double virt = (reached - r_a) / 1e9, pared = w_b - w_a;
            fprintf(stderr, "MEDIDA cuanto_ns=%lld virtual_s=%.3f pared_s=%.4f factor=%.4f corridas=%llu "
                    "minstr_s=%.1f ocioso=%.1f%% espera_micro_s=%.3f\n",
                    (long long)(q_win ? q_win : q), virt, pared, virt / pared, (unsigned long long)(runs - runs_a),
                    (rd64(st + S_INSTRUCTIONS) - instr_a) / pared / 1e6, 100.0 * (rd64(st + S_IDLE_VIRTUAL_NS) - idle_a) / 1e9 / virt,
                    (rd64(st + S_WAIT_WALL_NS) - wait_a) / 1e9);
        }
    }
fin:;
    double t_close = now_s();
    send_msg("{\"type\":\"shutdown\"}");
    DWORD wr = WaitForSingleObject(proc, 5000), code = 99;
    GetExitCodeProcess(proc, &code);
    double close_ms = (now_s() - t_close) * 1e3;
    fprintf(stderr, "cierre: %s en %.0f ms, código %lu\n", wr == WAIT_OBJECT_0 ? "salió" : "NO salió", close_ms, code);
    if (wr != WAIT_OBJECT_0 || code != 0 || close_ms > 2000) FAIL("el cierre no fue limpio");
    fprintf(stderr, "corridas %llu (cortes %llu), max(reached-target) %lld ns, instr %llu, paradas internas %llu, llamadas %llu (I2C %d inicios, %d lecturas), "
            "ADC %llu, desconocidos %llu, UART0 %llu B, baud0 %u, rx perdidos %u, ocioso %.3f s virtuales, PIN_STATE %llu, PWM %llu, NOTICE %llu, tcp %ld B\n",
            (unsigned long long)runs, (unsigned long long)cuts, (long long)max_err, (unsigned long long)rd64(st + S_INSTRUCTIONS),
            (unsigned long long)rd64(st + S_INTERNAL_STOPS), (unsigned long long)rd64(st + S_CALLS), i2c_starts, i2c_reads,
            (unsigned long long)rd64(st + S_ADC_CONVERSIONS), (unsigned long long)rd64(st + S_UNKNOWN_RECORDS), (unsigned long long)uart_bytes,
            rd32(st + S_UART_BAUD), rd32(st + S_UART_RX_DROPPED), rd64(st + S_IDLE_VIRTUAL_NS) / 1e9,
            (unsigned long long)n_rec[1], (unsigned long long)n_rec[2], (unsigned long long)n_rec[6], tcp_got);
    if (want_sha) {
        UCHAR h[32]; BCryptFinishHash(sha, h, 32, 0);
        fprintf(stderr, "M2W SHA-256 ");
        for (int i = 0; i < 32; i++) fprintf(stderr, "%02x", h[i]);
        fprintf(stderr, "\n");
    }
    DeleteFileA(flash_copy);
    if (uart_path) fclose(uart_out);
    fprintf(stderr, "%s\n", fails ? "MAL" : "BIEN");
    return fails ? 1 : 0;
}
