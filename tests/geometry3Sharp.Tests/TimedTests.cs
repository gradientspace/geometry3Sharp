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
