using System.Collections.Concurrent;
using Poppy.Core.Engines;
using Poppy.Core.Ops;

namespace Poppy.Core.Tests;

/// <summary>
/// Poppy once froze for good right after every engine install: the install reset the engine
/// probes, and the next one ran on the UI thread, blocked on async work whose continuations
/// were queued back to that same (blocked) thread. These tests run the probes on a thread
/// that behaves like a WPF UI thread and fail if any of them never answers.
/// </summary>
public class UiThreadProbeTests
{
    /// <summary>A one-thread SynchronizationContext: posted work runs only when the thread is free, like a dispatcher.</summary>
    sealed class SingleThreadContext : SynchronizationContext
    {
        readonly BlockingCollection<(SendOrPostCallback, object?)> queue = new();
        public override void Post(SendOrPostCallback d, object? state) => queue.Add((d, state));
        public override void Send(SendOrPostCallback d, object? state) => d(state);
        public void Complete() => queue.CompleteAdding();
        public void RunLoop() { foreach (var (d, s) in queue.GetConsumingEnumerable()) d(s); }
    }

    /// <summary>Runs work inside a posted callback on a UI-like STA thread; null on success, else what went wrong.</summary>
    static string? OnUiLikeThread(Action work, TimeSpan timeout)
    {
        Exception? error = null;
        var done = new ManualResetEventSlim();
        var ctx = new SingleThreadContext();
        var t = new Thread(() =>
        {
            SynchronizationContext.SetSynchronizationContext(ctx);
            ctx.Post(_ =>
            {
                try { work(); } catch (Exception e) { error = e; }
                done.Set();
                ctx.Complete();
            }, null);
            ctx.RunLoop();
        }) { IsBackground = true };
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        if (!done.Wait(timeout)) return $"no answer in {timeout.TotalSeconds} s (deadlock)";
        return error?.ToString();
    }

    static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    [Fact]
    public void HeicProbeAnswersOnTheUiThreadAfterAReset()
    {
        Assert.Null(OnUiLikeThread(() => { WicImaging.Reset(); _ = WicImaging.CanEncodeHeic; }, Timeout));
    }

    [Fact]
    public void SyncProcessRunAnswersOnTheUiThread()
    {
        Assert.Null(OnUiLikeThread(() =>
        {
            var r = ProcessRunner.Run("cmd.exe", ["/c", "echo", "hi"], TimeSpan.FromSeconds(20));
            Assert.Contains("hi", r.StdOut);
        }, Timeout));
    }

    /// <summary>What Poppy's UI does after an install: refresh, then the Engines page and the ring.</summary>
    [Fact]
    public void EveryProbeAnswersOnTheUiThreadAfterARefresh()
    {
        Assert.Null(OnUiLikeThread(() =>
        {
            Engines.Engines.Refresh();
            foreach (var e in EngineInstaller.All) e.IsInstalled();
            foreach (var f in new[] { "a.png", "a.heic", "a.mp4", "a.mp3", "a.pdf", "a.docx", "a.md", "a.zip" })
                foreach (var m in Enum.GetValues<RingMode>()) Catalog.Items(m, [f]);
        }, Timeout));
    }
}
