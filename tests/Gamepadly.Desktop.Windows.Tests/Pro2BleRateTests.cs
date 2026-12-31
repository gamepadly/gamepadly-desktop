using System.Diagnostics;
using Gamepadly.Desktop.Platform.Transport;
using Windows.Devices.Bluetooth;
using Xunit;

namespace Gamepadly.Desktop.Windows.Tests;

public sealed class Pro2BleRateTests
{
    [Fact]
    public void BackgroundTimerPreferenceEndsWithLastBleSession()
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000)) return;
        Assert.True(Pro2BleTimerPolicy.TryRead(out var before));
        using (var first = Pro2BleTimerPolicy.Acquire())
        using (var second = Pro2BleTimerPolicy.Acquire())
        {
            Assert.NotNull(first);
            Assert.NotNull(second);
            first.Dispose();
            Assert.True(Pro2BleTimerPolicy.TryRead(out var active));
            Assert.Equal(before.ControlMask | 4u, active.ControlMask);
            Assert.Equal(before.StateMask & ~4u, active.StateMask);
        }
        Assert.True(Pro2BleTimerPolicy.TryRead(out var restored));
        Assert.Equal(before.ControlMask, restored.ControlMask);
        Assert.Equal(before.StateMask, restored.StateMask);
    }

    [Fact]
    public void FixedIntervalProjectsThroughWinRTWithoutChangingThePreset()
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000)) return;

        var system = BluetoothLEPreferredConnectionParameters.ThroughputOptimized;
        var before = (system.MinConnectionInterval, system.MaxConnectionInterval);
        var fast = Pro2BleInterval.Create();
        Assert.Equal(6, fast.MinConnectionInterval);
        Assert.Equal(6, fast.MaxConnectionInterval);
        Assert.Equal(0, fast.ConnectionLatency);
        Assert.Equal(600, fast.LinkTimeout);
        Assert.Equal(before, (system.MinConnectionInterval, system.MaxConnectionInterval));
    }

    private static Pro2BleWindow Stream(int hz, bool repeat = false, bool batched = false)
    {
        var meter = new Pro2BleRateMeter(0);
        for (int i = 0; i < hz; i++)
        {
            long ticks = (batched ? i / 2 * 2 : i) * Stopwatch.Frequency / hz;
            meter.Record(ticks, repeat ? 0u : (uint)i);
        }
        return meter.Sample(Stopwatch.Frequency);
    }

    [Fact]
    public void SeparatesInvalidNotificationsClockWrapAndGapsAcrossWindows()
    {
        var meter = new Pro2BleRateMeter(0);
        meter.Record(Stopwatch.Frequency / 2, uint.MaxValue);
        meter.Record(Stopwatch.Frequency * 3 / 4, null);
        var first = meter.Sample(Stopwatch.Frequency);
        Assert.Equal(2, first.RawHz);
        Assert.Equal(1, first.ParsedHz);
        Assert.Equal(1, first.Invalid);
        meter.Record(Stopwatch.Frequency, 0);
        meter.Record(Stopwatch.Frequency, 0);
        var second = meter.Sample(2 * Stopwatch.Frequency);
        Assert.Equal(1, second.ClockHz);
        Assert.Equal(1, second.Gaps);
        Assert.Equal(1, second.Bursts);
        Assert.Equal(500, second.P95);
        Assert.Equal(250, second.Jitter);
        Assert.Equal(0, meter.Sample(3 * Stopwatch.Frequency).ParsedHz);
        Assert.Contains("interval=7.50ms", second.Describe("trial", 6));
        Assert.Contains("interval=unknown", second.Describe("system", null));
    }

    [Fact]
    public void Over200RequiresMoreThanFastArrivalOfRepeatedOrBatchedReports()
    {
        Assert.False(Stream(133).Over200Candidate);
        Assert.False(Stream(200).Over200Candidate);
        Assert.False(Stream(250, repeat: true).Over200Candidate);
        Assert.False(Stream(250, batched: true).Over200Candidate);
        Assert.True(Stream(250).Over200Candidate);
    }

    [Fact]
    public void PreservesHealthyLinksAndToleratesOneBadWindow()
    {
        var requests = new List<bool>();
        using var link = new Pro2BleLink(fast => { requests.Add(fast); return new Lease(); }, _ => { });
        link.Start();
        Assert.Equal([true], requests);
        link.Observe(Stream(67)); // Still negotiating.
        link.Observe(Stream(133));
        link.Observe(Stream(80));
        link.Observe(Stream(125));
        link.Observe(Stream(133));
        Assert.Equal([true], requests);
    }

    [Theory]
    [InlineData("exception")]
    [InlineData("rejected")]
    [InlineData("clamped")]
    [InlineData("silent")]
    [InlineData("unstable")]
    [InlineData("parse-failures")]
    public void FallsBackOnceAndReleasesEveryRequest(string failure)
    {
        var requests = new List<bool>();
        var leases = new List<Lease>();
        var link = new Pro2BleLink(fast =>
        {
            requests.Add(fast);
            if (fast && failure == "exception") throw new NotSupportedException();
            if (fast && failure == "rejected") return null;
            var lease = new Lease();
            leases.Add(lease);
            return lease;
        }, _ => { });
        link.Start();
        link.Observe(Stream(67));
        var sample = failure switch
        {
            "silent" => default,
            "unstable" => Stream(133) with { Max = 200 },
            "parse-failures" => Stream(133) with { RawHz = 160 },
            _ => Stream(67)
        };
        for (int i = 0; i < 6; i++) link.Observe(sample);
        Assert.Equal([true, false], requests);
        Assert.Equal("ThroughputOptimized", link.Preference);
        Assert.Equal(0, leases[^1].Disposals);
        link.Dispose();
        Assert.All(leases, lease => Assert.Equal(1, lease.Disposals));
    }

    [Fact]
    public void JoyConWatchdogsMeasureAndFallBackIndependently()
    {
        var logs = new List<string>();
        var leftLease = new Lease();
        var rightLease = new Lease();
        var preset = new Lease();
        using var left = new Pro2BleLink(fast => fast ? leftLease : null, logs.Add);
        using var right = new Pro2BleLink(fast => fast ? rightLease : preset, logs.Add);
        var leftMeter = new Pro2BleRateMeter(0);
        var rightMeter = new Pro2BleRateMeter(0);
        left.Start();
        right.Start();
        for (int second = 0; second < 3; second++)
        {
            long start = second * Stopwatch.Frequency;
            for (int i = 0; i < 133; i++)
            {
                long ticks = start + i * Stopwatch.Frequency / 133;
                uint timestamp = (uint)(second * 133 + i);
                leftMeter.Record(ticks, timestamp);
                if (i % 2 == 0) rightMeter.Record(ticks, timestamp);
            }
            long now = start + Stopwatch.Frequency;
            left.Observe(leftMeter.SampleAndLog(now, 6, left.Preference, logs.Add, "JC2-L"));
            right.Observe(rightMeter.SampleAndLog(now, 12, right.Preference, logs.Add, "JC2-R"));
        }
        Assert.Contains(logs, line => line.StartsWith("[JC2-L] FD2") && line.Contains("interval=7.50ms") && line.Contains("parsedHz=133.00"));
        Assert.Contains(logs, line => line.StartsWith("[JC2-R] FD2") && line.Contains("interval=15.00ms") && line.Contains("parsedHz=67.00"));
        Assert.Equal("ThroughputOptimized", right.Preference);
        Assert.Equal(1, rightLease.Disposals);
        right.Dispose();
        Assert.Equal(1, preset.Disposals);
        Assert.Equal("7.5ms", left.Preference);
        Assert.Equal(0, leftLease.Disposals);
        Assert.Equal(0, leftMeter.Sample(4 * Stopwatch.Frequency).ParsedHz);
    }

    [Fact]
    public void KeepsNativeConnectionIfBothPreferencesAreUnavailable()
    {
        using var link = new Pro2BleLink(_ => null, _ => { });
        link.Start();
        link.Observe(Stream(67));
        Assert.Equal("system", link.Preference);
    }

    private sealed class Lease : IDisposable
    {
        public int Disposals { get; private set; }
        public void Dispose() => Disposals++;
    }
}
