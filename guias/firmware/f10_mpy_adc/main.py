# El ADC en la Pico (F10): GP26 (ADC0) en voltios y el sensor de temperatura del RP2040 (canal 4), cada segundo.
from machine import ADC
import time

pot = ADC(26)
sensor = ADC(4)
while True:
    v = pot.read_u16() * 3.3 / 65535
    t = 27 - (sensor.read_u16() * 3.3 / 65535 - 0.706) / 0.001721
    print("GP26 = {:.3f} V  T = {:.1f} °C".format(v, t))
    time.sleep(1)
