// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Cosim;
using Unicomp.Core.Devices;
using Unicomp.Core.Devices.Wasm;

namespace Unicomp.Core.Tests.Devices;

public class GuideExampleTests
{
    private static string ExamplePath(string name) => Path.Combine(AppContext.BaseDirectory, "Datos", "dispositivos", name);

    private static DeviceDescriptor LoadDescriptor(string name)
    {
        using var stream = File.OpenRead(ExamplePath(name));
        return DeviceDescriptors.Parse(stream);
    }

    private static I2cResponse Send(IDeviceModel model, I2cEventKind kind, double time, byte data = 0, bool read = false)
        => model.OnI2c(new I2cTransaction(kind, read, data, time));

    private static byte[] ReadRegister(IDeviceModel model, byte address, int count, double time)
    {
        Assert.True(Send(model, I2cEventKind.Start, time).Ack);
        Assert.True(Send(model, I2cEventKind.Write, time, address).Ack);
        Assert.True(Send(model, I2cEventKind.Start, time, read: true).Ack);
        var bytes = new byte[count];
        for (int i = 0; i < count; i++)
        {
            var response = Send(model, I2cEventKind.Read, time, read: true);
            Assert.True(response.Ack);
            bytes[i] = response.Data;
        }
        Assert.True(Send(model, I2cEventKind.Stop, time).Ack);
        return bytes;
    }

    private static void WriteRegister(IDeviceModel model, byte address, byte value, double time)
    {
        Assert.True(Send(model, I2cEventKind.Start, time).Ack);
        Assert.True(Send(model, I2cEventKind.Write, time, address).Ack);
        Assert.True(Send(model, I2cEventKind.Write, time, value).Ack);
        Assert.True(Send(model, I2cEventKind.Stop, time).Ack);
    }

    private static int RawTemperature(byte[] bytes) => (bytes[0] << 12) | (bytes[1] << 4) | (bytes[2] >> 4);

    private static double Compensate(int raw, byte[] calibration)
    {
        int first = calibration[0] | (calibration[1] << 8);
        int second = (short)(calibration[2] | (calibration[3] << 8));
        int third = (short)(calibration[4] | (calibration[5] << 8));
        int a = (((raw >> 3) - (first << 1)) * second) >> 11;
        int delta = (raw >> 4) - first;
        int b = (((delta * delta) >> 12) * third) >> 14;
        return (((a + b) * 5 + 128) >> 8) / 100.0;
    }

    [Fact]
    public void DescriptorExampleMatchesBmp280TemperatureProtocol()
    {
        var descriptor = LoadDescriptor("bmp280-temperature.device.json");
        var host = new TestDeviceHost();
        var device = new DescriptorDevice(descriptor, descriptor.Catalog[0]);
        device.Attach(host);
        Assert.Equal(0x77, device.Address);
        Assert.Equal(25, host.Quantities["T"]);
        Assert.Equal(new byte[] { 0x58 }, ReadRegister(device, 0xD0, 1, 0));
        var calibration = ReadRegister(device, 0x88, 6, 0);
        Assert.Equal(new byte[] { 0x70, 0x6B, 0x43, 0x67, 0x18, 0xFC }, calibration);
        Assert.Equal(524288, RawTemperature(ReadRegister(device, 0xFA, 3, 0)));

        WriteRegister(device, 0xF4, 0x21, 1);
        Assert.Equal(new byte[] { 8 }, ReadRegister(device, 0xF3, 1, 1.001));
        Assert.Equal(524288, RawTemperature(ReadRegister(device, 0xFA, 3, 1.001)));
        Assert.Equal(new byte[] { 0 }, ReadRegister(device, 0xF3, 1, 1.004));
        Assert.Equal(new byte[] { 0x20 }, ReadRegister(device, 0xF4, 1, 1.004));
        int raw = RawTemperature(ReadRegister(device, 0xFA, 3, 1.004));
        Assert.InRange(Compensate(raw, calibration), 24.99, 25.01);

        host.Quantities["T"] = 30;
        Assert.Equal(raw, RawTemperature(ReadRegister(device, 0xFA, 3, 1.1)));
        WriteRegister(device, 0xF4, 0x21, 2);
        host.Quantities["T"] = 40;
        Assert.Equal(raw, RawTemperature(ReadRegister(device, 0xFA, 3, 2.001)));
        Assert.InRange(Compensate(RawTemperature(ReadRegister(device, 0xFA, 3, 2.004)), calibration), 29.99, 30.01);
        WriteRegister(device, 0xE0, 0xB6, 3);
        Assert.Equal(524288, RawTemperature(ReadRegister(device, 0xFA, 3, 3)));
        Assert.Equal(new byte[] { 0 }, ReadRegister(device, 0xF4, 1, 3));
    }

    [WasmFact]
    public void WatExampleReadsQuantityOverI2c()
    {
        var descriptor = LoadDescriptor("thermometer.device.json");
        var host = new TestDeviceHost();
        host.Quantities["T"] = 25;
        using var device = new WasmDevice(descriptor, descriptor.Catalog[0],
            WasmDevice.FromWat(File.ReadAllText(ExamplePath("thermometer.wat"))));
        device.Attach(host);
        Assert.Equal(0x40, device.Info.I2cAddress);
        Assert.False(Send(device, I2cEventKind.Start, 0).Ack);
        Assert.True(Send(device, I2cEventKind.Start, 0, read: true).Ack);
        Assert.Equal(new I2cResponse(true, 0x09), Send(device, I2cEventKind.Read, 0, read: true));
        host.Quantities["T"] = 30;
        Assert.Equal(new I2cResponse(true, 0xC4), Send(device, I2cEventKind.Read, 0, read: true));
        Assert.False(Send(device, I2cEventKind.Read, 0, read: true).Ack);
        Assert.True(Send(device, I2cEventKind.Stop, 0).Ack);
        Assert.True(Send(device, I2cEventKind.Start, 1, read: true).Ack);
        Assert.Equal(new I2cResponse(true, 0x0B), Send(device, I2cEventKind.Read, 1, read: true));
        Assert.Equal(new I2cResponse(true, 0xB8), Send(device, I2cEventKind.Read, 1, read: true));
        Assert.True(Send(device, I2cEventKind.Stop, 1).Ack);
        Assert.Null(device.Fault);
    }
}
