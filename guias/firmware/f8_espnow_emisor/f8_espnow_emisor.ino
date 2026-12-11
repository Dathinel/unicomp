// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

// F8: emisor de ESP-NOW. Manda MENSAJES mensajes numerados cada PERIODO_MS ms (10), con la hora del emisor (micros) dentro, a la dirección
// de difusión (sin ACK ni reintentos: lo que no llega es de la radio) o, con UNICAST = 1, a la MAC del receptor (con ACK).
// Imprime «EMISOR_FIN enviados=… ok=… fallo=…» cuando acaba (ok y fallo son los de la retrollamada de envío).
#include <WiFi.h>
#include <esp_now.h>

#ifndef MENSAJES
#define MENSAJES 1000
#endif
#ifndef PERIODO_MS
#define PERIODO_MS 10
#endif
#ifndef UNICAST
#define UNICAST 0
#endif

static const uint8_t DIFUSION[6] = {0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF};
static const uint8_t RECEPTOR[6] = {0x24, 0x0A, 0xC4, 0x00, 0x00, 0x09};   // la MAC que Unicomp da a M9

struct Mensaje { uint32_t seq; uint32_t t_us; };

volatile uint32_t ok = 0, fallo = 0;
uint32_t seq = 0;
bool terminado = false;

void alEnviar(const wifi_tx_info_t *info, esp_now_send_status_t estado) {
  if (estado == ESP_NOW_SEND_SUCCESS) ok++; else fallo++;
}

void setup() {
  Serial.begin(115200);
  WiFi.mode(WIFI_STA);
  WiFi.disconnect();
  if (esp_now_init() != ESP_OK) { Serial.println("EMISOR_ERROR esp_now_init"); return; }
  esp_now_register_send_cb(alEnviar);
  esp_now_peer_info_t par = {};
  memcpy(par.peer_addr, UNICAST ? RECEPTOR : DIFUSION, 6);
  par.channel = 0;
  par.encrypt = false;
  if (esp_now_add_peer(&par) != ESP_OK) { Serial.println("EMISOR_ERROR add_peer"); return; }
  Serial.println("EMISOR_LISTO");
  delay(1000);   // el receptor tiene que estar escuchando
}

void loop() {
  if (seq < MENSAJES) {
    Mensaje m = {seq, (uint32_t)micros()};
    esp_now_send(UNICAST ? RECEPTOR : DIFUSION, (const uint8_t *)&m, sizeof m);
    seq++;
    delay(PERIODO_MS);
  } else if (!terminado) {
    delay(500);
    Serial.printf("EMISOR_FIN enviados=%u ok=%u fallo=%u\n", (unsigned)seq, (unsigned)ok, (unsigned)fallo);
    terminado = true;
  } else {
    delay(1000);
  }
}
