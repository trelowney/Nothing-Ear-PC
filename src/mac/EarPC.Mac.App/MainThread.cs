using System.Collections.Concurrent;
using System.Runtime.InteropServices;

namespace EarPC.Mac.App;

/// <summary>
/// Runs work on the main thread. It uses performSelectorOnMainThread and not the main dispatch queue,
/// because that queue stands still while a dialog opened from it is on screen.
/// </summary>
internal static unsafe class MainThread
{
    private static readonly ConcurrentQueue<Action> Queue = new();
    private static int _id;
    private static nint _runner;

    private sealed class Context : SynchronizationContext
    {
        public override void Post(SendOrPostCallback d, object? state) => MainThread.Post(() => d(state));
        public override void Send(SendOrPostCallback d, object? state) => Invoke(() => { d(state); return 0; }).GetAwaiter().GetResult();
        public override SynchronizationContext CreateCopy() => this;
    }

    public static event Action<Exception>? Failed;

    public static bool IsCurrent => Environment.CurrentManagedThreadId == _id;

    public static void Initialize()
    {
        _id = Environment.CurrentManagedThreadId;
        nint cls = ObjC.DefineClass("EarPCRunner", [],
            ("run:", (nint)(delegate* unmanaged<nint, nint, nint, void>)&Run, "v@:@"));
        _runner = ObjC.Send(ObjC.Send(cls, "alloc"), "init");
        SynchronizationContext.SetSynchronizationContext(new Context());
    }

    public static void Post(Action action)
    {
        Queue.Enqueue(action);
        nint pool = ObjC.objc_autoreleasePoolPush();
        ObjC.Send(_runner, "performSelectorOnMainThread:withObject:waitUntilDone:", ObjC.Sel("run:"), 0, 0);
        ObjC.objc_autoreleasePoolPop(pool);
    }

    public static Task<T> Invoke<T>(Func<T> function)
    {
        if (IsCurrent)
        {
            return Task.FromResult(function());
        }
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        Post(() =>
        {
            try { done.SetResult(function()); }
            catch (Exception ex) { done.SetException(ex); }
        });
        return done.Task;
    }

    /// <summary>For code called by macOS, where an exception would end the app.</summary>
    public static void Guard(Action action)
    {
        try { action(); }
        catch (Exception ex) { Failed?.Invoke(ex); }
    }

    public static T Guard<T>(Func<T> function, T fallback)
    {
        try { return function(); }
        catch (Exception ex)
        {
            Failed?.Invoke(ex);
            return fallback;
        }
    }

    [UnmanagedCallersOnly]
    private static void Run(nint self, nint selector, nint argument)
    {
        if (Queue.TryDequeue(out var action))
        {
            Guard(action);
        }
    }
}
