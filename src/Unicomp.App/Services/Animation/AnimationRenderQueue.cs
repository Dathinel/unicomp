// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Text.Json;
using System.Text.Json.Serialization;

namespace Unicomp.App.Services.Animation;

internal enum AnimationRenderState { Pending, Rendering, Paused, Failed, Completed, Discarding }
internal sealed record AnimationRenderEntry(string Id, AnimationExportRequest Request, AnimationRenderState State, string? Error = null,
    bool CleanupPending = false);

/// <summary>Cola persistente de instantáneas; un hilo de prioridad baja y un solo render a la vez.</summary>
internal sealed partial class AnimationRenderQueue : IDisposable
{
    public static Task<AnimationRenderQueue> OpenAsync(string folder,
        Action<AnimationExportRequest, Action<AnimationExportProgress>?, CancellationToken>? export = null,
        Action<string, byte[]>? write = null) => Task.Run(() => new AnimationRenderQueue(folder, export, write));

    private readonly string _folder;
    private readonly string _path;
    private readonly Lock _gate = new();
    private readonly Lock _control = new();
    private readonly Action<AnimationExportRequest, Action<AnimationExportProgress>?, CancellationToken> _export;
    private readonly Action<string, byte[]> _write;
    private List<AnimationRenderEntry> _jobs;
    private AnimationRenderEntry[] _view = [];
    private CancellationTokenSource? _stop;
    private Task _cancelling = Task.CompletedTask;
    private Task _running = Task.CompletedTask;
    private volatile bool _disposed;
    private readonly FileStream _ownership;

