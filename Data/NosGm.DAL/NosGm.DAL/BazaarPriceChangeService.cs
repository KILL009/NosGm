using NosGm.DAL.DAO;
using NosGm.Data;
using System;

namespace NosGm.DAL
{
    public sealed class BazaarPriceChangeService
    {
#if !NET11_0_OR_GREATER
        private static readonly Lazy<BazaarPriceChangeService> LazyInstance =
            new Lazy<BazaarPriceChangeService>(() => new BazaarPriceChangeService(new BazaarPriceChangeDAO()));
#endif

        private readonly BazaarPriceChangeDAO _dao;

        internal BazaarPriceChangeService(BazaarPriceChangeDAO dao)
        {
            _dao = dao ?? throw new ArgumentNullException(nameof(dao));
        }

#if !NET11_0_OR_GREATER
        public static BazaarPriceChangeService Instance => LazyInstance.Value;
#endif

        public BazaarPriceChangeResult Commit(BazaarPriceChangeDTO request) => _dao.Commit(request);
    }
}
