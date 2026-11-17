// Unicomp F4: lee un DS18B20 en G4 (DQ con 4,7 kΩ a 3V3; VDD a 3V3; GND) y escribe «T_C=…» cada segundo.
//
// Con OneWire y DallasTemperature en el bloc usa las de verdad. Sin ellas, el sketch habla 1-Wire a mano con las mismas
// franjas que la biblioteca OneWire 2.3 en el ESP32 (reinicio de 480 µs y muestra a los 70; escribir 1: 10 µs bajo; escribir
// 0: 65 µs; leer: 3 µs bajo y muestra a los 10 más) y las órdenes de DallasTemperature (SKIP ROM, CONVERT T, READ
// SCRATCHPAD con su CRC).
#define PIN_DQ 4

#if __has_include(<DallasTemperature.h>)
#include <OneWire.h>
#include <DallasTemperature.h>
#define BIBLIOTECA "DallasTemperature"
OneWire oneWire(PIN_DQ);
DallasTemperature sensors(&oneWire);

void setup() {
  Serial.begin(115200);
  Serial.println("# con " BIBLIOTECA);
  sensors.begin();
}

void loop() {
  sensors.requestTemperatures();
  float t = sensors.getTempCByIndex(0);
  Serial.printf("T_C=%.4f\n", t);
  delay(1000);
}
#else
#define BIBLIOTECA "1-Wire a mano"

static bool owReset() {
  // Solo por la simulación: un flanco en DQ 1,2 ms antes pone el micro emulado en modo fino (cuantos de 5 µs) y el reinicio
  // ya va con la latencia corta. Sin esto, la conversación empieza con el cuanto de 1 ms y el reinicio llega recortado (ver
  // «F4. Comportamientos» en diseno-micros-fisica.md). En la placa real no hace nada: la línea ya está alta por su pull-up.
  digitalWrite(PIN_DQ, HIGH);
  pinMode(PIN_DQ, OUTPUT);
  delayMicroseconds(1200);
  noInterrupts();
  digitalWrite(PIN_DQ, LOW);
  delayMicroseconds(480);
  pinMode(PIN_DQ, INPUT);
  delayMicroseconds(70);
  bool presence = digitalRead(PIN_DQ) == LOW;
  interrupts();
  delayMicroseconds(410);
  return presence;
}

static void owWriteBit(bool bit) {
  noInterrupts();
  pinMode(PIN_DQ, OUTPUT);
  digitalWrite(PIN_DQ, LOW);
  delayMicroseconds(bit ? 10 : 65);
  pinMode(PIN_DQ, INPUT);
  interrupts();
  delayMicroseconds(bit ? 55 : 5);
}

static bool owReadBit() {
  noInterrupts();
  pinMode(PIN_DQ, OUTPUT);
  digitalWrite(PIN_DQ, LOW);
  delayMicroseconds(3);
  pinMode(PIN_DQ, INPUT);
  delayMicroseconds(10);
  bool bit = digitalRead(PIN_DQ) == HIGH;
  interrupts();
  delayMicroseconds(53);
  return bit;
}

static void owWrite(uint8_t b) {
  for (int i = 0; i < 8; i++) owWriteBit((b >> i) & 1);
}

static uint8_t owRead() {
  uint8_t b = 0;
  for (int i = 0; i < 8; i++) if (owReadBit()) b |= 1 << i;
  return b;
}

static uint8_t crc8(const uint8_t *data, int n) {
  uint8_t crc = 0;
  while (n--) {
    uint8_t in = *data++;
    for (int i = 0; i < 8; i++) {
      uint8_t mix = (crc ^ in) & 1;
      crc >>= 1;
      if (mix) crc ^= 0x8C;
      in >>= 1;
    }
  }
  return crc;
}

void setup() {
  Serial.begin(115200);
  Serial.println("# con " BIBLIOTECA);
  pinMode(PIN_DQ, INPUT);
}

void loop() {
  if (!owReset()) {
    Serial.println("# sin presencia");
    delay(1000);
    return;
  }
  owWrite(0xCC);
  owWrite(0x44);
  delay(800);
  if (!owReset()) {
    Serial.println("# sin presencia tras convertir");
    delay(1000);
    return;
  }
  owWrite(0xCC);
  owWrite(0xBE);
  uint8_t pad[9];
  for (int i = 0; i < 9; i++) pad[i] = owRead();
  if (crc8(pad, 8) != pad[8]) {
    Serial.printf("# CRC mal: %02X %02X %02X %02X %02X %02X %02X %02X %02X\n", pad[0], pad[1], pad[2], pad[3], pad[4], pad[5], pad[6], pad[7], pad[8]);
    delay(1000);
    return;
  }
  int16_t raw = (int16_t)(pad[1] << 8 | pad[0]);
  Serial.printf("T_C=%.4f\n", raw / 16.0);
  delay(1000);
}
#endif
