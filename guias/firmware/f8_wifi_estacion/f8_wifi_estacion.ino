// F8: Wi-Fi en modo estación. Escanea las redes, se une a la del montaje y dice su estado. La red del montaje la pone Unicomp
// (Preferencias › Micros y física › Red Wi-Fi del montaje); aquí se pide por su nombre.
#include <WiFi.h>

#ifndef RED
#define RED "RedDelMontaje"
#endif

void setup() {
  Serial.begin(115200);
  WiFi.mode(WIFI_STA);
  WiFi.disconnect();
  delay(100);
  int n = WiFi.scanNetworks();
  Serial.printf("REDES %d\n", n);
  for (int i = 0; i < n; i++) Serial.printf("RED %d %s\n", i, WiFi.SSID(i).c_str());
  WiFi.begin(RED);   // la red del montaje es abierta: con clave, el controlador rechaza una red sin WPA2
  for (int i = 0; i < 400 && WiFi.status() != WL_CONNECTED; i++) delay(50);
  Serial.printf("ESTADO %d\n", (int)WiFi.status());
  if (WiFi.status() == WL_CONNECTED) Serial.printf("WIFI_OK ssid=%s ip=%s\n", WiFi.SSID().c_str(), WiFi.localIP().toString().c_str());
}

void loop() {
  delay(1000);
}
