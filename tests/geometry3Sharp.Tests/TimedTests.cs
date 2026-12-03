using System;
using System.Diagnostics;
using System.Threading;
using Xunit;

namespace geometry3Sharp.Tests
{
    /// <summary> The watchdog helper that tells a hang from a slow machine (Timed.MakesProgress) </summary>
    public class TimedTests
    {
        [Fact]
        public void SleepingBetweenBeats_DoesNotSpendTheCpuBudget()
        {
            if (!CpuTimeIsReadable) return;
            Assert.True(Timed.MakesProgress(beat => {
                beat();
                Thread.Sleep(450);
                beat();
            }, TimeSpan.FromMilliseconds(100), TimeSpan.FromSeconds(30), out string tripped), tripped);
        }

        [Fact]
        public void BusyWorkerWithoutABeat_TripsTheCpuBudget()
        {
            if (!CpuTimeIsReadable) return;
            var stop = new ManualResetEventSlim();
            try {
                Assert.False(Timed.MakesProgress(beat => {
                    while (!stop.IsSet) Thread.SpinWait(200);
                }, TimeSpan.FromMilliseconds(200), TimeSpan.FromSeconds(30), out string tripped));
                Assert.Equal("no progress for 0.2 s of CPU time", tripped);
            } finally { stop.Set(); }
        }

        [Fact]
        public void Beats_ResetTheCpuBudget()
        {
            if (!CpuTimeIsReadable) return;
            int stop = 0;
            try {
                Assert.True(Timed.MakesProgress(beat => {
                    int id = ThreadCpu.CurrentOsThreadId();
                    Assert.True(ThreadCpu.TryGetCurrent(id, out TimeSpan cpu));
                    for (int i = 0; i < 6; ++i) {
                        TimeSpan target = cpu + TimeSpan.FromMilliseconds(50);
                        while (cpu < target) {
                            if (Volatile.Read(ref stop) != 0) return;
                            Thread.SpinWait(2000);
                            Assert.True(ThreadCpu.TryGetCurrent(id, out cpu));
                        }
                        beat();
                    }

                    // Give the watchdog time to sample after the cumulative CPU time exceeds one interval's budget.
                    Thread.Sleep(500);
                }, TimeSpan.FromMilliseconds(200), TimeSpan.FromSeconds(30), out string tripped), tripped);
            } finally { Volatile.Write(ref stop, 1); }
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void BlockedWorker_TripsTheWallCeiling(bool beatsFirst)
        {
            var release = new ManualResetEventSlim();
            try {
                var sw = Stopwatch.StartNew();
                Assert.False(Timed.MakesProgress(beat => {
                    if (beatsFirst) beat();
                    release.Wait();
                }, TimeSpan.FromSeconds(1), null, out string tripped, wallCeiling: TimeSpan.FromMilliseconds(400)));
                Assert.Equal("no progress for 0.4 s of wall time (ceiling)", tripped);
                Assert.True(sw.Elapsed >= TimeSpan.FromMilliseconds(400));
            } finally { release.Set(); }
        }

        [Fact]
        public void TotalCeiling_FailsARunThatKeepsBeatingButNeverEnds()
        {
            var release = new ManualResetEventSlim();
            try {
                Assert.False(Timed.MakesProgress(beat => { while (!release.IsSet) { Thread.Sleep(20); beat(); } }, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(0.5), out string tripped));
                Assert.Equal("wall total of 0.5 s exceeded", tripped);
            } finally { release.Set(); }
        }

        // #2146: a sample that sees a CPU stall names it, even when the sample itself ran past the total ceiling (a slow read
        // of the worker's CPU time under load); before, the total was judged first and hid the stall
        [Fact]
        public void Verdict_NamesAMeasuredStallBeforeTheTotal()
        {
            Assert.Equal("no progress for 0.2 s of CPU time", Timed.Verdict(false, true, 31, TimeSpan.FromSeconds(120), true,
                TimeSpan.FromSeconds(0.3), TimeSpan.FromSeconds(0.2), 31, TimeSpan.FromSeconds(30)));
            Assert.Equal("wall total of 30 s exceeded", Timed.Verdict(false, true, 31, TimeSpan.FromSeconds(120), true,
                TimeSpan.FromSeconds(0.1), TimeSpan.FromSeconds(0.2), 31, TimeSpan.FromSeconds(30)));
            Assert.Equal("", Timed.Verdict(false, true, 1, TimeSpan.FromSeconds(120), true,
                TimeSpan.FromSeconds(0.1), TimeSpan.FromSeconds(0.2), 1, TimeSpan.FromSeconds(30)));
        }

        // a raced sample (a new beat came, or the worker ended) judges no stall, only the total
        [Fact]
        public void Verdict_RacedSampleJudgesOnlyTheTotal()
        {
            Assert.Equal("", Timed.Verdict(true, true, 200, TimeSpan.FromSeconds(120), true,
                TimeSpan.FromSeconds(9), TimeSpan.FromSeconds(0.2), 5, TimeSpan.FromSeconds(30)));
            Assert.Equal("wall total of 30 s exceeded", Timed.Verdict(true, true, 200, TimeSpan.FromSeconds(120), true,
                TimeSpan.FromSeconds(9), TimeSpan.FromSeconds(0.2), 30, TimeSpan.FromSeconds(30)));
        }

        // the watchdog's reading of another thread and that thread's own reading come from one clock (#2146): read later, it is
        // not smaller, and it is not far ahead
        [Fact]
        public void TryGet_OfAnotherThread_MatchesItsOwnReading()
        {
            if (!CpuTimeIsReadable) return;
            int id = 0;
            TimeSpan own = default;
            var published = new ManualResetEventSlim();
            var stop = new ManualResetEventSlim();
            var t = new Thread(() => {
                int me = ThreadCpu.CurrentOsThreadId();
                Spin(60);
                Assert.True(ThreadCpu.TryGetCurrent(me, out TimeSpan r));
                own = r;
                Volatile.Write(ref id, me);
                published.Set();
                stop.Wait();
            }) { IsBackground = true };
            t.Start();
            try {
                Assert.True(published.Wait(TimeSpan.FromSeconds(30)));
                Assert.True(ThreadCpu.TryGet(Volatile.Read(ref id), out TimeSpan seen));
                Assert.True(seen >= own, $"watchdog reading {seen} is behind the thread's own {own}");
                Assert.True(seen - own < TimeSpan.FromSeconds(1), $"watchdog reading {seen} is far ahead of the thread's own {own}");
            } finally { stop.Set(); t.Join(); }
        }

        [Fact]
        public void SuccessfulRun_HasNoTrippedLimit()
        {
            Assert.True(Timed.MakesProgress(beat => beat(), TimeSpan.FromSeconds(5), null, out string none));
            Assert.Equal("", none);
        }

        [Fact]
        public void ExceptionOfTheAction_IsRethrown()
        {
            Assert.Throws<InvalidOperationException>(() => Timed.MakesProgress(beat => { beat(); throw new InvalidOperationException("x"); }, TimeSpan.FromSeconds(5)));
        }

        // ---- Timed.Finishes: the budget is the CPU time of the worker, not wall-clock seconds (#733) ----

        static bool CpuTimeIsReadable => Environment.OSVersion.Platform == PlatformID.Win32NT || System.IO.File.Exists("/proc/thread-self/stat");

        static void Spin(int ms)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < ms) Thread.SpinWait(200);
        }

