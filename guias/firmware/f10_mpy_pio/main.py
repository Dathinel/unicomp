# Parpadeo por PIO en la Pico (F10), el ejemplo de la documentación de MicroPython: una máquina PIO a 2000 Hz enciende y apaga el
# LED de la placa (GP25) con instrucciones de 32 ciclos; 80 ms encendido y 80 apagado, sin el procesador.
import rp2
from machine import Pin

@rp2.asm_pio(set_init=rp2.PIO.OUT_LOW)
def blink():
    wrap_target()
    set(pins, 1)   [31]
    nop()          [31]
    nop()          [31]
    nop()          [31]
    nop()          [31]
    set(pins, 0)   [31]
    nop()          [31]
    nop()          [31]
    nop()          [31]
    nop()          [31]
    wrap()

sm = rp2.StateMachine(0, blink, freq=2000, set_base=Pin(25))
sm.active(1)