    private AnimationRenderQueue(string folder, Action<AnimationExportRequest, Action<AnimationExportProgress>?, CancellationToken>? export = null,
        Action<string, byte[]>? write = null)
    {
        _folder = Path.GetFullPath(folder);
        Directory.CreateDirectory(_folder);
        _path = Path.Combine(_folder, "cola.json");
        _export = export ?? AnimationExporter.Export;
        _write = write ?? AnimationPngSequence.AtomicWrite;
        _ownership = new FileStream(Path.Combine(_folder, "cola.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
        try
        {
            if (File.Exists(_path) && new FileInfo(_path).Length > 16 * 1024 * 1024) throw new InvalidDataException("La cola de render es demasiado grande.");
            _jobs = File.Exists(_path) ? JsonSerializer.Deserialize(File.ReadAllText(_path), AnimationQueueJson.Default.ListAnimationRenderEntry)
                ?? throw new InvalidDataException("La cola de render está vacía o dañada.") : [];
            if (_jobs.Count > 1000 || _jobs.Any(j => j is null || !Guid.TryParseExact(j.Id, "N", out _) || j.Request is null || !Enum.IsDefined(j.State)))
                throw new InvalidDataException("La cola de render contiene un trabajo inválido.");
            var loaded = _jobs.ToArray();
            _jobs = _jobs.Select(j => j with { State = j.State == AnimationRenderState.Rendering ? AnimationRenderState.Paused : j.State,
                Request = j.Request with { Snapshot = SnapshotPath(j.Id), PublicationJournal = JournalPath(j.Id) } }).ToList();
            foreach (var job in _jobs.ToArray())
            {
                try
                {
                    if (job.State == AnimationRenderState.Discarding) { Remove([job]); continue; }
                    if (job.State == AnimationRenderState.Completed) AnimationPublication.Discard(JournalPath(job.Id), job.Request);
                    else if (!File.Exists(JournalPath(job.Id))) AnimationPublication.CleanupStaging(JournalPath(job.Id), job.Request);
                    else if (!job.CleanupPending || !AnimationPublication.CleanupConfirmed(JournalPath(job.Id), job.Request)) continue;
                    if (job.CleanupPending)
                        _jobs[_jobs.FindIndex(j => j.Id == job.Id)] = job with { CleanupPending = false, Error = null };
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    _jobs[_jobs.FindIndex(j => j.Id == job.Id)] = PendingCleanup(job, ex);
                }
                catch (Exception ex) when (ex is InvalidDataException or JsonException or ArgumentException)
                {
                    int index = _jobs.FindIndex(j => j.Id == job.Id);
                    _jobs[index] = job with { State = job.State == AnimationRenderState.Discarding ? job.State : AnimationRenderState.Failed, Error = ex.Message };
                }
            }
            DeleteOrphanSnapshots();
            if (!loaded.SequenceEqual(_jobs)) Save();
            _view = _jobs.ToArray();
        }
        catch { _ownership.Dispose(); throw; }
    }

    public event Action? Changed;
    public event Action<AnimationExportProgress>? Progress;
    public IReadOnlyList<AnimationRenderEntry> Jobs => Volatile.Read(ref _view).ToArray();
    public Task Shutdown { get; private set; } = Task.CompletedTask;

    public Task EnqueueAsync(AnimationExportRequest request, Action<Stream> writeSnapshot)
    {
        ArgumentNullException.ThrowIfNull(writeSnapshot);
        return Task.Run(() =>
        {
            using var snapshot = new MemoryStream();
            writeSnapshot(snapshot);
            Enqueue(request, snapshot.ToArray());
        });
    }

    public void Enqueue(AnimationExportRequest request, byte[] snapshot)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(snapshot);
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_jobs.Count >= 1000) throw new InvalidOperationException("La cola ya contiene 1000 trabajos.");
            string id = Guid.NewGuid().ToString("N");
            string path = SnapshotPath(id);
            _write(path, snapshot);
            var job = new AnimationRenderEntry(id, request with { Snapshot = path, PublicationJournal = JournalPath(id) }, AnimationRenderState.Pending);
            _jobs.Add(job);
            try { Save(); }
            catch { _jobs.Remove(job); File.Delete(path); throw; }
        }
        Changed?.Invoke();
    }

    public Task StartAsync()
    {
        lock (_control)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!_running.IsCompleted) return _running;
            if (!_cancelling.IsCompleted) return ResumeAfterCancellationAsync();
            _stop?.Dispose();
            _stop = new CancellationTokenSource();
            var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _running = done.Task;
            var token = _stop.Token;
            var thread = new Thread(() =>
            {
                try { Run(done, token); }
                catch (Exception ex) { done.SetException(ex); }
            }) { Name = "Render de animación", IsBackground = true, Priority = ThreadPriority.BelowNormal };
            thread.Start();
            return _running;
        }
    }

    private async Task ResumeAfterCancellationAsync()
    {
        await _cancelling.ConfigureAwait(false);
        await StartAsync().ConfigureAwait(false);
    }

    private void Run(TaskCompletionSource done, CancellationToken token)
    {
        var attempted = new HashSet<string>(StringComparer.Ordinal);
        while (true)
        {
            AnimationRenderEntry? job = null;
            lock (_gate)
            {
                var next = _jobs.Find(j => j.State is not (AnimationRenderState.Completed or AnimationRenderState.Discarding) &&
                    (j.State != AnimationRenderState.Failed || File.Exists(JournalPath(j.Id))) && !attempted.Contains(j.Id));
                if (token.IsCancellationRequested || next is null)
                {
                    // Transferir al control permite soltar E/S antes de señalar el final, sin admitir otra pasada entre ambos.
                    _control.Enter();
                }
                else
                {
                    job = next;
                    attempted.Add(job.Id);
                    SetState(job.Id, AnimationRenderState.Rendering, job.Error, job.CleanupPending);
                }
            }
            if (job is null)
            {
                try { done.SetResult(); }
                finally { _control.Exit(); }
                return;
            }
            string id = job.Id;
            Changed?.Invoke();
            try
            {
                if (!File.Exists(JournalPath(id))) AnimationPublication.CleanupStaging(JournalPath(id), job.Request);
                if (!AnimationExporter.Recover(job.Request)) _export(job.Request, p => Progress?.Invoke(p), token);
                lock (_gate)
                {
                    SetState(id, AnimationRenderState.Completed);
                    try { File.Delete(JournalPath(id)); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    { SetState(id, AnimationRenderState.Completed, "Pendiente de limpiar: " + ex.Message, cleanupPending: true); }
                }
                Changed?.Invoke();
            }
            catch (AnimationCleanupException ex)
            {
                Update(id, AnimationRenderState.Paused, "Pendiente de limpiar: " + ex.Message, cleanupPending: true);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                Update(id, AnimationRenderState.Paused);
                continue;
            }
            catch (Exception ex) when (ex is InvalidDataException or JsonException or Unicomp.Core.Cad.Kernel.KernelException or IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or System.Runtime.InteropServices.ExternalException or Rodaje.Media.Export.ExportException or Rodaje.Media.FfmpegNotFoundException or DllNotFoundException or NotSupportedException)
            {
                Update(id, AnimationRenderState.Failed, ex.Message);
            }
        }
    }

    private void Update(string id, AnimationRenderState state, string? error = null, bool cleanupPending = false)
    {
        lock (_gate) SetState(id, state, error, cleanupPending);
        Changed?.Invoke();
    }

    private void SetState(string id, AnimationRenderState state, string? error = null, bool cleanupPending = false)
    {
        int index = _jobs.FindIndex(j => j.Id == id);
        var previous = _jobs[index];
        _jobs[index] = previous with { State = state, Error = error, CleanupPending = cleanupPending };
        try { Save(); }
        catch { _jobs[index] = previous; throw; }
    }

    public void Cancel()
    {
        lock (_control)
            if (!_disposed && _stop is { IsCancellationRequested: false }) _cancelling = _stop.CancelAsync();
    }

    public void RemoveFinished()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var removed = _jobs.Where(j => j.State == AnimationRenderState.Completed ||
                (j.State == AnimationRenderState.Failed && !File.Exists(JournalPath(j.Id)))).ToArray();
            Remove(removed);
        }
        Changed?.Invoke();
    }

    public void Discard(string id)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var job = _jobs.Find(j => j.Id == id);
            if (job is null) return;
            if (job.State == AnimationRenderState.Rendering) throw new InvalidOperationException("Pausa el trabajo antes de descartarlo.");
            Remove([job]);
        }
        Changed?.Invoke();
    }

    private void Remove(AnimationRenderEntry[] removed)
    {
        if (removed.Length == 0) return;
        var ids = removed.Select(j => j.Id).ToHashSet(StringComparer.Ordinal);
        var previous = _jobs;
        _jobs = _jobs.Select(j => ids.Contains(j.Id) ? j with { State = AnimationRenderState.Discarding } : j).ToList();
        try { Save(); }
        catch { _jobs = previous; throw; }
        foreach (var job in removed)
        {
            try
            {
                AnimationPublication.Discard(JournalPath(job.Id), job.Request);
                File.Delete(SnapshotPath(job.Id));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                int index = _jobs.FindIndex(j => j.Id == job.Id);
                _jobs[index] = PendingCleanup(_jobs[index], ex);
                ids.Remove(job.Id);
            }
        }
        previous = _jobs;
        _jobs = _jobs.Where(j => !ids.Contains(j.Id)).ToList();
        try { Save(); }
        catch { _jobs = previous; throw; }
    }

    private void DeleteOrphanSnapshots()
    {
        var ids = _jobs.Select(j => j.Id).ToHashSet(StringComparer.Ordinal);
        foreach (string path in Directory.EnumerateFiles(_folder, "*.unicomp"))
        {
            string id = Path.GetFileNameWithoutExtension(path);
            if (!Guid.TryParseExact(id, "N", out _) || ids.Contains(id)) continue;
            try
            {
                File.Delete(JournalPath(id));
                File.Delete(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { /* El archivo sigue siendo el registro pendiente para la siguiente apertura. */ }
        }
    }

    private static AnimationRenderEntry PendingCleanup(AnimationRenderEntry job, Exception ex) =>
        job with { CleanupPending = true, Error = "Pendiente de limpiar: " + ex.Message };

    private string SnapshotPath(string id) => Path.Combine(_folder, id + ".unicomp");
    private string JournalPath(string id) => Path.Combine(_folder, id + ".publication.json");
    private void Save()
    {
        _write(_path, JsonSerializer.SerializeToUtf8Bytes(_jobs, AnimationQueueJson.Default.ListAnimationRenderEntry));
        Volatile.Write(ref _view, _jobs.ToArray());
    }

    public void Dispose()
    {
        lock (_control)
        {
            if (_disposed) return;
            Cancel();
            _disposed = true;
            if (_running.IsCompleted && _cancelling.IsCompleted && _gate.TryEnter())
            {
                try { _stop?.Dispose(); _ownership.Dispose(); }
                finally { _gate.Exit(); }
            }
            else Shutdown = Task.Run(() => FinishShutdownAsync(_running, _cancelling));
        }
    }

    private async Task FinishShutdownAsync(Task running, Task cancelling)
    {
        try { await Task.WhenAll(running, cancelling).ConfigureAwait(false); }
        finally
        {
            lock (_gate)
            {
                _stop?.Dispose();
                _ownership.Dispose();
            }
        }
    }
}

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(List<AnimationRenderEntry>))]
internal sealed partial class AnimationQueueJson : JsonSerializerContext;
