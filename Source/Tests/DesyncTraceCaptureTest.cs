using System.Runtime.CompilerServices;
using Multiplayer.Client;
using Multiplayer.Client.Desyncs;

namespace Tests;

public class DesyncTraceCaptureTest
{
    [TestCase(DesyncTracingMode.None)]
    [TestCase((DesyncTracingMode)99)]
    public void DisabledOrUnknownModeDoesNotCollect(DesyncTracingMode mode)
    {
        Assert.That(DesyncTraceCapture.TryCapture(mode, out var trace), Is.False);
        Assert.That(trace, Is.EqualTo(default(DesyncTrace)));
    }

    [Test]
    public void FastReturnsContextMarkerWithoutAllocatingManagedStacks()
    {
        for (int i = 0; i < 100; i++)
            DesyncTraceCapture.TryCapture(DesyncTracingMode.Fast, out _);
        // In a full test run the first round sometimes counts a few KB that TryCapture did not allocate. The later rounds
        // don't, and an allocation on every call shows in each of them.
        long allocated = long.MaxValue;
        for (int round = 0; round < 5; round++)
            allocated = Math.Min(allocated, BytesAllocatedByFastCaptures(10000));

        Assert.That(allocated, Is.Zero, "Fast must not allocate stack traces or format event strings");
        Assert.That(DesyncTraceCapture.TryCapture(DesyncTracingMode.Fast, out var trace), Is.True);
        Assert.That(trace.Text, Is.SameAs(DesyncTraceCapture.FastDescription));
        Assert.That(trace.Depth, Is.Zero);
        Assert.That(trace.Hash, Is.Zero);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static long BytesAllocatedByFastCaptures(int calls)
    {
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < calls; i++)
            DesyncTraceCapture.TryCapture(DesyncTracingMode.Fast, out _);
        return GC.GetAllocatedBytesForCurrentThread() - before;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static DesyncTrace CaptureFromDiagnosticCaller()
    {
        DesyncTraceCapture.TryCapture(DesyncTracingMode.Slow, out var trace);
        return trace;
    }

    [Test]
    public void SlowCapturesDetailedManagedCallerFrames()
    {
        var trace = CaptureFromDiagnosticCaller();
        Assert.That(trace.Text, Does.Contain(nameof(CaptureFromDiagnosticCaller)));
        Assert.That(trace.Depth, Is.InRange(1, DesyncTraceCapture.MaxDepth));
        Assert.That(trace.Text, Is.Not.EqualTo(DesyncTraceCapture.FastDescription));
    }

    [Test]
    public void SwitchingModesDoesNotReuseSlowStackData()
    {
        DesyncTraceCapture.TryCapture(DesyncTracingMode.Slow, out var trace);
        Assert.That(trace.Depth, Is.Positive);
        DesyncTraceCapture.TryCapture(DesyncTracingMode.Fast, out trace);
        Assert.That(trace.Text, Is.EqualTo(DesyncTraceCapture.FastDescription));
        DesyncTraceCapture.TryCapture(DesyncTracingMode.None, out trace);
        Assert.That(trace, Is.EqualTo(default(DesyncTrace)));
    }
}
