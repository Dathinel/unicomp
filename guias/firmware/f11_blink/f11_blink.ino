// Blink en la Blue Pill (F11): el LED de la placa va en PC13 y se enciende con 0 (está entre 3V3 y el pin). Un segundo encendido y
// otro apagado; el LED de PB12 (con su resistencia a masa) sigue al de la placa al revés, para verlo en el montaje.
void setup() {
  pinMode(LED_BUILTIN, OUTPUT);
  pinMode(PB12, OUTPUT);
}

void loop() {
  digitalWrite(LED_BUILTIN, LOW);
  digitalWrite(PB12, HIGH);
  delay(1000);
  digitalWrite(LED_BUILTIN, HIGH);
  digitalWrite(PB12, LOW);
  delay(1000);
}
