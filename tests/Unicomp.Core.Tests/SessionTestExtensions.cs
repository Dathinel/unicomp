using Unicomp.Core.Editor;

namespace Unicomp.Core.Tests;

internal static class SessionTestExtensions
{
    /// <summary>Espera a que lleguen los avisos y el progreso de la guía (C1). Bloquear aquí no interbloquea: el Task es cálculo puro sin contexto de sincronización.</summary>
    public static void Settle(this EditorSession session) => session.Analysis.GetAwaiter().GetResult();
}
