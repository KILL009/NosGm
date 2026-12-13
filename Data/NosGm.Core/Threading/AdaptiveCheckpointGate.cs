using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace NosGm.Core.Threading
{
    public static class CheckpointSchedule
    {
        // Stable, monotonic offsets for a fixed snapshot of active players.
        // The caller chooses the wave size; the same pacing math is exercised
        // by the synthetic SQL load harness.
        public static long DueOffsetMs(int index, int count, int windowMs, int phaseMs)
        {
            if (count<=0 || index<0 || index>=count || windowMs<0 || phaseMs<0)
                throw new ArgumentOutOfRangeException(nameof(index));
            return phaseMs + (long)windowMs * index / count;
        }
    }

    // Process-local admission control. A permit is acquired before a SQL
    // context/transaction is opened, and held through all retries and commit.
    // Waiters do not consume database connections. FIFO, no dropped requests.
    public sealed class AdaptiveCheckpointGate
    {
        private readonly object sync = new object();
        private readonly Queue<TaskCompletionSource<Lease>> waiting = new Queue<TaskCompletionSource<Lease>>();
        private readonly int minimum, maximum;
        private readonly double targetMs;
        private int limit, active, peak, highWater, healthy;
        private long admitted, completed, failures, pressure, increases, decreases;
        private double totalWaitMs, maxWaitMs, totalServiceMs, maxServiceMs, ewma;

        public AdaptiveCheckpointGate(int minimum, int initial, int maximum, double targetMs)
        {
            if (minimum < 1 || initial < minimum || maximum < initial || targetMs <= 0)
                throw new ArgumentOutOfRangeException(nameof(initial));
            this.minimum = minimum; this.maximum = maximum; this.targetMs = targetMs;
            limit = initial;
        }

        public Task<Lease> EnterAsync()
        {
            lock (sync)
            {
                var waiter = new TaskCompletionSource<Lease>(TaskCreationOptions.RunContinuationsAsynchronously);
                // Store enqueue time in the lease, not in a SQL context.
                var lease = new Lease(this);
                pendingTimes.Add(waiter, lease);
                waiting.Enqueue(waiter);
                highWater = Math.Max(highWater, waiting.Count);
                Drain();
                return waiter.Task;
            }
        }

        private readonly Dictionary<TaskCompletionSource<Lease>, Lease> pendingTimes =
            new Dictionary<TaskCompletionSource<Lease>, Lease>();

        private void Drain()
        {
            while (active < limit && waiting.Count > 0)
            {
                var waiter = waiting.Dequeue();
                var lease = pendingTimes[waiter];
                pendingTimes.Remove(waiter);
                lease.Admit();
                active++;
                admitted++;
                peak = Math.Max(peak, active);
                totalWaitMs += lease.WaitMs;
                maxWaitMs = Math.Max(maxWaitMs, lease.WaitMs);
                waiter.SetResult(lease);
            }
        }

        private void Release(Lease lease, bool success, bool pressured)
        {
            lock (sync)
            {
                active--;
                completed++;
                if (!success) failures++;
                double ms = lease.ServiceMs;
                totalServiceMs += ms;
                maxServiceMs = Math.Max(maxServiceMs, ms);
                ewma = completed == 1 ? ms : 0.125 * ms + 0.875 * ewma;
                // AIMD with hysteresis: slow/failing transactions lower the
                // ceiling; 24 healthy completions under demand allow +1.
                if (pressured || ms > targetMs * 2 || ewma > targetMs)
                {
                    pressure++;
                    healthy = 0;
                    int next = Math.Max(minimum, limit / 2);
                    if (next < limit) { limit = next; decreases++; }
                }
                else if (success && ewma < targetMs * 0.65 && waiting.Count > 0)
                {
                    if (++healthy >= 24)
                    {
                        healthy = 0;
                        if (limit < maximum) { limit++; increases++; }
                    }
                }
                else healthy = 0;
                Drain();
            }
        }

        public Snapshot Read()
        {
            lock (sync)
                return new Snapshot {
                    Limit=limit, Active=active, Waiting=waiting.Count, PeakActive=peak,
                    PeakWaiting=highWater, Admitted=admitted, Completed=completed,
                    Failed=failures, PressureEvents=pressure, Increases=increases, Decreases=decreases,
                    TotalWaitMs=totalWaitMs, MaxWaitMs=maxWaitMs, TotalServiceMs=totalServiceMs,
                    MaxServiceMs=maxServiceMs, ServiceEwmaMs=ewma
                };
        }

        public sealed class Snapshot
        {
            public int Limit, Active, Waiting, PeakActive, PeakWaiting;
            public long Admitted, Completed, Failed, PressureEvents, Increases, Decreases;
            public double TotalWaitMs, MaxWaitMs, TotalServiceMs, MaxServiceMs, ServiceEwmaMs;
        }

        public sealed class Lease : IDisposable
        {
            private readonly AdaptiveCheckpointGate owner;
            private readonly Stopwatch clock=Stopwatch.StartNew();
            private int released;
            private bool success, pressured;
            public double WaitMs { get; private set; }
            internal double ServiceMs { get { return clock.Elapsed.TotalMilliseconds; } }
            internal Lease(AdaptiveCheckpointGate owner) { this.owner=owner; }
            internal void Admit() { WaitMs=clock.Elapsed.TotalMilliseconds; clock.Restart(); }
            public void MarkPressure() { pressured=true; }
            public void Complete(bool succeeded) { success=succeeded; }
            public void Dispose()
            {
                if (Interlocked.Exchange(ref released,1)==0) owner.Release(this,success,pressured);
            }
        }
    }
}
