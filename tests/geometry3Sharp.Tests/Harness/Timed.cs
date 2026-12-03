using System;
using System.Diagnostics;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Threading;

namespace geometry3Sharp.Tests
{
    /// <summary>
    /// Time budgets for code that might not terminate. The code runs on a thread of its own: with Task.Run it waits
    /// for a thread-pool thread first, and while other test classes keep the pool busy (Parallel.For) that wait alone
    /// can exceed the budget (seen on net48, whose pool adds threads slowly).
    /// </summary>
    public static class Timed
    {
        /// <summary>
        /// true if action finished; false if it did not end although its thread used budget of CPU time (a hang: a loop that never
        /// ends burns CPU), or, for a run that uses no CPU at all (a deadlock, a wait that never ends), did not end within the wall
        /// ceiling (default: 20 times the budget, at least 2 minutes). A fixed number of wall-clock seconds measured the load of
        /// the machine, not the hang: in a full run an operation of 1-2 s alone took over 10 s (#733, #671, #676). An exception it
        /// threw is rethrown. A run that does not finish keeps running in the background (it cannot be cancelled). Where the CPU
        /// time of a thread cannot be read (neither Windows nor Linux), the budget is wall-clock seconds as before.
        /// </summary>
        public static bool Finishes(Action action, TimeSpan budget, TimeSpan? wallCeiling = null)
        {
            Exception error = null;
            int tid = 0;
            var thread = new Thread(() => {
                Volatile.Write(ref tid, ThreadCpu.CurrentOsThreadId());
                try { action(); } catch (Exception e) { error = e; }
            }) { IsBackground = true };
            long started = Stopwatch.GetTimestamp();
            thread.Start();
            TimeSpan ceiling = wallCeiling ?? TimeSpan.FromSeconds(Math.Max(120, 20 * budget.TotalSeconds));
            bool cpuKnown = true;
            while (!thread.Join(100)) {
                double wall = (Stopwatch.GetTimestamp() - started) / (double)Stopwatch.Frequency;
                if (wall >= ceiling.TotalSeconds)
                    return false;
                if (cpuKnown) {
                    int id = Volatile.Read(ref tid);
                    if (id > 0 && ThreadCpu.TryGet(id, out TimeSpan cpu)) {
                        if (cpu >= budget) return false;
                    }
                    else if (id != 0)
                        cpuKnown = false;       // (id 0: not published yet; otherwise not readable here: the wall clock of the budget below)
                }
                else if (wall >= budget.TotalSeconds)
                    return false;
            }
            if (error != null)
                ExceptionDispatchInfo.Capture(error).Throw();
            return true;
        }

        /// <summary>
        /// True if the worker completes without using stall CPU time between beats. The first interval starts with the
        /// worker. Call the beat from the worker thread so it can sample its CPU clock directly. A stalled worker
        /// also has a wall ceiling of 20 times stall, at least two minutes. If CPU time is
        /// unavailable, stall is measured in wall time. The optional total is a wall ceiling for the whole run.
        /// Exceptions are rethrown, and a timed-out worker continues in the background.
        /// </summary>
        public static bool MakesProgress(Action<Action> action, TimeSpan stall, TimeSpan? total = null)
        {
            return MakesProgress(action, stall, total, out _);
        }

