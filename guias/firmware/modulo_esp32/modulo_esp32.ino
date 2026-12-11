// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

// Unicomp, ronda del emulador (diseno-micros-fisica.md, «Resultado de la ronda del emulador, 17-nov»): lo que el ESP32
// emulado tiene que hacer como la placa. Montaje: un dispositivo SPI con el CS en G5 (VSPI: SCK G18, MISO G19, MOSI G23), uno
// UART en la UART2 (RX G16, TX G17) que contesta en mayúsculas y G27 sin nada conectado.
#include <SPI.h>

const int PIN_CS = 5;

void setup() {
  Serial.begin(115200);
  Serial.println("# arranca");

  // INPUT_PULLUP en un pad RTC: el pull-up lo da RTC_IO, no el IO_MUX.
  pinMode(27, INPUT_PULLUP);
  delay(5);
  Serial.printf("G27=%d\n", digitalRead(27));

  // SPI con el CS por GPIO: sin CS nadie contesta (0xFF); con CS, el dispositivo devuelve el complemento de cada byte.
  pinMode(PIN_CS, OUTPUT);
  digitalWrite(PIN_CS, HIGH);
  SPI.begin();
  SPI.beginTransaction(SPISettings(1000000, MSBFIRST, SPI_MODE0));
  uint8_t sinCs = SPI.transfer(0x41);
  digitalWrite(PIN_CS, LOW);
  uint8_t a = SPI.transfer(0x41);
  uint8_t b = SPI.transfer(0x20);
  digitalWrite(PIN_CS, HIGH);
  SPI.endTransaction();
  Serial.printf("SPI=%02X %02X %02X\n", sinCs, a, b);

  // UART2 hacia un dispositivo y su respuesta de vuelta.
  Serial2.begin(9600, SERIAL_8N1, 16, 17);
  Serial2.print("hola\n");
  String r = Serial2.readStringUntil('\n');
  Serial.printf("UART=%s\n", r.c_str());

  // Un periférico que el ESP32 emulado no tiene (el contador de pulsos): lee 0 y avisa.
  volatile uint32_t *pcnt = (volatile uint32_t *)0x3FF57000;
  Serial.printf("PCNT=%u\n", (unsigned)*pcnt);
  Serial.println("# listo");
}

void loop() {
  delay(100);
}
