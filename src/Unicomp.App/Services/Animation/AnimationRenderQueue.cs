using System.Text.Json;
using System.Text.Json.Serialization;

namespace Unicomp.App.Services.Animation;

internal enum AnimationRenderState { Pending, Rendering, Paused, Failed, Completed }
internal sealed record AnimationRenderEntry(string Id, AnimationExportRequest Request, AnimationRenderState State, string? Error = null);

/// <summary>Cola persistente de instantáneas; un hilo de prioridad baja y un solo render a la vez.</summary>
internal sealed partial class AnimationRenderQueue : IDisposable
{
    private readonly string _folder;
    private readonly string _path;
    private readonly Lock _gate = new();
    private readonly Action<AnimationExportRequest, Action<AnimationExportProgress>?, CancellationToken> _export;
    private List<AnimationRenderEntry> _jobs;
    private CancellationTokenSource? _stop;
    private Task _cancelling = Task.CompletedTask;
    private Task _running = Task.CompletedTask;
    private bool _disposed;
    private readonly FileStream _ownership;

    public AnimationRenderQueue(string folder, Action<AnimationExportRequest, Action<AnimationExportProgress>?, CancellationToken>? export = null)
    {
        _folder = Path.GetFullPath(folder);
        Directory.CreateDirectory(_folder);
        _path = Path.Combine(_folder, "cola.json");
        _export = export ?? AnimationExporter.Export;
        _ownership = new FileStream(Path.Combine(_folder, "cola.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
        try
        {
            if (File.Exists(_path) && new FileInfo(_path).Length > 16 * 1024 * 1024) throw new InvalidDataException("La cola de render es demasiado grande.");
            _jobs = File.Exists(_path) ? JsonSerializer.Deserialize(File.ReadAllText(_path), AnimationQueueJson.Default.ListAnimationRenderEntry)
                ?? throw new InvalidDataException("La cola de render está vacía o dañada.") : [];
            if (_jobs.Count > 1000 || _jobs.Any(j => j is null || !Guid.TryParseExact(j.Id, "N", out _) || j.Request is null || !Enum.IsDefined(j.State)))
                throw new InvalidDataException("La cola de render contiene un trabajo inválido.");
            _jobs = _jobs.Select(j => j with { State = j.State == AnimationRenderState.Rendering ? AnimationRenderState.Paused : j.State,
                Request = j.Request with { Snapshot = SnapshotPath(j.Id), PublicationJournal = JournalPath(j.Id) } }).ToList();
            DeleteOrphanSnapshots();
        }
        catch { _ownership.Dispose(); throw; }
    }

    public event Action? Changed;
    public event Action<AnimationExportProgress>? Progress;
    public IReadOnlyList<AnimationRenderEntry> Jobs { get { lock (_gate) return _jobs.ToArray(); } }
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
            AnimationPngSequence.AtomicWrite(path, snapshot);
            var job = new AnimationRenderEntry(id, request with { Snapshot = path, PublicationJournal = JournalPath(id) }, AnimationRenderState.Pending);
            _jobs.Add(job);
            try { Save(); }
            catch { _jobs.Remove(job); File.Delete(path); throw; }
        }
        Changed?.Invoke();
    }

    public Task StartAsync()
    {
        lock (_gate)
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
            AnimationRenderEntry job;
            lock (_gate)
            {
                var next = _jobs.Find(j => j.State != AnimationRenderState.Completed &&
                    (j.State != AnimationRenderState.Failed || File.Exists(JournalPath(j.Id))) && !attempted.Contains(j.Id));
                if (token.IsCancellationRequested || next is null)
                {
                    // Enqueue y StartAsync ven el final bajo el mismo cerrojo que la búsqueda.
                    done.SetResult();
                    return;
                }
                job = next;
                attempted.Add(job.Id);
            }
            string id = job.Id;
            Update(id, AnimationRenderState.Rendering);
            try
            {
                if (!AnimationExporter.Recover(job.Request)) _export(job.Request, p => Progress?.Invoke(p), token);
                Update(id, AnimationRenderState.Completed);
                File.Delete(JournalPath(id));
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

    private void Update(string id, AnimationRenderState state, string? error = null)
    {
        lock (_gate)
        {
            int index = _jobs.FindIndex(j => j.Id == id);
            _jobs[index] = _jobs[index] with { State = state, Error = error };
            Save();
        }
        Changed?.Invoke();
    }

    public void Cancel()
    {
        lock (_gate)
            if (!_disposed && _stop is { IsCancellationRequested: false }) _cancelling = _stop.CancelAsync();
    }

    public void RemoveFinished()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var removed = _jobs.Where(j => j.State == AnimationRenderState.Completed ||
                (j.State == AnimationRenderState.Failed && !File.Exists(JournalPath(j.Id)))).ToArray();
            var previous = _jobs;
            _jobs = _jobs.Except(removed).ToList();
            try { Save(); }
            catch { _jobs = previous; throw; }
            foreach (var job in removed)
            {
                File.Delete(SnapshotPath(job.Id));
                File.Delete(JournalPath(job.Id));
            }
        }
        Changed?.Invoke();
    }

    private void DeleteOrphanSnapshots()
    {
        var ids = _jobs.Select(j => j.Id).ToHashSet(StringComparer.Ordinal);
        foreach (string path in Directory.EnumerateFiles(_folder, "*.unicomp"))
        {
            string id = Path.GetFileNameWithoutExtension(path);
            if (!Guid.TryParseExact(id, "N", out _) || ids.Contains(id)) continue;
            File.Delete(path);
            File.Delete(JournalPath(id));
        }
    }

    private string SnapshotPath(string id) => Path.Combine(_folder, id + ".unicomp");
    private string JournalPath(string id) => Path.Combine(_folder, id + ".publication.json");
    private void Save() => AnimationPngSequence.AtomicWrite(_path, JsonSerializer.SerializeToUtf8Bytes(_jobs, AnimationQueueJson.Default.ListAnimationRenderEntry));

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            Cancel();
            _disposed = true;
            Shutdown = FinishShutdownAsync(_running, _cancelling);
        }
    }

    private async Task FinishShutdownAsync(Task running, Task cancelling)
    {
        try { await Task.WhenAll(running, cancelling).ConfigureAwait(false); }
        finally
        {
            _stop?.Dispose();
            _ownership.Dispose();
        }
    }
}

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(List<AnimationRenderEntry>))]
internal sealed partial class AnimationQueueJson : JsonSerializerContext;
