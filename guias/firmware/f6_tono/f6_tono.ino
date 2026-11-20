// F6: tone(G25, 440) con un zumbador pasivo en G25. El motor de audio de Unicomp sintetiza la onda del PWM (LEDC) a su frecuencia exacta
// y la entrega al IAudioSink (la salida de sonido de la App, o la memoria en las pruebas): la prueba mide 440 Hz con una FFT.
const int ZUMBADOR = 25;

void setup() {
  Serial.begin(115200);
  tone(ZUMBADOR, 440);
  Serial.println("tone(25, 440)");
}

void loop() {
  delay(1000);
}
