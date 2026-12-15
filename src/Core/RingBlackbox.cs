using System;
using System.Collections.Generic;
using System.Diagnostics;

namespace ApapNext.Core;

public readonly record struct BlackboxEntry(long TimestampTicks, string Category, string Message);

public sealed class RingBlackbox
{
    private readonly BlackboxEntry[] _buffer;
    private readonly object _gate = new();
    private int _writeIndex;
    private int _count;

    // C6: Diagnostics default OFF to avoid hot-path overhead
    public volatile bool Enabled;

    public RingBlackbox(int capacity = 512)
    {
        _buffer = new BlackboxEntry[Math.Max(16, capacity)];
    }

    public void Record(string category, string message)
    {
        if (!Enabled)
            return;

        var entry = new BlackboxEntry(Stopwatch.GetTimestamp(), category, message);
        lock (_gate)
        {
            _buffer[_writeIndex] = entry;
            _writeIndex = (_writeIndex + 1) % _buffer.Length;
            if (_count < _buffer.Length)
                _count++;
        }
    }

    public IReadOnlyList<BlackboxEntry> Snapshot()
    {
        lock (_gate)
        {
            if (_count == 0)
                return Array.Empty<BlackboxEntry>();

            var result = new BlackboxEntry[_count];
            var start = (_writeIndex - _count + _buffer.Length) % _buffer.Length;
            for (var i = 0; i < _count; i++)
                result[i] = _buffer[(start + i) % _buffer.Length];
            return result;
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            _writeIndex = 0;
            _count = 0;
        }
    }
}
