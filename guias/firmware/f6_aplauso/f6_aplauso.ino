// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

// F6: un aplauso en el micrófono (MAX4466) enciende un LED por umbral. El micrófono está polarizado a VCC/2; el nivel medio sigue despacio
// ese reposo y el LED se enciende 300 ms cuando la lectura se aparta del medio más que el umbral (un aplauso mueve ~±700 mV, el ruido ~±20 mV).
const int MICROFONO = 34;     // ADC1_CH6
const int LED = 2;
const int UMBRAL = 250;       // cuentas de 12 bits con 11 dB de atenuación (≈ 0,76 mV por cuenta: 190 mV)
const unsigned long MANTENER_MS = 300;

float medio = 2048;
unsigned long hasta = 0;

void setup() {
  Serial.begin(115200);
  pinMode(LED, OUTPUT);
  analogReadResolution(12);
  analogSetPinAttenuation(MICROFONO, ADC_11db);
  medio = analogRead(MICROFONO);
  Serial.println("escuchando");
}

void loop() {
  int lectura = analogRead(MICROFONO);
  medio += (lectura - medio) * 0.002f;
  if (abs(lectura - medio) > UMBRAL) {
    if (millis() >= hasta) Serial.println("aplauso");
    hasta = millis() + MANTENER_MS;
  }
  digitalWrite(LED, millis() < hasta ? HIGH : LOW);
  delay(1);
}
