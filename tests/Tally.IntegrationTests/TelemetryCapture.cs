using System.Collections;
using System.Diagnostics;
using OpenTelemetry.Metrics;

namespace Tally.IntegrationTests;

/// <summary>
/// Spans and metric snapshots exported by one app instance. Trace and meter listeners are
/// process-wide, so the capture also sees telemetry from tests running in parallel; tests
/// pick out their own spans by trace id and treat metric values as lower bounds.
/// </summary>
public sealed class TelemetryCapture
{
    public LockedCollection<Activity> Spans { get; } = new();

    public LockedCollection<MetricSnapshot> Metrics { get; } = new();

    /// <summary>Waits until the server span for the given trace has ended, then returns every span in that trace.</summary>
    public async Task<IReadOnlyList<Activity>> TraceAsync(ActivityTraceId traceId, CancellationToken ct)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (true)
        {
            var spans = Spans.Snapshot().Where(a => a.TraceId == traceId).ToList();

            // The server span ends last, after the response is written, so it is the signal that the trace is complete.
            if (spans.Any(a => a.Kind == ActivityKind.Server))
            {
                return spans;
            }

            if (DateTime.UtcNow > deadline)
            {
                Assert.Fail($"No server span for trace {traceId} within 10 seconds; {spans.Count} other spans arrived.");
            }

            await Task.Delay(25, ct);
        }
    }
}

/// <summary>A collection the exporters can add to from many threads at once.</summary>
public sealed class LockedCollection<T> : ICollection<T>
{
    private readonly List<T> _items = [];

    public int Count
    {
        get
        {
            lock (_items)
            {
                return _items.Count;
            }
        }
    }

    public bool IsReadOnly => false;

    public List<T> Snapshot()
    {
        lock (_items)
        {
            return [.. _items];
        }
    }

    public void Add(T item)
    {
        lock (_items)
        {
            _items.Add(item);
        }
    }

    public void Clear()
    {
        lock (_items)
        {
            _items.Clear();
        }
    }

    public bool Contains(T item)
    {
        lock (_items)
        {
            return _items.Contains(item);
        }
    }

    public void CopyTo(T[] array, int arrayIndex)
    {
        lock (_items)
        {
            _items.CopyTo(array, arrayIndex);
        }
    }

    public bool Remove(T item)
    {
        lock (_items)
        {
            return _items.Remove(item);
        }
    }

    public IEnumerator<T> GetEnumerator() => Snapshot().GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
