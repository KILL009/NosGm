using NosGm.DAL.DAO;
using NosGm.Data;
using System;

namespace NosGm.DAL
{
    public sealed class BazaarPurchaseService
    {
#if !NET11_0_OR_GREATER
        private static readonly Lazy<BazaarPurchaseService> LazyInstance =
            new Lazy<BazaarPurchaseService>(() => new BazaarPurchaseService(new BazaarPurchaseDAO()));
#endif

        private readonly BazaarPurchaseDAO _dao;

        internal BazaarPurchaseService(BazaarPurchaseDAO dao)
        {
            _dao = dao ?? throw new ArgumentNullException(nameof(dao));
        }

#if !NET11_0_OR_GREATER
        public static BazaarPurchaseService Instance => LazyInstance.Value;
#endif

        public BazaarPurchaseResult Commit(BazaarPurchaseDTO request) => _dao.Commit(request);
    }
}
