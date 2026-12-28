using System;
using System.Collections.Generic;
using System.Threading;

namespace NosGm.DAL.Management
{
    /// <summary>
    /// Shared per-host admission gate, not a distributed or per-time-window rate limiter.
    /// A non-admitted request never reaches the database (including the audit sink).
    /// </summary>
    public sealed class ManagementReadConcurrencyGate
    {
        private readonly object _sync = new object();
        private readonly Dictionary<long, int> _activeByActor = new Dictionary<long, int>();
        private readonly int _maximumTotal;
        private readonly int _maximumPerActor;
        private int _active;
        private long _rejected;

        public ManagementReadConcurrencyGate(int maximumTotal = 32, int maximumPerActor = 4)
        {
            if (maximumTotal < 1 || maximumPerActor < 1 || maximumPerActor > maximumTotal)
                throw new ArgumentOutOfRangeException(nameof(maximumPerActor));
            _maximumTotal = maximumTotal;
            _maximumPerActor = maximumPerActor;
        }

        public long RejectedCount => Interlocked.Read(ref _rejected);

        internal bool TryEnter(long? actorId, out IDisposable lease)
        {
            long key = actorId.GetValueOrDefault(); // All unauthenticated requests share one bucket.
            lock (_sync)
            {
                _activeByActor.TryGetValue(key, out int activeForActor);
                if (_active >= _maximumTotal || activeForActor >= _maximumPerActor)
                {
                    Interlocked.Increment(ref _rejected);
                    lease = null;
                    return false;
                }

                _active++;
                _activeByActor[key] = activeForActor + 1;
                lease = new Lease(this, key);
                return true;
            }
        }

        private void Exit(long key)
        {
            lock (_sync)
            {
                int activeForActor = _activeByActor[key];
                if (activeForActor == 1) _activeByActor.Remove(key);
                else _activeByActor[key] = activeForActor - 1;
                _active--;
            }
        }

        private sealed class Lease : IDisposable
        {
            private ManagementReadConcurrencyGate _owner;
            private readonly long _key;

            public Lease(ManagementReadConcurrencyGate owner, long key)
            {
                _owner = owner;
                _key = key;
            }

            public void Dispose() => Interlocked.Exchange(ref _owner, null)?.Exit(_key);
        }
    }
}
