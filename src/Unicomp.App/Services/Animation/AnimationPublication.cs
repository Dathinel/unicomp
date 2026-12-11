// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Unicomp.App.Services.Animation;

internal sealed class AnimationCleanupException(string message, Exception inner) : IOException(message, inner);

internal sealed record AnimationPublicationMove(string Source, string Target, string Hash, bool Directory);
internal sealed class AnimationPublicationJournal
{
    [JsonRequired]
    public List<AnimationPublicationMove> Moves { get; set; } = [];
    public string? Staging { get; set; }
    public bool Confirmed { get; set; }
}

/// <summary>Intención durable antes de publicar; repetir los movimientos tras un cierre es idempotente.</summary>
internal static class AnimationPublication
{
    public static void Prepare(string journal, string? staging, params AnimationPublicationMove[] moves) =>
        Save(journal, new() { Staging = staging, Moves = [.. moves] });

    public static AnimationPublicationMove Move(string source, string target, bool directory = false) =>
        new(source, target, Hash(source, directory), directory);

    public static bool Recover(string journal, AnimationExportRequest? request = null)
    {
        if (!File.Exists(journal)) return false;
        var state = Read(journal);
        Validate(state, request);
        // Un diario sin movimientos no acredita los cuadros: ExportCore valida identidad y hashes y repara los que faltan.
        if (state.Moves.Count == 0) return false;
        foreach (var move in state.Moves)
        {
            bool exists = move.Directory ? Directory.Exists(move.Source) : File.Exists(move.Source);
            if (exists)
            {
                if (Hash(move.Source, move.Directory) != move.Hash) throw new InvalidDataException("La salida preparada está dañada.");
                if (move.Directory) Directory.Move(move.Source, move.Target);
                else File.Move(move.Source, move.Target, overwrite: true);
            }
            else if (Hash(move.Target, move.Directory) != move.Hash)
                throw new InvalidDataException("La salida publicada no corresponde a este trabajo.");
        }
        state.Confirmed = true;
        Save(journal, state);
        if (state.Staging is { } staging) DeleteStaging(staging);
        if (request is not null) CleanupStaging(journal, request);
        return true;
    }

