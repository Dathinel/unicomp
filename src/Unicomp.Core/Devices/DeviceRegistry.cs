using Unicomp.Core.Catalog;
using Unicomp.Core.Circuit;
using Unicomp.Core.Cosim;

namespace Unicomp.Core.Devices;

/// <summary>Lo que recibe una fábrica para crear el modelo de una pieza del montaje.</summary>
public sealed record DeviceCreate(string Component, ComponentDefinition Definition, ComponentInstance Instance);

/// <summary>
/// Cómo se crea un modelo para una pieza del catálogo (<paramref name="DefinitionId"/>). <paramref name="Origin"/> dice de dónde
/// viene: <c>unicomp</c> para los de la app y el id del paquete para los instalados.
/// </summary>
public sealed record DeviceFactory(string Id, DeviceLevel Level, string DefinitionId, Func<DeviceCreate, IDeviceModel> Create, string Origin = DeviceRegistry.BuiltInOrigin);

/// <summary>
/// Qué modelos lleva cada pieza del catálogo. Los de la app son los propios en C# (<see cref="BuiltInDevices"/>) y los
/// descriptores que trae Unicomp; los paquetes <c>component</c> añaden los suyos con <see cref="Register"/>. Un modelo nuevo
/// entra sin tocar el banco ni los buses: basta con su fábrica.
/// </summary>
public static class DeviceRegistry
{
    public const string BuiltInOrigin = "unicomp";

    private static readonly Lock s_gate = new();
    private static IReadOnlyList<DeviceFactory> s_extra = [];
    private static readonly Lazy<IReadOnlyList<DeviceFactory>> s_builtIn = new(() =>
        [.. BuiltInDevices.All, .. DeviceDescriptors.BuiltIn.SelectMany(DescriptorFactories)]);

    public static IReadOnlyList<DeviceFactory> All
    {
        get
        {
            lock (s_gate) return [.. s_builtIn.Value, .. s_extra];
        }
    }

    /// <summary>Los modelos de una pieza, en orden estable (los de la app primero, después los de paquetes por orden de carga).</summary>
    public static IReadOnlyList<DeviceFactory> For(string definitionId)
    {
        IReadOnlyList<DeviceFactory> extra;
        lock (s_gate) extra = s_extra;
        return [.. s_builtIn.Value.Where(f => f.DefinitionId == definitionId), .. extra.Where(f => f.DefinitionId == definitionId)];
    }

    /// <summary>Añade fábricas de un paquete; un id que ya existe para esa pieza se rechaza (no se pisan los oficiales).</summary>
    public static void Register(IEnumerable<DeviceFactory> factories)
    {
        ArgumentNullException.ThrowIfNull(factories);
        lock (s_gate)
        {
            var list = s_extra.ToList();
            foreach (var f in factories)
            {
                if (s_builtIn.Value.Concat(list).Any(x => x.Id == f.Id && x.DefinitionId == f.DefinitionId))
                    throw new InvalidDataException($"Ya hay un modelo «{f.Id}» para la pieza {f.DefinitionId}.");
                list.Add(f);
            }
            s_extra = list;
        }
    }

    /// <summary>Quita lo que añadió un paquete (al desinstalarlo o recargarlo).</summary>
    public static void Unregister(string origin)
    {
        lock (s_gate) s_extra = [.. s_extra.Where(f => f.Origin != origin)];
    }

    /// <summary>Una fábrica por cada pieza del catálogo donde va el descriptor.</summary>
    public static IEnumerable<DeviceFactory> DescriptorFactories(DeviceDescriptor descriptor) => DescriptorFactories(descriptor, BuiltInOrigin, null);

    internal static IEnumerable<DeviceFactory> DescriptorFactories(DeviceDescriptor descriptor, string origin, Func<DeviceCreate, DeviceCatalogBinding, IDeviceModel>? create)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        if (descriptor.Mode == "wasm" && create is null) throw new InvalidDataException($"«{descriptor.Id}» es de WebAssembly: se carga desde su paquete.");
        foreach (var binding in descriptor.Catalog)
        {
            var b = binding;
            yield return new DeviceFactory(descriptor.Id, descriptor.Mode == "wasm" ? DeviceLevel.Wasm : DeviceLevel.Descriptor, b.Id,
                create is null ? c => new DescriptorDevice(descriptor, b) : c => create(c, b), origin);
        }
    }
}

/// <summary>
/// Los modelos propios en C# (nivel 1) que trae la app. La segunda mitad de F4 añade aquí los suyos (servo, PCA9685,
/// A4988, LCD…), una línea por pieza: <c>new DeviceFactory("servo-sg90", DeviceLevel.CSharp, "Servo_SG90", c =&gt; new Servo(…))</c>.
/// </summary>
public static class BuiltInDevices
{
    public static IReadOnlyList<DeviceFactory> All { get; } = [];
}
