// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Cosim;

namespace Unicomp.Core.Devices;

/// <summary>
/// Copia de lo que la sección Comportamiento enseña de un modelo (§4.4): se toma bajo el cerrojo de la simulación y después
/// se lee sin él. Las magnitudes llevan su valor de ahora.
/// </summary>
public sealed record DeviceInspection(string Component, DeviceInfo Info, string? Fault, IReadOnlyList<RegisterView> Registers,
    IReadOnlyList<DeviceTransaction> Transactions, long TransactionCount, IReadOnlyList<(DeviceQuantity Quantity, double Value)> Quantities, DeviceVisual Visual)
{
    public static DeviceInspection Of(DeviceEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var model = entry.Model;
        IReadOnlyList<RegisterView> registers = [];
        DeviceVisual visual = DeviceVisual.None;
        string? fault = entry.Fault;
        if (fault is null)
        {
            try
            {
                registers = model.Registers;
                visual = model.Visual;
            }
            catch (Exception e) when (e is InvalidOperationException or InvalidDataException or ArgumentException or ArithmeticException)
            {
                fault = $"{model.Info.Name}: no se pudo leer su estado ({e.Message})";
            }
        }
        var q = entry.Host.Quantities;
        return new DeviceInspection(entry.Component, model.Info, fault, registers, entry.Transactions, entry.TransactionCount,
            [.. model.Info.Quantities.Select(x => (x, q.TryGetValue(x.Name, out double v) ? v : x.Default))], visual);
    }
}
