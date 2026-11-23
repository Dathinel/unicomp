// Servo en la Pico (F10): barre de 0° a 180° y vuelve, un grado cada 15 ms, con el servo en GP15. En Arduino-Pico, Servo.h saca
// los pulsos con una máquina PIO (1000 µs a 0°, 2000 µs a 180° sin calibrar, cada 20 ms).
#include <Servo.h>

Servo servo;

void setup() {
  servo.attach(15);
}

void loop() {
  for (int pos = 0; pos <= 180; pos++) { servo.write(pos); delay(15); }
  for (int pos = 180; pos >= 0; pos--) { servo.write(pos); delay(15); }
}
