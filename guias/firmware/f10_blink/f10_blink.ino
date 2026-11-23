// Blink en la Pico (F10): el LED de la placa (GP25, LED_BUILTIN) y uno del montaje en GP15 cambian cada segundo.
void setup() {
  pinMode(LED_BUILTIN, OUTPUT);
  pinMode(15, OUTPUT);
}

void loop() {
  digitalWrite(LED_BUILTIN, HIGH);
  digitalWrite(15, HIGH);
  delay(1000);
  digitalWrite(LED_BUILTIN, LOW);
  digitalWrite(15, LOW);
  delay(1000);
}
