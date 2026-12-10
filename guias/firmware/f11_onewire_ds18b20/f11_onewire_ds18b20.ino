#include <OneWire.h>
#include <DallasTemperature.h>

// Blue Pill: DQ en PB12, resistencia de 4,7 kΩ entre DQ y 3V3.
OneWire bus(PB12);
DallasTemperature sensor(&bus);

void setup() {
  Serial.begin(115200);
  Serial.print("presencia: ");
  Serial.println(bus.reset());
  sensor.begin();
  Serial.print("sensores: ");
  Serial.println(sensor.getDeviceCount());
}

void loop() {
  sensor.requestTemperatures();
  Serial.println(sensor.getTempCByIndex(0), 4);
  delay(100);
}
