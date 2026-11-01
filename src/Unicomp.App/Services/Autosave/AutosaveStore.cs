using System.Security.Cryptography;
using System.Text;
using Unicomp.Core.Serialization;

namespace Unicomp.App.Services.Autosave;

/// <summary>
/// Copias de seguridad del montaje abierto en <c>autoguardado\</c> bajo <see cref="AppDataPaths.Root"/> (diseno.md §3.8):
/// una por documento, con escritura atómica. La ventana la escribe con su temporizador si hubo cambios, la borra al
/// guardar o al descartar y, al abrir un archivo, ofrece la copia más nueva. Sin WinUI: las pruebas la compilan.
/// </summary>
public sealed class AutosaveStore(string folder)
{
    public const string FolderName = "autoguardado";
    private const string UnsavedName = "montaje-sin-guardar";

    public static string DefaultFolder => Path.Combine(AppDataPaths.Root, FolderName);

    public string Folder { get; } = Path.GetFullPath(folder);

    /// <summary>
    /// La copia del documento: su nombre más un hash corto de la ruta completa, para que dos <c>montaje.unicomp</c> de
    /// carpetas distintas no se pisen; sin ruta, la del montaje que nunca se guardó.
    /// </summary>
    public string PathFor(string? documentPath)
    {
        if (string.IsNullOrWhiteSpace(documentPath))
        {
            return Path.Combine(Folder, UnsavedName + UnicompFile.Extension);
        }

        string full = Path.GetFullPath(documentPath);
        string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(full.ToUpperInvariant())))[..8];
        return Path.Combine(Folder, $"{Path.GetFileNameWithoutExtension(full)}-{hash}{UnicompFile.Extension}");
    }

    /// <summary>Escribe la copia sin dejarla a medias (temporal y reemplazo).</summary>
    public void Write(string? documentPath, Action<Stream> save) => AppDataPaths.WriteAtomic(PathFor(documentPath), save);

    /// <summary>
    /// Cuándo se escribió la copia si hay algo que recuperar: existe y es más nueva que el documento (o el documento
    /// nunca se guardó); <c>null</c> si no.
    /// </summary>
    public DateTime? NewerCopy(string? documentPath)
    {
        string copy = PathFor(documentPath);
        if (!File.Exists(copy))
        {
            return null;
        }

        DateTime written = File.GetLastWriteTime(copy);
        return documentPath is null || !File.Exists(documentPath) || written > File.GetLastWriteTime(documentPath) ? written : null;
    }

    public void Discard(string? documentPath)
    {
        try
        {
            File.Delete(PathFor(documentPath));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Una copia que no se deja borrar se volverá a ofrecer; no hay que parar lo que la persona hacía.
        }
    }
}
