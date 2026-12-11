// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Cosim;
using Unicomp.Core.Stm32;

namespace Unicomp.Core.Tests.Stm32;

/// <summary>
/// Lo eléctrico de los pines de un STM32 a partir de los registros del puente de Renode (F11), sin Renode: los modos del F1 por CRL/CRH,
/// el pull por ODR, el I²C en drenador abierto, el RX de la USART por su TX, el PWM de un temporizador y las AF del F4.
/// </summary>
public sealed class Stm32PinsTests
{
    private const uint Floating = 0x4444_4444;

    [Fact]
    public void Los_nombres_de_los_pines_van_por_puerto()
    {
        Assert.Equal(0, McuFamily.Stm32Gpio("PA0"));
        Assert.Equal(23, McuFamily.Stm32Gpio("PB7"));
        Assert.Equal(45, McuFamily.Stm32Gpio("PC13"));
        Assert.Equal(50, McuFamily.Stm32Gpio("PD2"));
        Assert.Null(McuFamily.Stm32Gpio("PH0"));
        Assert.Null(McuFamily.Stm32Gpio("PA16"));
        Assert.Null(McuFamily.Stm32Gpio("3V3"));
        Assert.Equal("PC13", McuFamily.Stm32F1.Label(45));
        Assert.Equal(3, McuFamily.Stm32F1.Uarts);
        Assert.Equal(11, McuFamily.Stm32F1.AnalogGpios.Count);
        Assert.Equal(McuFamily.Supply, McuFamily.Stm32F4.AnalogGpios[^1]);
        Assert.Equal(17, McuFamily.Stm32F4.AnalogGpios.Count);
        Assert.Equal((9, 10), (McuFamily.Stm32F1.UsbTx, McuFamily.Stm32F1.UsbRx));
        Assert.Equal((2, 3), (McuFamily.Stm32F4.UsbTx, McuFamily.Stm32F4.UsbRx));
        Assert.True(McuFamily.Stm32F1.IsStm32Family && !McuFamily.Rp2040.IsStm32Family);
    }

    [Fact]
    public void F1_salida_entrada_con_pull_up_y_analogica()
    {
        var pins = new Stm32Pins(McuFamily.Stm32F1);
        // PC13 en salida de 2 MHz (MODE 10, CNF 00) a 1.
        var changed = pins.Port(2, [Floating, 0x4424_4444, 0, 1u << 13, 0]);
        Assert.Equal([45], changed);
        var led = pins.State(45);
        Assert.Equal(PinMode.GpioOutput, led.Mode);
        Assert.True(led.Level);
        Assert.Equal(45, led.Gpio);
        // PA0 entrada con pull (CNF 10) y ODR a 1: pull-up; PA1 analógica (0000).
        pins.Port(0, [0x4444_4408, Floating, 0, 1, 0]);
        Assert.True(pins.State(0).PullUp && !pins.State(0).PullDown && pins.State(0).Mode == PinMode.Input);
        Assert.Equal(PinMode.Analog, pins.State(1).Mode);
        // Renode copia en ODR el nivel que llega a la entrada: el botón que baja PA0 no le cambia el pull-up.
        Assert.Empty(pins.Port(0, [0x4444_4408, Floating, 0, 0, 0]));
        Assert.True(pins.State(0).PullUp);
        // El programa sí puede ponerlo en pull-down (ODR a 0 con la entrada alta).
        pins.Port(0, [0x4444_4408, Floating, 1, 0, 0]);
        Assert.True(pins.State(0).PullDown);
        Assert.False(pins.State(1).InputEnabled);
        // Sin cambios no hay nada que mandar.
        Assert.Empty(pins.Port(2, [Floating, 0x4424_4444, 0, 1u << 13, 0]));
    }

    [Fact]
    public void F1_I2C1_en_drenador_abierto_y_la_USART1_con_su_RX()
    {
        var pins = new Stm32Pins(McuFamily.Stm32F1);
        // PB6 y PB7 en AF de drenador abierto (1111): SCL y SDA del I2C1, las señales del bus 0 de la frontera.
        pins.Port(1, [0xFF44_4444, Floating, 0, 0, 0]);
        Assert.Equal(I2cBus.Signals[0].Scl, pins.State(22).Signal);
        Assert.Equal(I2cBus.Signals[0].Sda, pins.State(23).Signal);
        Assert.True(pins.State(22).OpenDrain && pins.State(22).Mode == PinMode.PeripheralOutput);
        // PA9 en AF push-pull (1011): TX de la USART1 (UART 0 del monitor); PA10 flotante es su RX.
        var changed = pins.Port(0, [Floating, 0x4444_44B4, 0, 0, 0]);
        Assert.Contains(9, changed);
        Assert.Contains(10, changed);
        Assert.Equal((PinMode.PeripheralOutput, 14), (pins.State(9).Mode, pins.State(9).Signal));
        Assert.Equal((PinMode.Input, 14), (pins.State(10).Mode, pins.State(10).Signal));
        // Con el I2C1 remapeado (MAPR bit 1) son PB8 y PB9.
        pins.Port(1, [Floating, 0x4444_44FF, 0, 0, 2]);
        Assert.Equal(I2cBus.Signals[0].Scl, pins.State(24).Signal);
        Assert.Equal(I2cBus.Signals[0].Sda, pins.State(25).Signal);
    }

