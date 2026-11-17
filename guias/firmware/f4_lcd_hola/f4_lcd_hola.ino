// Unicomp F4: LiquidCrystal_I2C (la del bloc de Arduino, sin cambios) escribe «Hola» en un LCD 1602 con la mochila
// PCF8574 en 0x27. Montaje: VCC a 5V, GND, SDA a G21 y SCL a G22 con 4,7 kΩ a 3V3 en cada línea.
#include <Wire.h>
#include <LiquidCrystal_I2C.h>

LiquidCrystal_I2C lcd(0x27, 16, 2);

void setup() {
  Serial.begin(115200);
  lcd.init();
  lcd.backlight();
  lcd.setCursor(0, 0);
  lcd.print("Hola");
  lcd.setCursor(0, 1);
  lcd.print("Unicomp F4");
  Serial.println("# lcd listo");
}

void loop() {
  delay(1000);
}
