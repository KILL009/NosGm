using NosGm.Core;
using NosGm.DAL.EF;
#if !NET11_0_OR_GREATER
using NosGm.DAL.EF.Helpers;
#endif
using NosGm.Data;
using NosGm.Domain;
using System;
using System.Data;
#if NET11_0_OR_GREATER
using Microsoft.Data.SqlClient;
#else
using System.Data.SqlClient;
#endif
using System.Linq;

namespace NosGm.DAL.DAO
{
    /// <summary>
    /// Changes a bazaar publication price under the same SQL lock used by purchases
    /// and recollection, preventing stale price updates from racing with either path.
    /// </summary>
    public sealed class BazaarPriceChangeDAO
    {
#if NET11_0_OR_GREATER
        private readonly Func<NosGmContext> _createContext;

        public BazaarPriceChangeDAO(Func<NosGmContext> createContext)
        {
            _createContext = createContext ?? throw new ArgumentNullException(nameof(createContext));
        }

        private NosGmContext CreateContext() => _createContext();
#else
        private static NosGm.DAL.EF.NosGmContext CreateContext() => DataAccessHelper.CreateContext();
#endif

        private const long MaximumStandardUnitPrice = 1000000;
        private const long MaximumListingValue = 1000000000;

        public BazaarPriceChangeResult Commit(BazaarPriceChangeDTO request)
        {
            if (!IsRequestValid(request))
            {
                return BazaarPriceChangeResult.Error;
            }

            try
            {
                using (var context = CreateContext())
                {
                    if (!HasSchema(context))
                    {
                        return BazaarPriceChangeResult.MissingSchema;
                    }

                    using (var transaction = context.Database.BeginTransaction(IsolationLevel.Serializable))
                    {
                        if (AcquireLock(context, "NosGM.Bazaar.Seller." + request.SellerCharacterId) < 0 ||
                            AcquireLock(context, "NosGM.Bazaar.Item." + request.BazaarItemId) < 0)
                        {
                            transaction.Rollback();
                            return BazaarPriceChangeResult.Error;
                        }

#if NET11_0_OR_GREATER
                        var replay = ReadReplay(context, request);
                        if (replay != null)
                        {
                            if (replay.Matches != 1) return BazaarPriceChangeResult.StateChanged;
                            transaction.Commit();
                            return BazaarPriceChangeResult.AlreadyCommitted;
                        }
#else
                        if (IsCompleted(context, request.OperationId))
                        {
                            transaction.Commit();
                            return BazaarPriceChangeResult.AlreadyCommitted;
                        }
#endif

                        BazaarItem listing = context.BazaarItem
                            .FirstOrDefault(item => item.BazaarItemId == request.BazaarItemId);
                        Character seller = context.Character
                            .FirstOrDefault(character => character.CharacterId == request.SellerCharacterId);

                        if (listing == null || seller == null ||
                            seller.AccountId != request.SellerAccountId ||
                            listing.SellerId != request.SellerCharacterId ||
                            listing.ItemInstanceId != request.BazaarItemInstanceId ||
                            listing.Price != request.ExpectedPrice ||
                            listing.DateStart.AddHours(listing.Duration) <= DateTime.Now)
                        {
                            transaction.Rollback();
                            return BazaarPriceChangeResult.StateChanged;
                        }

                        ItemInstance bazaarItem = context.ItemInstance
                            .FirstOrDefault(item => item.Id == listing.ItemInstanceId);
                        if (bazaarItem == null ||
                            bazaarItem.CharacterId != request.SellerCharacterId ||
                            bazaarItem.Type != InventoryType.Bazaar ||
                            bazaarItem.ItemVNum != request.ItemVNum ||
                            bazaarItem.Amount != request.Amount ||
                            listing.Amount != bazaarItem.Amount)
                        {
                            transaction.Rollback();
                            return BazaarPriceChangeResult.StateChanged;
                        }

                        if (!IsPriceValid(request.NewPrice, request.Amount, listing.MedalUsed, request.MaximumGold))
                        {
                            transaction.Rollback();
                            return BazaarPriceChangeResult.InvalidPrice;
                        }

                        listing.Price = request.NewPrice;
                        context.SaveChanges();
                        InsertOperation(context, request);
                        transaction.Commit();
                        return BazaarPriceChangeResult.Success;
                    }
                }
            }
            catch (SqlException exception) when (exception.Number == 208)
            {
                Logger.Error("BazaarPriceChangeOperation table is missing. Run the bazaar price migration.", exception);
                return BazaarPriceChangeResult.MissingSchema;
            }
            catch (SqlException exception) when (exception.Number == 2601 || exception.Number == 2627)
            {
#if NET11_0_OR_GREATER
                return BazaarPriceChangeResult.StateChanged;
#else
                return BazaarPriceChangeResult.AlreadyCommitted;
#endif
            }
            catch (Exception exception)
            {
                Logger.Error($"Atomic bazaar price change failed for operation {request.OperationId}.", exception);
                return BazaarPriceChangeResult.Error;
            }
        }

