namespace Unicomp.App.Tests;

public sealed class FinalRenderMeasurementFactAttribute : AgxFactAttribute
{
    public FinalRenderMeasurementFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("UNICOMP_MEDIR") != "1") Skip = "Medición 4K: requiere UNICOMP_MEDIR=1.";
    }
}
