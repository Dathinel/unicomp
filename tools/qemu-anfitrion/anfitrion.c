// SPDX-License-Identifier: GPL-2.0-or-later
// Anfitrión mínimo de F0 (proceso aparte de Unicomp.exe): carga libqemu-xtensa.dll del fork de lcgamboa,
// registra las retrollamadas de PICSimLab y arranca la máquina esp32-picsimlab con los argumentos de QEMU.
//
//   anfitrion.exe [opciones] -- <argumentos de qemu-system-xtensa>
//   --dll RUTA            libqemu-xtensa.dll (por omisión, junto al exe)
//   --i2c 38,77           direcciones (hex) que responden ACK; el resto, NACK. Las lecturas dan 0x00..
//   --adc CANAL=CUENTA    valor crudo de 12 bits del canal (0-7 ADC1, 8-17 ADC2); repetible
//   --pulsos GPIO,HZ      onda cuadrada en ese GPIO desde t=1 s virtual (reloj de QEMU)
//   --enviar MS:TEXTO     escribe TEXTO+\n en la UART0 al llegar a MS ms virtuales; repetible
//   --cuanto NS           temporizador virtual cada NS y barrera con un hilo «mundo» (memoria compartida)
//   --sinbarrera          con --cuanto: solo el temporizador, sin barrera
//   --medir A_MS,B_MS     tiempo de pared entre los ms virtuales A y B; al llegar a B imprime y sale
//   --pines               traza de write_pin/dir_pin con sello virtual (a stderr)
#include <windows.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>

typedef struct {
    void (*write_pin)(int pin, int value);
    void (*dir_pin)(int pin, int value);
    int (*i2c_event)(const uint8_t id, const uint8_t addr, const uint16_t event);
    uint8_t (*spi_event)(const uint8_t id, const uint16_t event);
    void (*uart_tx_event)(const uint8_t id, const uint8_t value);
    const short *pinmap;
    void (*rmt_event)(const uint8_t channel, const uint32_t config0, const uint32_t value);
} callbacks_t;

typedef void timer_cb(void *);
static void (*q_init)(int, char **);
static int (*q_main_loop)(void);
static void (*q_register)(void *);
static void (*q_set_pin)(int, int);
static void (*q_set_apin)(int, int);
static void (*q_uart_rx)(const int, const uint8_t *, int);
static uint32_t *(*q_internals)(int);
static int64_t (*q_clock_ns)(int);
static void (*q_timer_init)(void *, void *, int, int, int, timer_cb *, void *);
static void (*q_timer_mod)(void *, int64_t);
#define VIRTUAL 1

static short pinmap[41];
static uint8_t i2c_ack[128];
static int traza_pines;
static LARGE_INTEGER freq;

static double pared_s(void) { LARGE_INTEGER t; QueryPerformanceCounter(&t); return (double)t.QuadPart / freq.QuadPart; }
static double virt_ms(void) { return q_clock_ns(VIRTUAL) / 1e6; }

static void cb_write_pin(int pin, int v) { if (traza_pines) fprintf(stderr, "[%.6f ms] G%d=%d\n", virt_ms(), pin - 1, v); }
static void cb_dir_pin(int pin, int v) { if (traza_pines && pin > 0) fprintf(stderr, "[%.6f ms] dir G%d=%d\n", virt_ms(), pin - 1, v); }
static uint8_t cb_spi(const uint8_t id, const uint16_t ev) { (void)id; (void)ev; return 0xFF; }
static void cb_rmt(const uint8_t c, const uint32_t a, const uint32_t b) { (void)c; (void)a; (void)b; }
static void cb_uart(const uint8_t id, const uint8_t v) { if (id == 0) { fputc(v, stdout); if (v == '\n') fflush(stdout); } }

// Eventos de picsimlab_i2c: 0 START_RECV, 1 START_SEND, 3 FINISH, 4 NACK, 5 byte escrito (dato en el byte alto), 6 lectura.
static int i2c_n[2];
static int cb_i2c(const uint8_t id, const uint8_t addr, const uint16_t ev) {
    uint8_t e = ev & 0xFF;
    int ack = addr < 128 && i2c_ack[addr];
    if (e == 0 || e == 1 || e == 2) { if (ack) fprintf(stderr, "[%.3f ms] i2c%d start %s 0x%02X\n", virt_ms(), id, e ? "W" : "R", addr); return ack ? 0 : 1; }
    if (e == 5) { if (ack) fprintf(stderr, "[%.3f ms] i2c%d 0x%02X <- %02X\n", virt_ms(), id, addr, ev >> 8); return ack ? 0 : 1; }
    if (e == 6) return ack ? (i2c_n[id & 1]++ & 0xFF) : 0xFF;
    return 0;
}

// ---- reloj virtual: un temporizador de QEMU para pulsos, envíos, cuanto y medida
typedef struct { uint8_t mem[128]; } qtimer;   // shortcut: QEMUTimer opaco de 48 B en 9.2; revisar si cambia la versión de QEMU

