namespace Rodaje.App.Services.Shortcuts;

/// <summary>
/// Lo único que <c>KeyNames.cs</c> (enlazado desde externo/rodaje) necesita de <c>KeyboardLayout.cs</c>, que no se enlaza
/// porque arrastra el teclado dibujado de Rodaje. Misma firma; va en su espacio de nombres para que el archivo enlazado
/// compile sin tocarlo. Sin distribución (<c>null</c>) los signos se nombran por su posición estadounidense.
/// </summary>
public interface IKeyboardLayout
{
    /// <summary>Código virtual de la tecla física con ese código de exploración (con 0xE000 si es extendida), o 0.</summary>
    int VirtualKeyFromScanCode(int scanCode);

    /// <summary>El carácter que escribe la tecla sin modificadores, o <c>null</c> si no escribe ninguno.</summary>
    char? CharacterOf(int virtualKey);
}
