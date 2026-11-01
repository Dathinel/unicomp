using Unicomp.Core.Circuit;

namespace Unicomp.Core.Nets;

/// <summary>Red eléctrica: conjunto de pines al mismo potencial.</summary>
public sealed record Net(int Id, IReadOnlyList<PinRef> Pins);
