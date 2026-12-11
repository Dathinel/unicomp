using Unicomp.Core.Animation;
using Xunit;

namespace Unicomp.Tests;

public class AgxFactAttribute : FactAttribute
{
    public AgxFactAttribute()
    {
        if (!Agx.IsAvailable) Skip = @"Falta la LUT de AgX: corre build\obtener-agx.ps1";
    }
}

public sealed class AgxTheoryAttribute : TheoryAttribute
{
    public AgxTheoryAttribute()
    {
        if (!Agx.IsAvailable) Skip = @"Falta la LUT de AgX: corre build\obtener-agx.ps1";
    }
}
