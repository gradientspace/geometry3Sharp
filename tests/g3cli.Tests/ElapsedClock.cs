using System;
using System.Threading;

namespace g3cli.Tests
{
    /// <summary>
    /// A clock under which every call takes the same time, <see cref="Elapsed"/>, at once (#2013). A timeout due within it
    /// fires when it is set, so its token is cancelled before the work's first cancellation check; a longer one never
    /// fires. A test of the timeout rules (which limit applies) then does not depend on how fast the work runs: on the
    /// wall clock a 1 ms limit can miss a call that finishes in under 1 ms, and the call returns ok.
    /// </summary>
    sealed class ElapsedClock : TimeProvider
    {
        public TimeSpan Elapsed { get; }
        public ElapsedClock(TimeSpan elapsed) { Elapsed = elapsed; }

        public override ITimer CreateTimer(TimerCallback callback, object state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = new Timer();
            // (a negative dueTime is Timeout.InfiniteTimeSpan: never)
            if (dueTime >= TimeSpan.Zero && dueTime <= Elapsed)
                callback(state);
            return timer;
        }

        sealed class Timer : ITimer
        {
            public bool Change(TimeSpan dueTime, TimeSpan period) => true;
            public void Dispose() { }
            public System.Threading.Tasks.ValueTask DisposeAsync() => default;
        }
    }
}
