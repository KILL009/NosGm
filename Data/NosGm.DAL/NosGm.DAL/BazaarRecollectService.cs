using NosGm.DAL.DAO;
using NosGm.Data;
using System;

namespace NosGm.DAL
{
    public sealed class BazaarRecollectService
    {
#if !NET11_0_OR_GREATER
        private static readonly Lazy<BazaarRecollectService> LazyInstance =
            new Lazy<BazaarRecollectService>(() => new BazaarRecollectService(new BazaarRecollectDAO()));
#endif

        private readonly BazaarRecollectDAO _dao;

        internal BazaarRecollectService(BazaarRecollectDAO dao)
        {
            _dao = dao ?? throw new ArgumentNullException(nameof(dao));
        }

#if !NET11_0_OR_GREATER
        public static BazaarRecollectService Instance => LazyInstance.Value;
#endif

        public BazaarRecollectResult Commit(BazaarRecollectDTO request) => _dao.Commit(request);
    }
}
