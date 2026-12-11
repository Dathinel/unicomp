# SPDX-License-Identifier: GPL-3.0-only
# Copyright (C) 2026 Dathinel
#
# This file is part of Unicomp, licensed under the GNU General Public
# License version 3 only, with an additional permission under section 7
# for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

"""
Funciones y clases del puerto RP2040 de MicroPython (la Pico).

Stubs escritos a mano para Unicomp a partir de la documentación de la librería rp2 de MicroPython (MIT):
solo firmas y constantes, para que Jedi complete rp2.PIO, rp2.StateMachine, @rp2.asm_pio y los demás.
"""

from typing import Any, Callable, Optional, Union

from machine import Pin

_PinLike = Union[Pin, int]

class PIO:
    """Uno de los dos bloques PIO del RP2040 (rp2.PIO(0) o rp2.PIO(1)), con 4 máquinas de estado cada uno."""

    IN_LOW: int
    IN_HIGH: int
    OUT_LOW: int
    OUT_HIGH: int
    SHIFT_LEFT: int
    SHIFT_RIGHT: int
    JOIN_NONE: int
    JOIN_TX: int
    JOIN_RX: int
    IRQ_SM0: int
    IRQ_SM1: int
    IRQ_SM2: int
    IRQ_SM3: int

    def __init__(self, id: int) -> None: ...
    def add_program(self, program: Any) -> None:
        """Carga el programa en la memoria de instrucciones del bloque."""
    def remove_program(self, program: Optional[Any] = None) -> None:
        """Quita el programa (o todos, sin argumento) de la memoria de instrucciones."""
    def state_machine(self, id: int, program: Optional[Any] = None, *args: Any, **kwargs: Any) -> "StateMachine":
        """La máquina de estado id (0–3) de este bloque, iniciada con el programa si se da."""
    def irq(self, handler: Optional[Callable[["PIO"], None]] = None, trigger: int = ..., hard: bool = False) -> Any:
        """La interrupción del bloque (sus banderas IRQ 0–3)."""

class StateMachine:
    """Una máquina de estado del PIO: rp2.StateMachine(id, programa, freq=..., set_base=Pin(...))."""

    def __init__(
        self,
        id: int,
        program: Optional[Any] = None,
        freq: int = ...,
        *,
        in_base: Optional[_PinLike] = None,
        out_base: Optional[_PinLike] = None,
        set_base: Optional[_PinLike] = None,
        jmp_pin: Optional[_PinLike] = None,
        sideset_base: Optional[_PinLike] = None,
        in_shiftdir: Optional[int] = None,
        out_shiftdir: Optional[int] = None,
        push_thresh: Optional[int] = None,
        pull_thresh: Optional[int] = None,
    ) -> None: ...
    def init(
        self,
        program: Any,
        freq: int = ...,
        *,
        in_base: Optional[_PinLike] = None,
        out_base: Optional[_PinLike] = None,
        set_base: Optional[_PinLike] = None,
        jmp_pin: Optional[_PinLike] = None,
        sideset_base: Optional[_PinLike] = None,
        in_shiftdir: Optional[int] = None,
        out_shiftdir: Optional[int] = None,
        push_thresh: Optional[int] = None,
        pull_thresh: Optional[int] = None,
    ) -> None:
        """Configura la máquina con el programa, la frecuencia (de 2 kHz a clk_sys) y los pines base."""
    def active(self, value: Optional[bool] = None) -> bool:
        """Arranca (1) o para (0) la máquina; sin argumento dice si está en marcha."""
    def restart(self) -> None:
        """Vuelve a empezar la máquina (contador de programa, FIFOs de desplazamiento y retardos)."""
    def exec(self, instr: Union[str, int]) -> None:
        """Ejecuta una instrucción suelta («set(pins, 1)» o su código de 16 bits)."""
    def get(self, buf: Optional[Any] = None, shift: int = 0) -> int:
        """Saca una palabra de la FIFO RX (espera si está vacía); con buf, la llena."""
    def put(self, value: Union[int, Any], shift: int = 0) -> None:
        """Mete una palabra (o un búfer) en la FIFO TX (espera si está llena)."""
    def rx_fifo(self) -> int:
        """Palabras que hay en la FIFO RX."""
    def tx_fifo(self) -> int:
        """Palabras que hay en la FIFO TX."""
    def irq(self, handler: Optional[Callable[["StateMachine"], None]] = None, trigger: int = 0, hard: bool = False) -> Any:
        """La interrupción de la máquina (la instrucción irq del programa)."""

def asm_pio(
    *,
    out_init: Union[int, tuple[int, ...], None] = None,
    set_init: Union[int, tuple[int, ...], None] = None,
    sideset_init: Union[int, tuple[int, ...], None] = None,
    side_pindir: bool = False,
    in_shiftdir: int = 0,
    out_shiftdir: int = 0,
    autopush: bool = False,
    autopull: bool = False,
    push_thresh: int = 32,
    pull_thresh: int = 32,
    fifo_join: int = 0,
) -> Callable[[Callable[..., Any]], Any]:
    """Decorador que ensambla la función como programa PIO (wrap_target, set, jmp, out, side, [retardo]...)."""

def asm_pio_encode(instr: str, sideset_count: int, sideset_opt: bool = False) -> int:
    """El código de 16 bits de una instrucción PIO («set(pins, 1)»), para StateMachine.exec."""

def bootsel_button() -> int:
    """1 si el botón BOOTSEL de la placa está pulsado."""

def country(code: Optional[str] = None) -> str:
    """El país del Wi-Fi (solo la Pico W)."""

class Flash:
    """La flash interna como dispositivo de bloques (el sistema de archivos de la Pico)."""

    def __init__(self, start: Optional[int] = None, len: Optional[int] = None) -> None: ...
    def readblocks(self, block_num: int, buf: Any, offset: int = 0) -> None: ...
    def writeblocks(self, block_num: int, buf: Any, offset: int = 0) -> None: ...
    def ioctl(self, cmd: int, arg: int) -> Optional[int]: ...

class DMA:
    """Un canal del DMA del RP2040: rp2.DMA() toma uno libre."""

    channel: int
    registers: Any

    def __init__(self) -> None: ...
    def config(self, read: Any = None, write: Any = None, count: Optional[int] = None, ctrl: Optional[int] = None, trigger: bool = False) -> None:
        """Origen, destino, número de transferencias y CTRL; con trigger=True arranca."""
    def active(self, value: Optional[bool] = None) -> bool: ...
    def close(self) -> None: ...
    def irq(self, handler: Optional[Callable[["DMA"], None]] = None, hard: bool = False) -> Any: ...
    def pack_ctrl(self, default: Optional[int] = None, **kwargs: Any) -> int:
        """El valor de CTRL a partir de sus campos (size, inc_read, inc_write, treq_sel, chain_to, bswap, irq_quiet...)."""
    @staticmethod
    def unpack_ctrl(value: int) -> dict[str, int]: ...
    read: Any
    write: Any
    count: int
    ctrl: int
