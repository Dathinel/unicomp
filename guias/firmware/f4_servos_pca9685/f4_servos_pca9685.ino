// Unicomp F4: seis servos SG90 en los canales 0 a 5 de un PCA9685 (0x40) con Adafruit_PWMServoDriver. Cada canal va a
// 30·n grados (0, 30, 60, 90, 120 y 150). Montaje: VCC a 3V3, GND, SDA a G21 y SCL a G22 con 4,7 kΩ a 3V3; la señal de
// cada servo a PWMn.
//
// Si la biblioteca no está en el bloc, el sketch trae una copia de lo que hace Adafruit_PWMServoDriver 3.0 en el bus (los
// mismos registros, en el mismo orden y con las mismas cuentas), para probar el PCA9685 igual; con la biblioteca instalada
// se usa la de verdad sin tocar nada.
#include <Wire.h>

#if __has_include(<Adafruit_PWMServoDriver.h>)
#include <Adafruit_PWMServoDriver.h>
#define BIBLIOTECA "Adafruit_PWMServoDriver"
#else
#define BIBLIOTECA "copia del protocolo de Adafruit_PWMServoDriver 3.0"
class Adafruit_PWMServoDriver {
 public:
  explicit Adafruit_PWMServoDriver(uint8_t addr = 0x40) : _addr(addr) {}
  bool begin(uint8_t prescale = 0) {
    Wire.begin();
    reset();
    if (prescale) return false;
    setPWMFreq(1000);
    return true;
  }
  void reset() {
    write8(0x00, 0x80);  // MODE1_RESTART
    delay(10);
  }
  void setPWMFreq(float freq) {
    if (freq < 1) freq = 1;
    if (freq > 3500) freq = 3500;
    float prescaleval = ((_osc / (freq * 4096.0)) + 0.5) - 1;
    if (prescaleval < 3) prescaleval = 3;
    if (prescaleval > 255) prescaleval = 255;
    uint8_t prescale = (uint8_t)prescaleval;
    uint8_t oldmode = read8(0x00);
    uint8_t newmode = (oldmode & ~0x80) | 0x10;  // a dormir
    write8(0x00, newmode);
    write8(0xFE, prescale);
    write8(0x00, oldmode);
    delay(5);
    write8(0x00, oldmode | 0x80 | 0x20);  // RESTART y auto-incremento
  }
  uint8_t setPWM(uint8_t num, uint16_t on, uint16_t off) {
    Wire.beginTransmission(_addr);
    Wire.write(0x06 + 4 * num);
    Wire.write(on);
    Wire.write(on >> 8);
    Wire.write(off);
    Wire.write(off >> 8);
    return Wire.endTransmission();
  }

 private:
  uint8_t read8(uint8_t reg) {
    Wire.beginTransmission(_addr);
    Wire.write(reg);
    Wire.endTransmission();
    Wire.requestFrom(_addr, (uint8_t)1);
    return Wire.read();
  }
  void write8(uint8_t reg, uint8_t value) {
    Wire.beginTransmission(_addr);
    Wire.write(reg);
    Wire.write(value);
    Wire.endTransmission();
  }
  uint8_t _addr;
  float _osc = 25000000;
};
#endif

Adafruit_PWMServoDriver pwm = Adafruit_PWMServoDriver();

// Cuentas de 4096 a 50 Hz: 500 µs y 2400 µs (el recorrido del SG90).
const uint16_t SERVOMIN = 102, SERVOMAX = 492;

void setup() {
  Serial.begin(115200);
  Serial.println("# con " BIBLIOTECA);
  pwm.begin();
  pwm.setPWMFreq(50);
  delay(10);
  for (uint8_t n = 0; n < 6; n++) {
    uint16_t ticks = map(30 * n, 0, 180, SERVOMIN, SERVOMAX);
    pwm.setPWM(n, 0, ticks);
    Serial.printf("# servo %u a %u grados (%u cuentas)\n", n, 30 * n, ticks);
  }
  Serial.println("# servos listos");
}

void loop() {
  delay(1000);
}