    public static string CreateStaging(string journal, AnimationExportRequest request)
    {
        string staging = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(request.Output))!, ".unicomp-render-" + Guid.NewGuid().ToString("N"));
        using var reservation = new FileStream(staging + ".lock", FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);
        if (Directory.Exists(staging) || File.Exists(staging)) throw new IOException("La carpeta temporal ya existe.");
        // Este recibo sobrevive incluso a un diario de publicación ilegible.
        AnimationPngSequence.AtomicWrite(journal + ".staging", Encoding.UTF8.GetBytes(staging));
        Directory.CreateDirectory(staging);
        return staging;
    }

    public static bool CleanupConfirmed(string journal, AnimationExportRequest request)
    {
        var state = Read(journal);
        Validate(state, request);
        if (!state.Confirmed) return false;
        if (state.Staging is { } staging) DeleteStaging(staging);
        CleanupStaging(journal, request);
        return true;
    }

    public static void CleanupStaging(string journal, AnimationExportRequest request) => Cleanup(() =>
    {
        string receipt = journal + ".staging";
        if (!File.Exists(receipt)) return;
        if (new FileInfo(receipt).Length > 32768) throw new InvalidDataException("El recibo temporal es demasiado grande.");
        string staging = File.ReadAllText(receipt);
        if (!IsStagingPath(staging) || !SamePath(Path.GetDirectoryName(staging), Path.GetDirectoryName(Path.GetFullPath(request.Output))))
            throw new InvalidDataException("El recibo no es dueño de esta carpeta temporal.");
        DeleteStaging(staging);
        File.Delete(receipt);
    });

    public static void Discard(string journal, AnimationExportRequest request)
    {
        try { CleanupStaging(journal, request); }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException)
        {
            // Descartar metadatos inválidos no autoriza borrar la carpeta que señalan.
            File.Delete(journal + ".staging");
        }
        // Compatibilidad con trabajos anteriores al recibo: solo se usa un diario válido, nunca sus rutas sin validar.
        AnimationPublicationJournal? state = null;
        if (File.Exists(journal))
        {
            try { state = Read(journal); Validate(state, request); }
            catch (Exception ex) when (ex is JsonException or InvalidDataException or ArgumentException) { state = null; }
        }
        if (state?.Staging is { } staging)
        {
            try { DeleteStaging(staging); }
            catch (InvalidDataException) { /* Un enlace ya no acredita la carpeta temporal original. */ }
        }
        File.Delete(journal);
    }

    private static AnimationPublicationJournal Read(string journal)
    {
        if (new FileInfo(journal).Length > 1024 * 1024) throw new InvalidDataException("El diario de publicación es demasiado grande.");
        return JsonSerializer.Deserialize(File.ReadAllText(journal), AnimationPublicationJson.Default.AnimationPublicationJournal)
            ?? throw new InvalidDataException("El diario de publicación está dañado.");
    }

    private static bool IsStagingPath(string staging)
    {
        string name = Path.GetFileName(staging);
        return Path.IsPathFullyQualified(staging) && name.StartsWith(".unicomp-render-", StringComparison.Ordinal) &&
            Guid.TryParseExact(name[16..], "N", out _);
    }

    private static void DeleteStaging(string staging) => Cleanup(() =>
    {
        FileAttributes attributes;
        try { attributes = File.GetAttributes(staging); }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            // La ausencia solo es concluyente si se puede consultar el directorio de destino.
            if (Directory.EnumerateFileSystemEntries(Path.GetDirectoryName(staging)!, Path.GetFileName(staging)).Any())
                throw new IOException("No se pudo comprobar la ausencia de la carpeta temporal.", ex);
            return;
        }
        if ((attributes & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("La carpeta temporal ha sido sustituida por un enlace.");
        Directory.Delete(staging, recursive: true);
    });

    private static void Cleanup(Action action)
    {
        try { action(); }
        catch (Exception ex) when ((ex is IOException or UnauthorizedAccessException) && ex is not AnimationCleanupException)
        { throw new AnimationCleanupException(ex.Message, ex); }
    }

    private static void Validate(AnimationPublicationJournal state, AnimationExportRequest? request)
    {
        if (state.Moves is null || state.Moves.Count > 2 || state.Moves.Any(m => m is null ||
            string.IsNullOrEmpty(m.Source) || string.IsNullOrEmpty(m.Target) || !Path.IsPathFullyQualified(m.Source) ||
            !Path.IsPathFullyQualified(m.Target) || m.Hash is not { Length: 64 } || !m.Hash.All(char.IsAsciiHexDigit)))
            throw new InvalidDataException("El diario contiene movimientos inválidos.");
        if (state.Staging is { } staging)
        {
            if (!IsStagingPath(staging) || state.Moves.Count == 0 ||
                state.Moves.Any(m => !SamePath(Path.GetDirectoryName(m.Source), staging) ||
                    !SamePath(Path.GetDirectoryName(m.Target), Path.GetDirectoryName(staging)) ||
                    !string.Equals(Path.GetFileName(m.Source), Path.GetFileName(m.Target), StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException("El diario no es dueño de esta carpeta temporal.");
        }
        if (request is null) return;
        int count = request.Format == AnimationExportFormat.Png ? 0 : request.Format == AnimationExportFormat.Rodaje ? 2 : 1;
        string output = Path.GetFullPath(request.Output);
        if (state.Moves.Count != count || (count > 0 && (state.Moves[^1].Directory || !SamePath(state.Moves[^1].Target, output))) ||
            (count == 2 && (!state.Moves[0].Directory || !SamePath(state.Moves[0].Target, Path.Combine(Path.GetDirectoryName(output)!, "video")))))
            throw new InvalidDataException("El diario pertenece a otra salida.");
    }

    private static bool SamePath(string? left, string? right) => left is not null && right is not null &&
        string.Equals(Path.GetFullPath(left), Path.GetFullPath(right), StringComparison.OrdinalIgnoreCase);

    private static void Save(string path, AnimationPublicationJournal state) =>
        AnimationPngSequence.AtomicWrite(path, JsonSerializer.SerializeToUtf8Bytes(state, AnimationPublicationJson.Default.AnimationPublicationJournal));

    private static string Hash(string path, bool directory)
    {
        if (!directory)
        {
            using var input = File.OpenRead(path);
            return Convert.ToHexString(SHA256.HashData(input));
        }
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (string file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
        {
            byte[] name = Encoding.UTF8.GetBytes(Path.GetRelativePath(path, file));
            hash.AppendData(BitConverter.GetBytes(name.Length));
            hash.AppendData(name);
            using var input = File.OpenRead(file);
            hash.AppendData(SHA256.HashData(input));
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }
}

[JsonSerializable(typeof(AnimationPublicationJournal))]
internal sealed partial class AnimationPublicationJson : JsonSerializerContext;
