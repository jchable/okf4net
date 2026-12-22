// SPDX-License-Identifier: LGPL-3.0-or-later
using OKF4net.Providers;

namespace OKF4net.Internal;

/// <summary>One image's body storage. Slots own their LRU links and any current flight.</summary>
internal sealed class EvictableBodyCache(int maxConcurrentRequests)
{
    private readonly Lock _gate = new();
    private readonly SemaphoreSlim _requests = new(maxConcurrentRequests, maxConcurrentRequests);
    private Slot? _oldest;
    private Slot? _newest;
    private long _capacity;
    private long _charge;

    internal Bundle Image { private get; set; } = null!;

    internal long Charge
    {
        get
        {
            lock (_gate)
            {
                return _charge;
            }
        }
    }

    internal (byte[]? Bytes, bool Changed)[] CaptureResidency(Concept[] candidates)
    {
        var view = new (byte[]? Bytes, bool Changed)[candidates.Length];
        lock (_gate)
        {
            for (var i = 0; i < candidates.Length; i++)
            {
                var slot = candidates[i].Document.BodySlot;
                // Fills and eviction replace references and never mutate the published bytes.
                view[i] = (slot.VersionChanged ? null : slot.Bytes, slot.VersionChanged);
            }
        }

        return view;
    }

    internal sealed class Slot(EvictableBodyCache cache, BundleKey key, BundleObjectVersion version, int byteCount, bool hasInlineComputation)
    {
        internal BundleKey Key { get; } = key;
        internal BundleObjectVersion Version { get; } = version;
        internal int ByteCount { get; } = byteCount;
        internal bool HasInlineComputation { get; } = hasInlineComputation;
        internal byte[]? Bytes { get; set; }
        internal Slot? Older { get; set; }
        internal Slot? Newer { get; set; }
        internal Flight? PendingRead { get; set; }
        internal bool VersionChanged { get; set; }

        internal ValueTask<string> GetBodyAsync(CancellationToken ct) => cache.GetBodyAsync(this, ct);
    }

    internal sealed class Flight
    {
        internal TaskCompletionSource<string> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal CancellationTokenSource QueueCancellation { get; } = new();
        internal int Waiters { get; set; }
        internal bool Started { get; set; }
    }

    // Capacity changes only during construction, before the image can be accessed.
    internal void SetCapacity(long capacity)
    {
        _capacity = capacity;
        Trim(capacity);
    }

    internal void Initialize(Slot slot, string body)
    {
        if (slot.Version.Token is null)
        {
            slot.Bytes = OkfEncodings.Strict.GetBytes(body);
        }
        else if (SnapshotMemory.OfBodyArray(slot.ByteCount) <= _capacity)
        {
            Admit(slot, OkfEncodings.Strict.GetBytes(body));
        }
    }

    private ValueTask<string> GetBodyAsync(Slot slot, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        Flight? start = null;
        byte[]? bytes;
        Flight? pending = null;
        lock (_gate)
        {
            bytes = slot.Bytes;
            if (slot.VersionChanged)
            {
                return ValueTask.FromException<string>(BundleVersionMismatchException.ForLoadedVersion(slot.Key));
            }

            if (bytes is null)
            {
                if (slot.PendingRead is null)
                {
                    start = slot.PendingRead = new Flight();
                }

                pending = slot.PendingRead;
                pending.Waiters++;
            }
            else if (slot.Version.Token is not null && slot != _newest)
            {
                Unlink(slot);
                Append(slot);
            }
        }

        if (bytes is not null)
        {
            using var body = new OkfDocument.BodyBuffer(bytes);
            return ValueTask.FromResult(new string(body.Text));
        }

        if (start is not null)
        {
            _ = FillAsync(slot, start);
        }

        return ct.CanBeCanceled ? WaitForFlightAsync(slot, pending!, ct) : new ValueTask<string>(pending!.Completion.Task);
    }

    private async ValueTask<string> WaitForFlightAsync(Slot slot, Flight flight, CancellationToken ct)
    {
        try
        {
            return await flight.Completion.Task.WaitAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            var abandon = false;
            lock (_gate)
            {
                if (--flight.Waiters == 0 && !flight.Started && slot.PendingRead == flight)
                {
                    slot.PendingRead = null;
                    abandon = true;
                }
            }

            if (abandon)
            {
                // This token governs admission only. A provider read already started runs
                // under the provider's timeout independently of the callers.
                flight.QueueCancellation.Cancel();
            }
        }
    }

    private async Task FillAsync(Slot slot, Flight flight)
    {
        try
        {
            await _requests.WaitAsync(flight.QueueCancellation.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (flight.QueueCancellation.IsCancellationRequested)
        {
            return;
        }

        try
        {
            lock (_gate)
            {
                if (slot.PendingRead != flight)
                {
                    return;
                }

                flight.Started = true;
            }

            var text = await Image.ReadAtLoadedVersionAsync(slot.Key, slot.Version, CancellationToken.None).ConfigureAwait(false);
            var body = OkfDocument.ExtractParsedBody(text);
            var bytes = SnapshotMemory.OfBodyArray(slot.ByteCount) <= _capacity ? OkfEncodings.Strict.GetBytes(body) : null;
            lock (_gate)
            {
                if (bytes is not null)
                {
                    Admit(slot, bytes);
                }

                slot.PendingRead = null;
                flight.Completion.SetResult(body);
            }
        }
        catch (Exception error)
        {
            lock (_gate)
            {
                slot.VersionChanged = error is BundleVersionMismatchException;
                slot.PendingRead = null;
                flight.Completion.SetException(error);
                // Every waiter may have cancelled while the provider was reading.
                _ = flight.Completion.Task.Exception;
            }
        }
        finally
        {
            _requests.Release();
        }
    }

    private void Admit(Slot slot, byte[] bytes)
    {
        var charge = SnapshotMemory.OfBodyArray(bytes.Length);
        if (charge > _capacity)
        {
            return;
        }

        Trim(_capacity - charge);
        slot.Bytes = bytes;
        Append(slot);
        _charge += charge;
    }

    private void Trim(long budget)
    {
        while (_charge > budget && _oldest is { } slot)
        {
            _charge -= SnapshotMemory.OfBodyArray(slot.Bytes!.Length);
            slot.Bytes = null;
            Unlink(slot);
        }
    }

    private void Append(Slot slot)
    {
        slot.Older = _newest;
        if (_newest is { } previous)
        {
            previous.Newer = slot;
        }
        else
        {
            _oldest = slot;
        }

        _newest = slot;
    }

    private void Unlink(Slot slot)
    {
        if (slot.Older is { } older)
        {
            older.Newer = slot.Newer;
        }
        else
        {
            _oldest = slot.Newer;
        }

        if (slot.Newer is { } newer)
        {
            newer.Older = slot.Older;
        }
        else
        {
            _newest = slot.Older;
        }

        slot.Older = null;
        slot.Newer = null;
    }
}
