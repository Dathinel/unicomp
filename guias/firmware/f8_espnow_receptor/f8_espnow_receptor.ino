// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

// F8: receptor de ESP-NOW. Cuenta lo que llega y mide, con la hora de su propio reloj contra la que trae el mensaje, cuánto tardó:
// una vez por segundo imprime «RESUMEN n=… suma_us=… min_us=… max_us=… repetidos=… rssi=… ultimo=…» (acumulado).
// Los relojes de los dos micros no empiezan a la vez: lo que vale es la diferencia entre dos corridas (la latencia configurada).
#include <WiFi.h>
#include <esp_now.h>

struct Mensaje { uint32_t seq; uint32_t t_us; };

#define MAX_MENSAJES 2048
static uint8_t visto[MAX_MENSAJES / 8];
volatile uint32_t n = 0, repetidos = 0, ultimo = 0;
volatile int64_t suma = 0;
volatile int32_t minimo = 0x7FFFFFFF, maximo = (int32_t)0x80000000;
volatile int rssi_suma = 0;

void alRecibir(const esp_now_recv_info_t *info, const uint8_t *datos, int largo) {
  uint32_t t = (uint32_t)micros();
  if (largo != (int)sizeof(Mensaje)) return;
  Mensaje m;
  memcpy(&m, datos, sizeof m);
  if (m.seq >= MAX_MENSAJES) return;
  if (visto[m.seq / 8] & (1 << (m.seq % 8))) { repetidos++; return; }
  visto[m.seq / 8] |= 1 << (m.seq % 8);
  int32_t d = (int32_t)(t - m.t_us);
  suma += d;
  if (d < minimo) minimo = d;
  if (d > maximo) maximo = d;
  rssi_suma += info->rx_ctrl->rssi;
  ultimo = m.seq;
  n++;
}

void setup() {
  Serial.begin(115200);
  WiFi.mode(WIFI_STA);
  WiFi.disconnect();
  if (esp_now_init() != ESP_OK) { Serial.println("RECEPTOR_ERROR esp_now_init"); return; }
  esp_now_register_recv_cb(alRecibir);
  Serial.println("RECEPTOR_LISTO");
}

void loop() {
  delay(1000);
  uint32_t c = n;
  Serial.printf("RESUMEN n=%u suma_us=%lld min_us=%d max_us=%d dup=%u rssi=%.1f ultimo=%u\n", (unsigned)c, (long long)suma, (int)minimo, (int)maximo,
                (unsigned)repetidos, c ? (double)rssi_suma / c : 0.0, (unsigned)ultimo);
}
