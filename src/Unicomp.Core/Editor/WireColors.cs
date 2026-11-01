namespace Unicomp.Core.Editor;

/// <summary>Paleta de cables (nombres en español; la App los traduce a su pincel con <c>ThemeResources.WireKey</c>).</summary>
public static class WireColors
{
    public static readonly IReadOnlyList<string> Names =
        ["rojo", "negro", "amarillo", "verde", "azul", "blanco", "naranja", "morado", "gris", "marrón", "rosa", "cian"];

    public static string Default => Names[0];
}
