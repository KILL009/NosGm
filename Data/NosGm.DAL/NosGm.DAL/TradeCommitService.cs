using NosGm.DAL.DAO;
using NosGm.Data;
using System;

namespace NosGm.DAL
{
    public sealed class TradeCommitService
    {
#if !NET11_0_OR_GREATER
        private static readonly Lazy<TradeCommitService> LazyInstance =
            new Lazy<TradeCommitService>(() => new TradeCommitService(new TradeCommitDAO()));
#endif

        private readonly TradeCommitDAO _dao;

        internal TradeCommitService(TradeCommitDAO dao)
        {
            _dao = dao ?? throw new ArgumentNullException(nameof(dao));
        }

#if !NET11_0_OR_GREATER
        public static TradeCommitService Instance => LazyInstance.Value;
#endif

        public TradeCommitResult Commit(TradeCommitDTO request) => _dao.Commit(request);
    }
}
