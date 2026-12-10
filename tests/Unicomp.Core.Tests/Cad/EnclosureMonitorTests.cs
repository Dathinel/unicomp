using Unicomp.Core.Cad;

namespace Unicomp.Core.Tests.Cad;

public sealed class EnclosureMonitorTests
{
    [Fact]
    public void Monitor_tres_canales_cables_y_calor_desde_MNA()
    {
        var a = MonitorEnclosureFixture.Build();
        var spec = MonitorEnclosureFixture.Spec();
        var plan = EnclosurePlanner.Plan(spec, a.Circuit, a.Layout3D, MonitorEnclosureFixture.Catalog());
        Assert.False(plan.Blocks, string.Join(";", plan.Operations.Select(o => o.Error)));
        Assert.Contains(plan.Operations, o => o.Origin == "ESP/usb");
        Assert.Contains(plan.Operations, o => o.Origin == "temperatura/salida" && o.Kind == "PG7");
        Assert.Contains(plan.Operations, o => o.Origin == "ra/salida");
        Assert.Contains(plan.Operations, o => o.Origin == "gsr1/salida");
        var sim = MonitorEnclosureFixture.Loads();
        var heat = EnclosurePhysics.FromSimulation(spec, sim, 25);
        Assert.Equal(1.15233, heat.Power, 7);
        Assert.InRange(heat.Temperature, 27, 30);
        var vented = EnclosurePhysics.FromSimulation(spec, sim, 25, .002);
        Assert.True(vented.Rise < heat.Rise);
    }
}
