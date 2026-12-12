using NosGm.Data;
using System;

namespace NosGm.DAL.DAO
{
    // The caller owns the serializable transaction and its disposal.
    // Exceptions still escape to the original DAO catch/disposal path.
    internal static class TradeTransaction
    {
        internal static TradeCommitResult Run(Func<TradeCommitResult> work, Action commit, Action rollback)
        {
            var result = work();
            if (result == TradeCommitResult.Success || result == TradeCommitResult.AlreadyCommitted)
                commit();
            else
                rollback();
            return result;
        }
    }
}
