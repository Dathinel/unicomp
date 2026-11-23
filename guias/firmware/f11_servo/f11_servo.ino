// Servo en la Blue Pill (F11): barre de 0° a 180° y vuelve, un grado cada 15 ms, con el servo en PA8. Servo.h del núcleo STM32 saca
// los pulsos con un temporizador por interrupciones (544 µs a 0°, 2400 µs a 180°, cada 20 ms).
#include <Servo.h>

Servo servo;

void setup() {
  servo.attach(PA8);
}

void loop() {
  for (int pos = 0; pos <= 180; pos++) { servo.write(pos); delay(15); }
  for (int pos = 180; pos >= 0; pos--) { servo.write(pos); delay(15); }
}
