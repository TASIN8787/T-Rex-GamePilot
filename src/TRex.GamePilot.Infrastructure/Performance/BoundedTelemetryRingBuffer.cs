using TRex.GamePilot.Core.Performance;

namespace TRex.GamePilot.Infrastructure.Performance;

/// <summary>
/// Thread-safe fixed-capacity circular buffer for provider-neutral live telemetry samples.
/// Prevents unbounded memory or ObservableCollection growth during multi-hour sessions.
/// </summary>
public sealed class BoundedTelemetryRingBuffer
{
    private readonly TelemetrySamplePoint[] _items;
    private readonly object _sync = new();
    private int _head;
    private int _count;

    public BoundedTelemetryRingBuffer(int capacity = 450)
    {
        if (capacity < 10 || capacity > 3600)
        {
            throw new ArgumentOutOfRangeException(nameof(capacity), capacity, "Ring buffer capacity must be between 10 and 3600 samples.");
        }

        _items = new TelemetrySamplePoint[capacity];
    }

    public int Capacity => _items.Length;

    public int Count
    {
        get
        {
            lock (_sync)
            {
                return _count;
            }
        }
    }

    public TelemetrySamplePoint? Latest
    {
        get
        {
            lock (_sync)
            {
                if (_count == 0)
                {
                    return null;
                }

                var latestIndex = (_head + _count - 1) % _items.Length;
                return _items[latestIndex];
            }
        }
    }

    public void Add(TelemetrySamplePoint sample)
    {
        lock (_sync)
        {
            if (_count < _items.Length)
            {
                var writeIndex = (_head + _count) % _items.Length;
                _items[writeIndex] = sample;
                _count++;
            }
            else
            {
                _items[_head] = sample;
                _head = (_head + 1) % _items.Length;
            }
        }
    }

    public IReadOnlyList<TelemetrySamplePoint> GetSnapshot()
    {
        lock (_sync)
        {
            if (_count == 0)
            {
                return [];
            }

            var result = new TelemetrySamplePoint[_count];
            for (var i = 0; i < _count; i++)
            {
                result[i] = _items[(_head + i) % _items.Length];
            }

            return result;
        }
    }

    public IReadOnlyList<TelemetrySamplePoint> GetWindow(DateTimeOffset cutoffUtc)
    {
        lock (_sync)
        {
            if (_count == 0)
            {
                return [];
            }

            var result = new List<TelemetrySamplePoint>(_count);
            for (var i = 0; i < _count; i++)
            {
                var item = _items[(_head + i) % _items.Length];
                if (item.TimestampUtc >= cutoffUtc)
                {
                    result.Add(item);
                }
            }

            return result;
        }
    }

    public void Clear()
    {
        lock (_sync)
        {
            Array.Clear(_items);
            _head = 0;
            _count = 0;
        }
    }
}
