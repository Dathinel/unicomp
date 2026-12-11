// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

// Unicomp F4: seis servos SG90 en los canales 0 a 5 de un PCA9685 (0x40) con Adafruit_PWMServoDriver. Cada canal va a
// 30·n grados (0, 30, 60, 90, 120 y 150). Montaje: VCC a 3V3, GND, SDA a G21 y SCL a G22 con 4,7 kΩ a 3V3; la señal de
// cada servo a PWMn.
//
// Con Adafruit PWM Servo Driver Library (y Adafruit BusIO) del bloc, sin cambios.
#include <Wire.h>

#include <Adafruit_PWMServoDriver.h>

Adafruit_PWMServoDriver pwm = Adafruit_PWMServoDriver();

// Cuentas de 4096 a 50 Hz: 500 µs y 2400 µs (el recorrido del SG90).
const uint16_t SERVOMIN = 102, SERVOMAX = 492;

void setup() {
  Serial.begin(115200);
  Serial.println("# con Adafruit_PWMServoDriver");
  pwm.begin();
  pwm.setPWMFreq(50);
  delay(10);
  for (uint8_t n = 0; n < 6; n++) {
    uint16_t ticks = map(30 * n, 0, 180, SERVOMIN, SERVOMAX);
    pwm.setPWM(n, 0, ticks);
    Serial.printf("# servo %u a %u grados (%u cuentas)\n", n, 30 * n, ticks);
  }
  Serial.println("# servos listos");
}

void loop() {
  delay(1000);
}
