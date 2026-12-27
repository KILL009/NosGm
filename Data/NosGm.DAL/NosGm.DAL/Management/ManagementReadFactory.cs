using System;
using System.Data.Common;
using NosGm.DAL.DAO;
using NosGm.Data.Management;

namespace NosGm.DAL.Management
{
    // Register a single factory per trusted host, supplying distinct least-privilege
    // connections. Create a new service per immutable authenticated request context.
    public sealed class ManagementReadFactory
    {
        private readonly ManagementReadDAO _store;
        private readonly ManagementReadAuditDAO _audit;
        private readonly ManagementReadConcurrencyGate _gate;

        public ManagementReadFactory(Func<DbConnection> readConnectionFactory,
            Func<DbConnection> auditConnectionFactory, ManagementReadConcurrencyGate gate)
        {
            _store = new ManagementReadDAO(readConnectionFactory);
            _audit = new ManagementReadAuditDAO(auditConnectionFactory);
            _gate = gate ?? throw new ArgumentNullException(nameof(gate));
        }

        public ManagementReadService Create(IManagementActorContext authenticatedActor) =>
            new ManagementReadService(authenticatedActor, _store, _audit, _gate);
    }
}