        /// <summary> As above. tripped names the limit that ended the run, or is empty on success. </summary>
        public static bool MakesProgress(Action<Action> action, TimeSpan stall, TimeSpan? total, out string tripped,
            TimeSpan? wallCeiling = null)
        {
            tripped = "";
            long started = Stopwatch.GetTimestamp();
            TimeSpan ceiling = wallCeiling ?? TimeSpan.FromSeconds(Math.Max(120, 20 * stall.TotalSeconds));
            Exception error = null;
            // Publish the worker id and both beat timestamps together. A sample from one beat must never be
            // compared to the wall timestamp of another.
            Tuple<int, long, TimeSpan?> last = null;
            var thread = new Thread(() => {
                Thread worker = Thread.CurrentThread;
                int id = ThreadCpu.CurrentOsThreadId();
                void Beat()
                {
                    TimeSpan reading = default;
                    bool cpuKnown = id > 0 && (Thread.CurrentThread == worker
                        ? ThreadCpu.TryGetCurrent(id, out reading)
                        : ThreadCpu.TryGet(id, out reading));
                    TimeSpan? cpu = cpuKnown ? reading : (TimeSpan?)null;
                    Volatile.Write(ref last, Tuple.Create(id, Stopwatch.GetTimestamp(), cpu));
                }
                try { Beat(); action(Beat); } catch (Exception e) { error = e; }
            }) { IsBackground = true };
            thread.Start();
            while (!thread.Join(100)) {
                var beat = Volatile.Read(ref last);
                long now = Stopwatch.GetTimestamp();
                if (total.HasValue && (now - started) / (double)Stopwatch.Frequency >= total.Value.TotalSeconds) {
                    tripped = FormattableString.Invariant($"wall total of {total.Value.TotalSeconds:G} s exceeded");
                    return false;
                }

                double wallIdle = (now - (beat?.Item2 ?? started)) / (double)Stopwatch.Frequency;
                TimeSpan cpu = default;
                bool cpuKnown = beat != null && beat.Item3.HasValue && ThreadCpu.TryGet(beat.Item1, out cpu);
                if (!ReferenceEquals(beat, Volatile.Read(ref last)) || thread.Join(0))
                    continue;

                if (wallIdle >= ceiling.TotalSeconds) {
                    tripped = FormattableString.Invariant($"no progress for {ceiling.TotalSeconds:G} s of wall time (ceiling)");
                    return false;
                }
                if (cpuKnown ? cpu - beat.Item3.Value >= stall : beat != null && wallIdle >= stall.TotalSeconds) {
                    string clock = cpuKnown ? "CPU" : "wall";
                    tripped = FormattableString.Invariant($"no progress for {stall.TotalSeconds:G} s of {clock} time");
                    return false;
                }
            }
            if (error != null)
                ExceptionDispatchInfo.Capture(error).Throw();
            return true;
        }
    }

    /// <summary> The CPU time a thread of this process has used: Windows (GetCurrentThreadId) and Linux (/proc/thread-self/stat) </summary>
    static class ThreadCpu
    {
        [DllImport("kernel32.dll")]
        static extern uint GetCurrentThreadId();

        /// <summary> the OS id of the calling thread, or -1 if it cannot be told (then TryGet is not asked) </summary>
        public static int CurrentOsThreadId()
        {
            try {
                if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
                    return (int)GetCurrentThreadId();
                if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux)) {
                    string stat = System.IO.File.ReadAllText("/proc/thread-self/stat");
                    int space = stat.IndexOf(' ');
                    if (space > 0 && int.TryParse(stat.Substring(0, space), out int id) && id > 0)
                        return id;
                }
            } catch (Exception) { }
            return -1;
        }

        [DllImport("kernel32.dll")]
        static extern IntPtr GetCurrentThread();

        [DllImport("kernel32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool GetThreadTimes(IntPtr thread, out long creation, out long exit, out long kernel, out long user);

        // Linux's native timespec contains two 64-bit longs on 64-bit platforms.
        [DllImport("libc")]
        static extern int clock_gettime(int clockId, out Timespec time);

        [StructLayout(LayoutKind.Sequential)]
        struct Timespec
        {
            public long Seconds, Nanoseconds;
        }

        // A replay can beat thousands of times. Read the current thread directly without enumerating all process
        // threads at each beat. Keep the existing reader as a fallback for other ABIs and unavailable native clocks.
        public static bool TryGetCurrent(int id, out TimeSpan cpu)
        {
            try {
                if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows)
                    && GetThreadTimes(GetCurrentThread(), out _, out _, out long kernel, out long user)) {
                    cpu = TimeSpan.FromTicks(kernel + user);
                    return true;
                }
                const int ThreadCpuClock = 3; // CLOCK_THREAD_CPUTIME_ID on Linux
                if (IntPtr.Size == 8 && RuntimeInformation.IsOSPlatform(OSPlatform.Linux)
                    && clock_gettime(ThreadCpuClock, out Timespec time) == 0) {
                    cpu = TimeSpan.FromTicks(time.Seconds * TimeSpan.TicksPerSecond + time.Nanoseconds / 100);
                    return true;
                }
            } catch (Exception) { }
            return TryGet(id, out cpu);
        }

        public static bool TryGet(int osThreadId, out TimeSpan cpu)
        {
            cpu = TimeSpan.Zero;
            try {
                using (Process me = Process.GetCurrentProcess()) {
                    foreach (ProcessThread t in me.Threads) {
                        try {
                            if (t.Id == osThreadId) { cpu = t.TotalProcessorTime; return true; }
                        } catch (Exception) { }
                        finally { t.Dispose(); }
                    }
                }
            } catch (Exception) { }
            return false;
        }
    }
}