        private static bool IsRequestValid(BazaarPriceChangeDTO request)
        {
            return request != null &&
                   request.OperationId != Guid.Empty &&
                   request.BazaarItemId > 0 &&
                   request.SellerAccountId > 0 &&
                   request.SellerCharacterId > 0 &&
                   request.BazaarItemInstanceId != Guid.Empty &&
                   request.ItemVNum > 0 &&
                   request.Amount > 0 &&
                   request.ExpectedPrice > 0 &&
                   request.NewPrice > 0 &&
                   request.MaximumGold > 0;
        }

        private static bool IsPriceValid(long price, short amount, bool medalUsed, long maximumGold)
        {
            long total;
            try
            {
                total = checked(price * amount);
            }
            catch (OverflowException)
            {
                return false;
            }

            long unitLimit = medalUsed ? maximumGold : MaximumStandardUnitPrice;
            long totalLimit = Math.Min(MaximumListingValue, maximumGold);
            return price > 0 &&
                   price < unitLimit &&
                   total > 0 &&
                   total <= totalLimit;
        }

        private static int AcquireLock(NosGmContext context, string resource)
        {
            const string sql = @"
DECLARE @Result int;
EXEC @Result = sys.sp_getapplock
    @Resource = @Resource,
    @LockMode = 'Exclusive',
    @LockOwner = 'Transaction',
    @LockTimeout = 10000;
SELECT @Result;";

            return context.Database.SqlQuery<int>(sql,
                new SqlParameter("@Resource", resource)).Single();
        }

        private static bool HasSchema(NosGmContext context)
        {
            const string sql =
                "SELECT CASE WHEN OBJECT_ID(N'dbo.BazaarPriceChangeOperation', N'U') IS NULL THEN 0 ELSE 1 END;";
            return context.Database.SqlQuery<int>(sql).Single() == 1;
        }

#if NET11_0_OR_GREATER
        private sealed class OperationReplay
        {
            public OperationReplay() { }
            public int Matches { get; set; }

        }

        private static OperationReplay ReadReplay(NosGmContext context, BazaarPriceChangeDTO request)
        {
            const string sql = @"SELECT CASE WHEN BazaarItemId=@v0 AND SellerAccountId=@v1 AND SellerCharacterId=@v2 AND 
                BazaarItemInstanceId=@v3 AND ItemVNum=@v4 AND Amount=@v5 AND 
                OldUnitPrice=@v6 AND NewUnitPrice=@v7
                THEN 1 ELSE 0 END AS Matches
                FROM dbo.BazaarPriceChangeOperation WITH (UPDLOCK,HOLDLOCK) WHERE OperationId=@Operation;";
            return context.Database.SqlQuery<OperationReplay>(sql,
                new SqlParameter("@Operation", request.OperationId),
                new SqlParameter("@v0", request.BazaarItemId),
                new SqlParameter("@v1", request.SellerAccountId),
                new SqlParameter("@v2", request.SellerCharacterId),
                new SqlParameter("@v3", request.BazaarItemInstanceId),
                new SqlParameter("@v4", request.ItemVNum),
                new SqlParameter("@v5", request.Amount),
                new SqlParameter("@v6", request.ExpectedPrice),
                new SqlParameter("@v7", request.NewPrice)).SingleOrDefault();
        }
#else
        private static bool IsCompleted(NosGmContext context, Guid operationId)
        {
            const string sql = @"SELECT COUNT(1)
FROM dbo.BazaarPriceChangeOperation WITH (UPDLOCK, HOLDLOCK)
WHERE OperationId = @OperationId;";

            return context.Database.SqlQuery<int>(sql,
                new SqlParameter("@OperationId", operationId)).Single() > 0;
        }

#endif

        private static void InsertOperation(NosGmContext context, BazaarPriceChangeDTO request)
        {
            const string sql = @"
INSERT INTO dbo.BazaarPriceChangeOperation
(OperationId, BazaarItemId, SellerAccountId, SellerCharacterId, BazaarItemInstanceId,
 ItemVNum, Amount, OldUnitPrice, NewUnitPrice, CompletedAtUtc)
VALUES
(@OperationId, @BazaarItemId, @SellerAccountId, @SellerCharacterId, @BazaarItemInstanceId,
 @ItemVNum, @Amount, @OldUnitPrice, @NewUnitPrice, @CompletedAtUtc);";

            context.Database.ExecuteSqlCommand(sql,
                new SqlParameter("@OperationId", request.OperationId),
                new SqlParameter("@BazaarItemId", request.BazaarItemId),
                new SqlParameter("@SellerAccountId", request.SellerAccountId),
                new SqlParameter("@SellerCharacterId", request.SellerCharacterId),
                new SqlParameter("@BazaarItemInstanceId", request.BazaarItemInstanceId),
                new SqlParameter("@ItemVNum", request.ItemVNum),
                new SqlParameter("@Amount", request.Amount),
                new SqlParameter("@OldUnitPrice", request.ExpectedPrice),
                new SqlParameter("@NewUnitPrice", request.NewPrice),
                new SqlParameter("@CompletedAtUtc", DateTime.UtcNow));
        }
    }
}
