using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KhaozEngine.Terrain;

namespace KhaozEngine.TileWorld;

internal enum TileWorldBuildKind
{
    FullGround,
    CoarseGround,
    Hlod,
    Cover,
    InteriorCut,
    WaterCertification,
}

internal readonly record struct TileWorldBuildKey(
    RegionCoord Region, int Plane, TileWorldBuildKind Kind, string LayerId = "");

internal sealed record TileWorldBuildRequest<TInput>(TileWorldBuildKey Key, long Generation, TInput Input);

internal sealed record TileWorldBuildResult<TOutput>(TileWorldBuildKey Key, long Generation, TOutput Payload);

internal sealed record TileWorldBuildQueueOptions
{
    public int MaxConcurrentBuilds { get; init; } = 2;
    public int MaxFullGroundAppliesPerPump { get; init; } = 2;
    public int MaxCoverAppliesPerPump { get; init; } = 2;
    public int MaxCoarseGroundAppliesPerPump { get; init; } = 2;
    public int MaxHlodAppliesPerPump { get; init; } = 2;
    public int MaxInteriorCutAppliesPerPump { get; init; } = 1;

    public void Validate()
    {
        if (MaxInteriorCutAppliesPerPump < 0)
            throw new ArgumentOutOfRangeException(nameof(MaxInteriorCutAppliesPerPump));
        if (MaxConcurrentBuilds < 1) throw new ArgumentOutOfRangeException(nameof(MaxConcurrentBuilds));
        if (MaxFullGroundAppliesPerPump < 0)
            throw new ArgumentOutOfRangeException(nameof(MaxFullGroundAppliesPerPump));
        if (MaxCoverAppliesPerPump < 0)
            throw new ArgumentOutOfRangeException(nameof(MaxCoverAppliesPerPump));
        if (MaxCoarseGroundAppliesPerPump < 0)
            throw new ArgumentOutOfRangeException(nameof(MaxCoarseGroundAppliesPerPump));
        if (MaxHlodAppliesPerPump < 0) throw new ArgumentOutOfRangeException(nameof(MaxHlodAppliesPerPump));
    }
}

/// <summary>Bounded worker dispatch and frame-thread apply bookkeeping for detached TileWorld CPU inputs.</summary>
internal sealed class TileWorldBuildQueue<TInput, TOutput> : IDisposable
{
    readonly Func<TileWorldBuildRequest<TInput>, TOutput> _build;
    readonly Action<TileWorldBuildResult<TOutput>> _apply;
    readonly TileWorldBuildQueueOptions _options;
    readonly IChunkBuildDispatcher _dispatcher;
    // Ends what a request's input holds. It has to accept a second call for one input.
    readonly Action<TInput>? _release;
    readonly Queue<TileWorldBuildRequest<TInput>> _pending = new();
    readonly Dictionary<TileWorldBuildKey, Slot> _tracked = new();
    readonly Dictionary<TileWorldBuildKey, TileWorldBuildResult<TOutput>> _ready = new();
    readonly ConcurrentQueue<Completion> _completed = new();
    readonly Dictionary<(TileWorldBuildKey Key, long Generation), ScheduledWork> _scheduled = new();
    int _running;
    bool _disposed;

    enum WorkState { Pending, Running, Ready }

    readonly record struct Slot(long Generation, WorkState State);

    readonly record struct Completion(
        TileWorldBuildKey Key, long Generation, TOutput Payload, Exception? Error, bool CountsWorker);

    sealed class ScheduledWork
    {
        readonly Action _body;
        readonly TaskCompletionSource _finished = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int _claimed;

        public ScheduledWork(TInput input, Action body) => (Input, _body) = (input, body);

        public TInput Input { get; }

        // True when the body never ran and now never will.
        public bool TryAbandon() => Interlocked.CompareExchange(ref _claimed, 1, 0) == 0;

        public void Run()
        {
            if (Interlocked.CompareExchange(ref _claimed, 1, 0) != 0) return;
            try { _body(); }
            finally { _finished.TrySetResult(); }
        }

        public void RunOrWait()
        {
            Run();
            _finished.Task.GetAwaiter().GetResult();
        }
    }

    public TileWorldBuildQueue(Func<TileWorldBuildRequest<TInput>, TOutput> build,
                               Action<TileWorldBuildResult<TOutput>> apply,
                               TileWorldBuildQueueOptions? options = null,
                               IChunkBuildDispatcher? dispatcher = null,
                               Action<TInput>? release = null)
    {
        _release = release;
        _build = build ?? throw new ArgumentNullException(nameof(build));
        _apply = apply ?? throw new ArgumentNullException(nameof(apply));
        _options = options ?? new TileWorldBuildQueueOptions();
        _options.Validate();
        _dispatcher = dispatcher ?? new TaskChunkBuildDispatcher();
    }

    public int TrackedCount => _tracked.Count;
    public int InFlightCount => _running + PendingCurrentCount();
    public int ReadyCount => _ready.Count;