    [Fact]
    public void F1_PWM_del_canal_1_del_TIM1_en_PA8()
    {
        var pins = new Stm32Pins(McuFamily.Stm32F1);
        pins.Port(0, [Floating, 0x4444_444B, 0, 0, 0]);
        Assert.Equal(new Stm32Pins.PinFunction(Stm32Pins.Role.Timer, 1, 0), pins.FunctionOf(8));
        // Sin foto del temporizador: inactivo.
        Assert.False(pins.Pwm(8)!.Value.Active);
        // 72 MHz / 72 = 1 MHz; 20 000 cuentas = 20 ms; CCR1 = 1500 → 1,5 ms; PWM 1 (OC1M = 110), CC1E y MOE.
        pins.Timer(0, [1, 0x60, 0, 1, 71, 19_999, 1500, 0, 0, 0, 0x8000]);
        var pwm = pins.Pwm(8)!.Value;
        Assert.True(pwm.Active);
        Assert.Equal(20_000_000_000ul, pwm.PeriodPs);
        Assert.Equal(1_500_000_000ul, pwm.HighPs);
        Assert.Equal(0.075, pwm.Duty, 6);
        // Sin MOE el TIM1 no saca nada; con la polaridad invertida (CC1P) el ciclo se da la vuelta.
        pins.Timer(0, [1, 0x60, 0, 1, 71, 19_999, 1500, 0, 0, 0, 0]);
        Assert.False(pins.Pwm(8)!.Value.Active);
        pins.Timer(0, [1, 0x60, 0, 3, 71, 19_999, 1500, 0, 0, 0, 0x8000]);
        Assert.Equal(0.925, pins.Pwm(8)!.Value.Duty, 6);
    }

    [Fact]
    public void F1_PA9_es_TX_de_la_USART1_salvo_con_el_canal_2_del_TIM1_encendido()
    {
        var pins = new Stm32Pins(McuFamily.Stm32F1);
        pins.Port(0, [Floating, 0x4444_44B4, 0, 0, 0]);
        Assert.Equal(Stm32Pins.Role.UartTx, pins.FunctionOf(9).Role);
        // analogWrite(PA9): CC2E y PWM 1 en el canal 2 (CCMR1 bits 14:12).
        Assert.Equal([9], pins.Timer(0, [1, 0x6000, 0, 0x10, 71, 999, 0, 250, 0, 0, 0x8000]));
        Assert.Equal(new Stm32Pins.PinFunction(Stm32Pins.Role.Timer, 1, 1), pins.FunctionOf(9));
        Assert.Equal(0.25, pins.Pwm(9)!.Value.Duty, 6);
        Assert.Equal(PinState.SimpleGpio, pins.State(9).Signal);
    }

    [Fact]
    public void El_I2C3_de_la_Nucleo_no_lleva_las_senales_del_I2C2()
    {
        var pins = new Stm32Pins(McuFamily.Stm32F4);
        // PA8 en AF4 (I2C3_SCL) de drenador abierto.
        pins.Port(0, [2u << 16, 1u << 8, 0, 0, 0, 0, 4]);
        Assert.Equal(Stm32Pins.Role.I2cScl, pins.FunctionOf(8).Role);
        Assert.Equal(I2cBus.Signals[2].Scl, pins.State(8).Signal);
    }

    [Fact]
    public void F4_USART2_por_AF7_SPI1_por_AF5_y_salida_con_pull_down()
    {
        var pins = new Stm32Pins(McuFamily.Stm32F4);
        // PA2 y PA3 en AF (10) con AF7; PA5–PA7 en AF5; PA8 en salida con pull-down (PUPDR 10).
        uint moder = (2u << 4) | (2u << 6) | (2u << 10) | (2u << 12) | (2u << 14) | (1u << 16);
        uint afrl = (7u << 8) | (7u << 12) | (5u << 20) | (5u << 24) | (5u << 28);
        pins.Port(0, [moder, 0, 2u << 16, 0, 1u << 8, afrl, 0]);
        Assert.Equal((PinMode.PeripheralOutput, 14), (pins.State(2).Mode, pins.State(2).Signal));
        Assert.Equal((PinMode.Input, 14), (pins.State(3).Mode, pins.State(3).Signal));
        Assert.Equal((5, 7, 6), pins.SpiPins(0));
        Assert.True(pins.State(8).Level && pins.State(8).PullDown && pins.State(8).Mode == PinMode.GpioOutput);
        // El PWM del TIM2 en PA5 (AF1) a 84 MHz.
        pins.Port(0, [2u << 10, 0, 0, 0, 0, 1u << 20, 0]);
        pins.Timer(1, [1, 0x60, 0, 1, 83, 999, 250, 0, 0, 0, 0]);
        var pwm = pins.Pwm(5)!.Value;
        Assert.Equal(1_000_000_000ul, pwm.PeriodPs);
        Assert.Equal(0.25, pwm.Duty, 6);
        Assert.Equal(2, pins.TimerNumber(1));
        Assert.Equal(9, pins.TimerNumber(5));
    }

    [Fact]
    public void El_canal_del_ADC_da_su_pin()
    {
        Assert.Equal(0, RenodeMcu.ChannelGpio(0));
        Assert.Equal(16, RenodeMcu.ChannelGpio(8));
        Assert.Equal(17, RenodeMcu.ChannelGpio(9));
        Assert.Equal(32, RenodeMcu.ChannelGpio(10));
        Assert.Equal(37, RenodeMcu.ChannelGpio(15));
        Assert.Equal(-1, RenodeMcu.ChannelGpio(16));
        // El sensor de temperatura: canal 16 en el F103, 18 en el F401 (el 16 del F401 no va a nada).
        Assert.Equal(1.43, RenodeMcu.InternalVolts(McuFamily.Stm32F1, 16));
        Assert.Equal(0.76, RenodeMcu.InternalVolts(McuFamily.Stm32F4, 18));
        Assert.Null(RenodeMcu.InternalVolts(McuFamily.Stm32F4, 16));
        Assert.Null(RenodeMcu.InternalVolts(McuFamily.Stm32F1, 3));
    }
}
