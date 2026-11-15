// F0.2: el mismo patrón de la estación (softAP + servidor en el 3333), con o sin contraseña (-DCLAVE="...").
#include <WiFi.h>
#ifndef CLAVE
#define CLAVE nullptr
#endif
WiFiServer servidor(3333);
WiFiClient cliente;

void setup() {
  Serial.begin(115200);
  WiFi.mode(WIFI_AP);
  Serial.printf("# softAP %s\n", WiFi.softAP("PruebaAP", CLAVE) ? "ok" : "fallo");
  servidor.begin();
}

void loop() {
  WiFiClient nuevo = servidor.accept();
  if (nuevo) { cliente = nuevo; Serial.println("# cliente TCP conectado"); cliente.print("hola desde el ESP32 emulado\n"); }
  if (cliente && cliente.available()) { String s = cliente.readStringUntil('\n'); Serial.printf("# TCP -> %s\n", s.c_str()); cliente.printf("eco: %s\n", s.c_str()); }
  delay(10);
}
