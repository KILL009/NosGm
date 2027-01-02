using System;
using System.Threading;
using NosGm.DAL.EF.Cache;
using NosGm.DAL.Interface;

namespace NosGm.DAL.DAO
{
    // One owned, permanent-entry cache per modern definition DAO. The operation lease
    // keeps a SQL write and its cache publication in order, including full loads and
    // explicit invalidation. There is no background timer or global cache.
    internal sealed class DefinitionCacheLifetime<TValue> : IDisposable
    {
        private bool _disposed;
        internal object SyncRoot { get; } = new object();
        internal ICacheService<short, TValue> Cache { get; }

        internal DefinitionCacheLifetime(Func<TValue, TValue> clone)
        {
            Cache = new MemoryCacheService<short, TValue>(clone, scheduleCleanup: false);
        }

        internal Operation Enter()
        {
            Monitor.Enter(SyncRoot);
            if (_disposed)
            {
                Monitor.Exit(SyncRoot);
                throw new ObjectDisposedException(nameof(DefinitionCacheLifetime<TValue>));
            }

            return new Operation(SyncRoot);
        }

        public void Dispose()
        {
            lock (SyncRoot)
            {
                if (_disposed) return;
                _disposed = true;
                Cache.Clear();
            }
        }

        // Internal, used only by a synchronous using declaration; no copies or awaits.
        internal readonly struct Operation : IDisposable
        {
            private readonly object _gate;
            internal Operation(object gate) => _gate = gate;
            public void Dispose() => Monitor.Exit(_gate);
        }
    }
}
