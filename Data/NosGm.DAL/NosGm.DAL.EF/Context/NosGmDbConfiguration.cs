using NosGm.DAL.EF.Interceptors;
using System.Data.Entity;
#if NET11_0_OR_GREATER
using System.Data.Entity.SqlServer;
#endif

namespace NosGm.DAL.EF
{
#if NET11_0_OR_GREATER
    public class NosGmDbConfiguration : MicrosoftSqlDbConfiguration
#else
    public class NosGmDbConfiguration : DbConfiguration
#endif
    {
        public NosGmDbConfiguration()
        {
            AddInterceptor(new SlowQueryInterceptor());
        }
    }
}
