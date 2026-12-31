using System.Diagnostics;

namespace Gamepadly.Desktop.Platform.Transport;

/// <summary>Measures physical FD2 notifications only. No USB clock, ACK or battery traffic.</summary>
internal sealed class Pro2BleRateMeter(long startTicks)
{
    private readonly object _sync = new();
    private readonly double[] _intervals = new double[512];
    private long _start = startTicks;
    private long? _last;
    private uint? _motionClock;
    private int _raw, _valid, _advances, _count;
    private int _windows, _over200;
    private ushort? _lastInterval;

    // Each physical link has one watchdog. Keep the diagnostic cadence local to that link.
    internal Pro2BleWindow SampleAndLog(long now, ushort? interval, string preference, Action<string> log, string tag = "BLE")
    {
        var sample = Sample(now);
        _over200 = sample.Over200Candidate ? _over200 + 1 : 0;
        if (++_windows <= 6 || _windows % 30 == 0 || interval != _lastInterval || _over200 == 5)
            log($"[{tag}] {sample.Describe(preference, interval)} over200Windows={_over200}");
        _lastInterval = interval;
        return sample;
    }

    // A null clock means that the notification failed to read or parse. Keep it in the raw rate.
    public void Record(long now, uint? motionClock)
    {
        lock (_sync)
        {
            _raw++;
            if (motionClock is not uint timestamp) return;

            _valid++;
            if (_motionClock is uint previous && unchecked(timestamp - previous) is > 0 and < 0x80000000u)
                _advances++;
            _motionClock = timestamp;
            if (_last is long last)
            {
                now = Math.Max(last, now);
                if (_count < _intervals.Length)
                    _intervals[_count++] = Stopwatch.GetElapsedTime(last, now).TotalMilliseconds;
            }
            _last = now;
        }
    }

    public Pro2BleWindow Sample(long now)
    {
        lock (_sync)
        {
            double seconds = Stopwatch.GetElapsedTime(_start, now).TotalSeconds;
            if (seconds <= 0) return default;

            var intervals = _intervals.AsSpan(0, _count);
            intervals.Sort();
            double sum = 0, squares = 0;
            int gaps = 0, bursts = 0;
            foreach (double ms in intervals)
            {
                sum += ms;
                squares += ms * ms;
                if (ms > 20) gaps++;
                if (ms < 1) bursts++;
            }
            double mean = sum / Math.Max(1, _count);
            double jitter = Math.Sqrt(Math.Max(0, squares / Math.Max(1, _count) - mean * mean));
            var sample = new Pro2BleWindow(
                _raw / seconds, _valid / seconds, _advances / seconds, _raw - _valid,
                _count == 0 ? 0 : intervals[(_count - 1) / 2],
                _count == 0 ? 0 : intervals[(_count * 95 - 1) / 100],
                _count == 0 ? 0 : intervals[^1], jitter, gaps, bursts);

            _start = now;
            _raw = _valid = _advances = _count = 0;
            return sample;
        }
    }
}

internal readonly record struct Pro2BleWindow(
    double RawHz, double ParsedHz, double ClockHz, int Invalid,
    double P50, double P95, double Max, double Jitter, int Gaps, int Bursts)
{
    // Windows may deliver several callbacks together. Neither those bursts nor a repeated
    // motion timestamp establish a higher device rate. This is a diagnostic signal only.
    internal bool Over200Candidate => ParsedHz > 200 && ClockHz > 200 && P50 is >= 1 and < 5 &&
        P95 <= 7.5 && Bursts < ParsedHz * 0.1 && Invalid == 0;

    internal string Describe(string preference, ushort? interval)
    {
        string link = interval is > 0 ? FormattableString.Invariant($"{interval * 1.25:F2}ms") : "unknown";
        return FormattableString.Invariant($"FD2 preference={preference} interval={link} rawHz={RawHz:F2} parsedHz={ParsedHz:F2} clockHz={ClockHz:F2} invalid={Invalid} p50Ms={P50:F2} p95Ms={P95:F2} maxMs={Max:F2} jitterMs={Jitter:F2} gapsOver20ms={Gaps} burstsUnder1ms={Bursts}");
    }
}