static int pulso_gpio = -1, pulso_nivel;
static int64_t pulso_semi_ns;
static qtimer t_pulso;
static void tic_pulso(void *o) {
    (void)o; pulso_nivel ^= 1; q_set_pin(pulso_gpio + 1, pulso_nivel);
    q_timer_mod(&t_pulso, q_clock_ns(VIRTUAL) + pulso_semi_ns);
}

#define MAX_ENVIOS 16
static struct { int64_t ns; char txt[128]; qtimer t; } envios[MAX_ENVIOS];
static int n_envios;
static void tic_envio(void *o) {
    char *s = (char *)o; size_t n = strlen(s);
    fprintf(stderr, "[%.3f ms] UART0 <- %s\n", virt_ms(), s);
    s[n] = '\n'; q_uart_rx(0, (const uint8_t *)s, (int)n + 1); s[n] = 0;
}

static int64_t medir_a_ns = -1, medir_b_ns;
static double medir_a_s;
static double medir_t0, medir_cpu0;
static qtimer t_medir;
static double cpu_s(void) {
    FILETIME c, e, k, u; GetProcessTimes(GetCurrentProcess(), &c, &e, &k, &u);
    return ((((uint64_t)k.dwHighDateTime << 32) | k.dwLowDateTime) + (((uint64_t)u.dwHighDateTime << 32) | u.dwLowDateTime)) / 1e7;
}

static int64_t cuanto_ns, n_cuantos;
static LONG secuencia;   // de la barrera; aparte de n_cuantos, que --medir pone a cero
static int con_barrera = 1;
static qtimer t_cuanto;
static volatile LONG req, ack, mundo_duerme, micro_duerme;
static HANDLE ev_req, ev_ack;

// Espera activa breve (~2000 vueltas) y después evento de Windows, en los dos sentidos.
static void esperar(volatile LONG *v, LONG valor, volatile LONG *duerme, HANDLE ev) {
    for (int i = 0; i < 2000; i++) { if (*v == valor) return; YieldProcessor(); }
    InterlockedExchange(duerme, 1);
    while (*v != valor) WaitForSingleObject(ev, 1);
    InterlockedExchange(duerme, 0);
}
static void avisar(volatile LONG *v, LONG valor, volatile LONG *duerme, HANDLE ev) {
    InterlockedExchange(v, valor);
    if (*duerme) SetEvent(ev);
}
static DWORD WINAPI hilo_mundo(void *p) {
    (void)p;
    for (LONG k = 1;; k++) {
        esperar(&req, k, &mundo_duerme, ev_req);
        avisar(&ack, k, &micro_duerme, ev_ack);   // el mundo no hace nada: se mide solo la sincronización
    }
    return 0;
}
static void tic_cuanto(void *o) {
    (void)o; n_cuantos++;
    if (con_barrera) {
        LONG k = ++secuencia;
        avisar(&req, k, &mundo_duerme, ev_req);
        esperar(&ack, k, &micro_duerme, ev_ack);
    }
    q_timer_mod(&t_cuanto, q_clock_ns(VIRTUAL) + cuanto_ns);
}

static void tic_medir(void *o) {
    (void)o;
    if (medir_a_ns >= 0) {
        medir_t0 = pared_s(); medir_cpu0 = cpu_s(); medir_a_ns = -1; n_cuantos = 0;
        q_timer_mod(&t_medir, medir_b_ns);
        return;
    }
    double pared = pared_s() - medir_t0, cpu = cpu_s() - medir_cpu0, virt = medir_b_ns / 1e9 - medir_a_s;
    fflush(stdout);
    fprintf(stderr, "MEDIDA virtual_s=%.3f pared_s=%.4f factor=%.4f cpu_s=%.4f cuantos=%lld\n",
            virt, pared, virt / pared, cpu, (long long)n_cuantos);
    float *duty = (float *)q_internals(6);   // en %, ya calculado por esp32_ledc.c
    uint32_t *conf = q_internals(4), *frq = q_internals(5);
    for (int c = 0; c < 16; c++)
        if (duty[c] != 0 || conf[c]) fprintf(stderr, "LEDC canal %d conf0=0x%08X duty=%.2f%%\n", c, conf[c], duty[c]);
    for (int t = 0; t < 8; t++) if (frq[t]) fprintf(stderr, "LEDC temporizador %d freq=%u\n", t, frq[t]);
    fflush(stderr);
    ExitProcess(0);
}

static void *sym(HMODULE m, const char *n) {
    void *p = (void *)GetProcAddress(m, n);
    if (!p) { fprintf(stderr, "falta %s en la DLL\n", n); exit(2); }
    return p;
}

