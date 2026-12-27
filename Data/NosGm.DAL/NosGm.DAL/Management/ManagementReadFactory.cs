using System;
using System.Data.Common;
using NosGm.DAL.DAO;
using NosGm.Data.Management;

namespace NosGm.DAL.Management
{
    public static class ManagementReadFactory
    {
        // Both providers are supplied exclusively by trusted server composition.
        public static ManagementReadService Create(IManagementActorContext authenticatedActor,
            Func<DbConnection> sqlServerConnectionFactory) =>
            new ManagementReadService(authenticatedActor, new ManagementReadDAO(sqlServerConnectionFactory));
    }
}
