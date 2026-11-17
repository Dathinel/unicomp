// SPDX-License-Identifier: GPL-2.0-or-later
// La tabla del ADC del ESP32 emulado (diseno-micros-fisica.md §2.4.7, «La tabla»): para ADC1 y ADC2 y las cuatro atenuaciones,
// la tensión en mV que el núcleo de Arduino da a cada una de las 4096 cuentas, con la misma calibración que analogReadMilliVolts
// (esp32-hal-adc.c: adc_cali_create_scheme_line_fitting con la unidad, 12 bits y la atenuación) y el eFuse del módulo
// (ADC_VREF = 1100 mV). La saca build\medir-tabla-adc.ps1 por la UART y la deja en native\unicomp-mcu-esp32\adc-esp32-vref1100.csv.
#include "esp_adc/adc_cali.h"
#include "esp_adc/adc_cali_scheme.h"

static adc_cali_handle_t cali[2][4];

void setup() {
  Serial.begin(921600);
  delay(10);
  for (int u = 0; u < 2; u++)
    for (int a = 0; a < 4; a++) {
      adc_cali_line_fitting_config_t c = {};
      c.unit_id = u == 0 ? ADC_UNIT_1 : ADC_UNIT_2;
      c.atten = (adc_atten_t)a;
      c.bitwidth = ADC_BITWIDTH_12;
      esp_err_t e = adc_cali_create_scheme_line_fitting(&c, &cali[u][a]);
      if (e != ESP_OK) Serial.printf("# ADC%d atenuacion %d: adc_cali_create_scheme_line_fitting dio %d\n", u + 1, a, (int)e);
    }
  Serial.printf("# arduino-esp32 %d.%d.%d, line fitting, eFuse ADC_VREF\n", ESP_ARDUINO_VERSION_MAJOR, ESP_ARDUINO_VERSION_MINOR, ESP_ARDUINO_VERSION_PATCH);
  Serial.println("raw,adc1_a0,adc1_a1,adc1_a2,adc1_a3,adc2_a0,adc2_a1,adc2_a2,adc2_a3");
  for (int raw = 0; raw < 4096; raw++) {
    Serial.print(raw);
    for (int u = 0; u < 2; u++)
      for (int a = 0; a < 4; a++) {
        int mv = -1;
        if (cali[u][a] == nullptr || adc_cali_raw_to_voltage(cali[u][a], raw, &mv) != ESP_OK) mv = -1;
        Serial.print(',');
        Serial.print(mv);
      }
    Serial.println();
  }
  Serial.println("# fin");
}

void loop() {
  delay(1000);
}