        [Fact]
        public void Finishes_AQuickAction_IsTrue_AndItsExceptionIsRethrown()
        {
            Assert.True(Timed.Finishes(() => Thread.Sleep(10), TimeSpan.FromSeconds(1)));
            Assert.Throws<InvalidOperationException>(() => Timed.Finishes(() => throw new InvalidOperationException("x"), TimeSpan.FromSeconds(1)));
        }

        // a loaded machine: the action needs 0.6 s of CPU but 2.4 s of wall-clock time (it waits for a core between its bursts). A wall-clock
        // budget of 1 s called this a hang (#733); the CPU budget does not
        [Fact]
        public void Finishes_ASlowButLightWorker_IsNotAHang()
        {
            if (!CpuTimeIsReadable) return;
            Assert.True(Timed.Finishes(() => { for (int i = 0; i < 6; ++i) { Spin(100); Thread.Sleep(300); } }, TimeSpan.FromSeconds(1)));
        }

        [Fact]
        public void Finishes_AWorkerThatSpinsPastTheBudget_IsAHang()
        {
            if (!CpuTimeIsReadable) return;
            var stop = new ManualResetEventSlim();
            try {
                // (an endless loop: it burns CPU; the wall ceiling of 60 s is only a safety net for the test)
                Assert.False(Timed.Finishes(() => { while (!stop.IsSet) Thread.SpinWait(200); }, TimeSpan.FromSeconds(0.5), TimeSpan.FromSeconds(60)));
            } finally { stop.Set(); }
        }

        [Fact]
        public void Finishes_AWorkerThatBlocksForever_FailsAtTheWallCeiling()
        {
            var release = new ManualResetEventSlim();
            try {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                Assert.False(Timed.Finishes(() => release.Wait(), TimeSpan.FromSeconds(0.2), TimeSpan.FromSeconds(1)));
                Assert.InRange(sw.Elapsed.TotalSeconds, 0.9, 30);
            } finally { release.Set(); }
        }
    }
}
