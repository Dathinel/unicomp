// AnalogReadSerial en la Pico (F10): lee GP26 (A0) y lo escribe por el USB (Serial). Con 3,3 V de referencia, 10 bits por omisión.
void setup() {
  Serial.begin(115200);
}

void loop() {
  int sensorValue = analogRead(A0);
  Serial.println(sensorValue);
  delay(100);
}
