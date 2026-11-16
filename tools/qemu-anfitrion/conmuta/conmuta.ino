// F1.2: conmuta G2 tan rápido como puede (un PIN_STATE por flanco) para llenar M2W y forzar el corte anticipado.
#include <soc/gpio_struct.h>

void setup() {
  Serial.begin(115200);
  pinMode(2, OUTPUT);
  Serial.println("# conmuta listo");
}

void loop() {
  for (int i = 0; i < 100000; i++) { GPIO.out_w1ts = 1 << 2; GPIO.out_w1tc = 1 << 2; }
  Serial.printf("%lu\n", (unsigned long)millis());
}