    /// <summary>Whether this exact generation is still queued, running or awaiting its apply.</summary>
    public bool IsTracked(TileWorldBuildKey key, long generation) =>
        _tracked.TryGetValue(key, out Slot slot) && slot.Generation == generation;

    /// <summary>Sums a measure over collected results still awaiting their apply.</summary>
    public long ReadyBytes(Func<TOutput, long> measure)
    {
        long total = 0;
        foreach (TileWorldBuildResult<TOutput> result in _ready.Values) total = checked(total + measure(result.Payload));
        return total;
    }

    public void Request(TileWorldBuildRequest<TInput> request)
    {
        if (request is null) throw new ArgumentNullException(nameof(request));
        if (_disposed) _release?.Invoke(request.Input);
        ObjectDisposedException.ThrowIf(_disposed, this);
        _tracked[request.Key] = new Slot(request.Generation, WorkState.Pending);
        _ready.Remove(request.Key);
        RemovePending(request.Key);
        _pending.Enqueue(request);
        DispatchAvailable();
    }

    public void Cancel(TileWorldBuildKey key)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _tracked.Remove(key);
        _ready.Remove(key);
        RemovePending(key);
    }

    internal void Ready(TileWorldBuildResult<TOutput> result)
    {
        _tracked[result.Key] = new Slot(result.Generation, WorkState.Ready);
        _ready[result.Key] = result;
    }

    public void CollectCompleted()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        CollectCompletedCore(reportFailures: true);
        DispatchAvailable();
    }

    /// <summary>What one result uploads when it applies. Null charges nothing.</summary>
    internal Func<TOutput, long>? UploadBytes { get; set; }

    /// <summary>The most one pump uploads, except that its first piece applies whatever its size.</summary>
    internal long UploadByteLimit { get; set; } = long.MaxValue;

    public void Pump(RegionCoord focus, Func<TileWorldBuildKey, bool>? eligible = null)
    {
        CollectCompleted();
        ApplyReady(focus,
            _options.MaxFullGroundAppliesPerPump,
            _options.MaxCoarseGroundAppliesPerPump,
            _options.MaxHlodAppliesPerPump,
            _options.MaxCoverAppliesPerPump,
            _options.MaxInteriorCutAppliesPerPump, UploadByteLimit, eligible);
    }

    public void PrimeGameplay(RegionCoord focus, IReadOnlySet<RegionCoord> regions)
    {
        ArgumentNullException.ThrowIfNull(regions);
        Prime(focus, key => key.Kind == TileWorldBuildKind.FullGround && regions.Contains(key.Region));
    }

    public void PrimeForCapture(RegionCoord focus) =>
        Prime(focus, key => key.Kind is TileWorldBuildKind.FullGround or TileWorldBuildKind.CoarseGround or TileWorldBuildKind.Cover or TileWorldBuildKind.InteriorCut);

    internal void PrimeHlod(RegionCoord focus) =>
        Prime(focus, key => key.Kind == TileWorldBuildKind.Hlod);

    void Prime(RegionCoord focus, Func<TileWorldBuildKey, bool> selected)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        FinishScheduled(selected);
        RunPendingInline(selected);
        CollectCompletedCore(reportFailures: true);
        ApplyReady(focus, int.MaxValue, int.MaxValue, int.MaxValue, int.MaxValue, int.MaxValue, long.MaxValue,
            selected);
    }

    void RunPendingInline(Func<TileWorldBuildKey, bool> selected)
    {
        foreach (TileWorldBuildRequest<TInput> request in _pending)
        {
            if (!selected(request.Key) ||
                !_tracked.TryGetValue(request.Key, out Slot slot) ||
                slot.Generation != request.Generation || slot.State != WorkState.Pending)
                continue;
            _tracked[request.Key] = slot with { State = WorkState.Running };
            Build(request, countsWorker: false);
        }
    }

    void FinishScheduled(Func<TileWorldBuildKey, bool> selected)
    {
        var running = new List<ScheduledWork>();
        // Superseded work still owns its input reader until it finishes. Complete it before an inline
        // replacement can use that same reader, even though its generation will never publish.
        foreach (var item in _scheduled)
            if (selected(item.Key.Key)) running.Add(item.Value);
        for (int i = 0; i < running.Count; i++) running[i].RunOrWait();
    }

    void ApplyReady(RegionCoord focus, int fullBudget, int coarseBudget, int hlodBudget, int coverBudget, int interiorBudget,
                    long byteLimit, Func<TileWorldBuildKey, bool>? selected = null)
    {
        if (_ready.Count == 0) return;
        var ordered = TileWorldBuildOrder<TOutput>.Sort(_ready.Values, focus);
        long uploaded = 0;
        bool full = false;
        (RegionCoord, TileWorldBuildKind)? piece = null;
        for (int i = 0; i < ordered.Count; i++)
        {
            TileWorldBuildResult<TOutput> result = ordered[i];
            if (selected is not null && !selected(result.Key)) continue;
            ref int budget = ref Budget(result.Key.Kind, ref fullBudget, ref coarseBudget, ref hlodBudget, ref coverBudget, ref interiorBudget);
            if (budget <= 0) continue;
            if (!_tracked.TryGetValue(result.Key, out Slot slot) ||
                slot.Generation != result.Generation || slot.State != WorkState.Ready)
            {
                _ready.Remove(result.Key);
                continue;
            }
            // The planes of a region are one piece. Once a piece does not fit, none behind it goes, so that cover never
            // passes the ground ahead of it.
            long bytes = UploadBytes?.Invoke(result.Payload) ?? 0;
            if (bytes > 0)
            {
                if (piece != (result.Key.Region, result.Key.Kind))
                {
                    full |= uploaded > 0 && bytes > byteLimit - uploaded;
                    if (full) continue;
                    piece = (result.Key.Region, result.Key.Kind);
                }
                uploaded += bytes;
            }
            _ready.Remove(result.Key);
            _tracked.Remove(result.Key);
            budget--;
            _apply(result);
        }
    }

    static ref int Budget(TileWorldBuildKind kind, ref int full, ref int coarse, ref int hlod, ref int cover, ref int interior)
    {
        if (kind is TileWorldBuildKind.FullGround or TileWorldBuildKind.WaterCertification) return ref full;
        if (kind == TileWorldBuildKind.CoarseGround) return ref coarse;
        if (kind == TileWorldBuildKind.Cover) return ref cover;
        if (kind == TileWorldBuildKind.Hlod) return ref hlod;
        if (kind == TileWorldBuildKind.InteriorCut) return ref interior;
        throw new ArgumentOutOfRangeException(nameof(kind));
    }

    void RemovePending(TileWorldBuildKey key)
    {
        int count = _pending.Count;
        while (count-- > 0)
        {
            TileWorldBuildRequest<TInput> pending = _pending.Dequeue();
            if (pending.Key != key) _pending.Enqueue(pending);
            else _release?.Invoke(pending.Input);
        }
    }

    void DispatchAvailable()
    {
        while (_running < _options.MaxConcurrentBuilds && _pending.Count > 0)
        {
            TileWorldBuildRequest<TInput> request = _pending.Dequeue();
            if (!_tracked.TryGetValue(request.Key, out Slot slot) || slot.Generation != request.Generation ||
                slot.State != WorkState.Pending)
            {
                _release?.Invoke(request.Input);
                continue;
            }

            var work = new ScheduledWork(request.Input, () => Build(request, countsWorker: true));
            _tracked[request.Key] = slot with { State = WorkState.Running };
            _scheduled.Add((request.Key, request.Generation), work);
            _running++;
            try
            {
                _dispatcher.Schedule(work.Run);
            }
            catch
            {
                if (work.TryAbandon()) _release?.Invoke(request.Input);
                _running--;
                _scheduled.Remove((request.Key, request.Generation));
                if (_tracked.TryGetValue(request.Key, out Slot current) && current.Generation == request.Generation)
                    _tracked.Remove(request.Key);
                throw;
            }
        }
    }

    void Build(TileWorldBuildRequest<TInput> request, bool countsWorker)
    {
        TOutput payload = default!;
        Exception? error = null;
        try { payload = _build(request); }
        catch (Exception ex) { error = ex; }
        finally { _release?.Invoke(request.Input); }
        _completed.Enqueue(new Completion(request.Key, request.Generation, payload, error, countsWorker));
    }

    void CollectCompletedCore(bool reportFailures)
    {
        while (_completed.TryDequeue(out Completion completion))
        {
            if (completion.CountsWorker)
            {
                _running--;
                _scheduled.Remove((completion.Key, completion.Generation));
            }
            if (!_tracked.TryGetValue(completion.Key, out Slot slot) ||
                slot.Generation != completion.Generation || slot.State != WorkState.Running)
                continue;
            if (completion.Error is not null)
            {
                _tracked.Remove(completion.Key);
                if (reportFailures)
                    throw new InvalidOperationException(
                        $"TileWorld {completion.Key.Kind} build failed for {completion.Key.Region} plane {completion.Key.Plane}.",
                        completion.Error);
                continue;
            }
            _tracked[completion.Key] = slot with { State = WorkState.Ready };
            _ready[completion.Key] = new TileWorldBuildResult<TOutput>(
                completion.Key, completion.Generation, completion.Payload);
        }
    }

    int PendingCurrentCount()
    {
        int count = 0;
        foreach (Slot slot in _tracked.Values)
            if (slot.State == WorkState.Pending) count++;
        return count;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        foreach (TileWorldBuildRequest<TInput> pending in _pending) _release?.Invoke(pending.Input);
        _pending.Clear();
        _tracked.Clear();
        _ready.Clear();
        try { _dispatcher.Drain(); }
        finally
        {
            foreach (ScheduledWork work in _scheduled.Values)
                if (work.TryAbandon()) _release?.Invoke(work.Input);
            _scheduled.Clear();
        }
        while (_completed.TryDequeue(out Completion completion))
            if (completion.CountsWorker) _running--;
        while (_completed.TryDequeue(out _)) { }
    }
}
