using System;
using System.Threading;
using NosGm.DAL.EF;

namespace NosGm.DAL.DAO
{
    /// <summary>
    /// Fixed-catalog staff persistence for already-authorized service callers.
    /// Not an authorization decision, global DAO factory, or live GM command endpoint.
    /// </summary>
    public sealed class StaffDaoScope : IDisposable
    {
        private readonly Func<NosGmContext> _createContext;
        private int _disposed;

        public GmCaseDAO Cases { get; }
        public GmSanctionDAO Sanctions { get; }
        public ItemTraceDAO ItemTrace { get; }
        public GmCommandAuditDAO CommandAudit { get; }
        public StaffPermissionDAO Permissions { get; }

        public StaffDaoScope(Func<NosGmContext> createContext)
        {
            _createContext = createContext ?? throw new ArgumentNullException(nameof(createContext));
            Cases = new GmCaseDAO(CreateContext);
            Sanctions = new GmSanctionDAO(CreateContext);
            ItemTrace = new ItemTraceDAO(CreateContext);
            CommandAudit = new GmCommandAuditDAO(CreateContext);
            Permissions = new StaffPermissionDAO(CreateContext);
        }

        private NosGmContext CreateContext()
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            return _createContext();
        }

        public void Dispose() => Interlocked.Exchange(ref _disposed, 1);
    }
}