int main(int argc, char **argv) {
    QueryPerformanceFrequency(&freq);
    char dll[MAX_PATH];
    GetModuleFileNameA(NULL, dll, MAX_PATH);
    strcpy(strrchr(dll, '\\') + 1, "libqemu-xtensa.dll");
    int adc[18], n_adc = 0, adc_v[18], i = 1;
    for (; i < argc && strcmp(argv[i], "--"); i++) {
        const char *a = argv[i], *v = i + 1 < argc ? argv[i + 1] : "";
        if (!strcmp(a, "--dll")) { strncpy(dll, v, MAX_PATH - 1); i++; }
        else if (!strcmp(a, "--i2c")) { char *e; for (const char *p = v; *p; p = *e ? e + 1 : e) { long d = strtol(p, &e, 16); if (d > 0 && d < 128) i2c_ack[d] = 1; if (e == p) break; } i++; }
        else if (!strcmp(a, "--adc") && n_adc < 18) { sscanf(v, "%d=%d", &adc[n_adc], &adc_v[n_adc]); n_adc++; i++; }
        else if (!strcmp(a, "--pulsos")) { double hz; sscanf(v, "%d,%lf", &pulso_gpio, &hz); pulso_semi_ns = (int64_t)(5e8 / hz); i++; }
        else if (!strcmp(a, "--enviar") && n_envios < MAX_ENVIOS) { long long ms; int k; sscanf(v, "%lld:%n", &ms, &k); envios[n_envios].ns = ms * 1000000; strncpy(envios[n_envios].txt, v + k, 120); n_envios++; i++; }
        else if (!strcmp(a, "--cuanto")) { cuanto_ns = _atoi64(v); i++; }
        else if (!strcmp(a, "--sinbarrera")) con_barrera = 0;
        else if (!strcmp(a, "--medir")) { double x, y; sscanf(v, "%lf,%lf", &x, &y); medir_a_ns = (int64_t)(x * 1e6); medir_a_s = x / 1e3; medir_b_ns = (int64_t)(y * 1e6); i++; }
        else if (!strcmp(a, "--pines")) traza_pines = 1;
        else { fprintf(stderr, "opción desconocida: %s\n", a); return 2; }
    }
    // argv de QEMU: el nombre del programa y lo que va tras «--»
    int qargc = argc - i;
    char **qargv = &argv[i];
    qargv[0] = "qemu-system-xtensa";
    if (qargc < 1) qargc = 1;

    char dir[MAX_PATH];
    strcpy(dir, dll); *strrchr(dir, '\\') = 0;
    SetDllDirectoryA(dir);
    HMODULE m = LoadLibraryA(dll);
    if (!m) { fprintf(stderr, "no carga %s (error %lu)\n", dll, GetLastError()); return 2; }
    q_init = sym(m, "qemu_init"); q_main_loop = sym(m, "qemu_main_loop");
    q_register = sym(m, "qemu_picsimlab_register_callbacks"); q_set_pin = sym(m, "qemu_picsimlab_set_pin");
    q_set_apin = sym(m, "qemu_picsimlab_set_apin"); q_uart_rx = sym(m, "qemu_picsimlab_uart_receive");
    q_internals = sym(m, "qemu_picsimlab_get_internals"); q_clock_ns = sym(m, "qemu_clock_get_ns");
    q_timer_init = sym(m, "timer_init_full"); q_timer_mod = sym(m, "timer_mod");

    pinmap[0] = 40;
    for (int p = 1; p <= 40; p++) pinmap[p] = (short)(p - 1);   // pin p de la placa = GPIO p-1
    callbacks_t cb = { cb_write_pin, cb_dir_pin, cb_i2c, cb_spi, cb_uart, pinmap, cb_rmt };
    q_register(&cb);
    q_init(qargc, qargv);
    for (int k = 0; k < n_adc; k++) q_set_apin(adc[k], adc_v[k]);

    if (pulso_gpio >= 0) { q_timer_init(&t_pulso, NULL, VIRTUAL, 1, 0, tic_pulso, NULL); q_timer_mod(&t_pulso, 1000000000LL); }
    for (int k = 0; k < n_envios; k++) { q_timer_init(&envios[k].t, NULL, VIRTUAL, 1, 0, tic_envio, envios[k].txt); q_timer_mod(&envios[k].t, envios[k].ns); }
    if (cuanto_ns > 0) {
        ev_req = CreateEventA(NULL, FALSE, FALSE, NULL); ev_ack = CreateEventA(NULL, FALSE, FALSE, NULL);
        if (con_barrera) CreateThread(NULL, 0, hilo_mundo, NULL, 0, NULL);
        q_timer_init(&t_cuanto, NULL, VIRTUAL, 1, 0, tic_cuanto, NULL); q_timer_mod(&t_cuanto, q_clock_ns(VIRTUAL) + cuanto_ns);
    }
    if (medir_a_ns >= 0) { q_timer_init(&t_medir, NULL, VIRTUAL, 1, 0, tic_medir, NULL); q_timer_mod(&t_medir, medir_a_ns); }
    return q_main_loop();
}
