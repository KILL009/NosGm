using NosGm.Core;
using NosGm.DAL.EF;
using NosGm.DAL.EF.Helpers;
using NosGm.Data;
using NosGm.Domain;
using NosGm.Mapper.Mappers;
using System;
using System.Collections.Generic;
using System.Data;
using System.Data.SqlClient;
using System.Linq;
using EfItemInstance = NosGm.DAL.EF.ItemInstance;

namespace NosGm.DAL.DAO
{
    /// <summary>
    /// Commits a bazaar listing from the server-side live inventory snapshot.
    /// The live snapshot is a request, not evidence of ownership or funds.
    /// Require durable before-state under the transaction; stale or unpersisted
    /// changes must be reconciled by an authoritative checkpoint before listing.
    /// </summary>
    public sealed class BazaarListingLiveStateDAO
    {
        private const int MaximumBazaarSlots = 9999;
        private const long MaximumStandardUnitPrice = 1000000;
        private const int StandardListingLimit = 20;
        private const int MedalListingLimit = 100;

        public BazaarListingResult Commit(BazaarListingDTO request)
        {
            if (!IsRequestValid(request))
            {
                return BazaarListingResult.Error;
            }

            try
            {
                using (var context = DataAccessHelper.CreateContext())
                {
                    if (!HasSchema(context))
                    {
                        return BazaarListingResult.MissingSchema;
                    }

                    using (var transaction = context.Database.BeginTransaction(IsolationLevel.Serializable))
                    {
                        if (AcquireLock(context, "NosGM.Bazaar.Seller." + request.SellerCharacterId) < 0 ||
                            AcquireLock(context, "NosGM.Item." + request.SourceBefore.Id) < 0)
                        {
                            transaction.Rollback();
                            return BazaarListingResult.Error;
                        }

                        long completedListingId = LoadCompletedListingId(context, request.OperationId);
                        if (completedListingId > 0)
                        {
                            request.Listing.BazaarItemId = completedListingId;
                            transaction.Commit();
                            return BazaarListingResult.AlreadyCommitted;
                        }

                        if (!context.Database.SqlQuery<long>(
                            "SELECT CharacterId FROM dbo.[Character] WITH (UPDLOCK,HOLDLOCK) WHERE CharacterId=@id",
                            new SqlParameter("@id", request.SellerCharacterId)).Any())
                        {
                            transaction.Rollback();
                            return BazaarListingResult.StateChanged;
                        }

                        if (!CharacterDAO.IsEconomySessionCurrent(context, request.SellerCharacterId, request.SellerSessionEpoch))
                            return BazaarListingResult.StateChanged;

                        Character seller = context.Character
                            .FirstOrDefault(character => character.CharacterId == request.SellerCharacterId);
                        Item itemDefinition = context.Item
                            .FirstOrDefault(item => item.VNum == request.SourceBefore.ItemVNum);

                        if (seller == null || itemDefinition == null ||
                            (request.SellerSessionEpoch > 0 && !request.SellerWalletRevisionBefore.HasValue) ||
                            (request.SellerWalletRevisionBefore.HasValue && request.SellerWalletRevisionBefore != seller.EconomyWalletRevision) ||
                            seller.AccountId != request.SellerAccountId ||
                            seller.Gold != request.GoldBefore)
                        {
                            transaction.Rollback();
                            return BazaarListingResult.StateChanged;
                        }

                        if (!IsTradableLiveSource(request.SourceBefore, itemDefinition))
                        {
                            transaction.Rollback();
                            return BazaarListingResult.InvalidItem;
                        }

                        if (!TryLoadDurableSource(context, request, out EfItemInstance source))
                        {
                            transaction.Rollback();
                            return BazaarListingResult.StateChanged;
                        }

                        // Normalization of non-equipment stack serials is a transport
                        // compatibility rule, not authorization to erase the durable serial.
                        if (request.SourceBefore.Type != InventoryType.Equipment)
                        {
                            Guid durableSerial = source.EquipmentSerialId ?? Guid.Empty;
                            request.SourceBefore.EquipmentSerialId = durableSerial;
                            if (request.SourceAfter != null)
                                request.SourceAfter.EquipmentSerialId = durableSerial;
                            else
                                request.BazaarItemAfter.EquipmentSerialId = durableSerial;
                        }

                        bool hasMedal = context.StaticBonus.Any(bonus =>
                            bonus.CharacterId == request.SellerCharacterId &&
                            bonus.DateEnd > DateTime.Now &&
                            (bonus.StaticBonusType == StaticBonusType.BazaarMedalGold ||
                             bonus.StaticBonusType == StaticBonusType.BazaarMedalSilver));

                        int listingLimit = hasMedal ? MedalListingLimit : StandardListingLimit;
                        if (context.BazaarItem.Count(listing => listing.SellerId == request.SellerCharacterId) >=
                            listingLimit)
                        {
                            transaction.Rollback();
                            return BazaarListingResult.ListingLimitReached;
                        }

                        BazaarListingResult priceResult = ValidatePriceAndTax(request, hasMedal);
                        if (priceResult != BazaarListingResult.Success)
                        {
                            transaction.Rollback();
                            return priceResult;
                        }

                        if (!ValidateInventoryPlan(request))
                        {
                            transaction.Rollback();
                            return BazaarListingResult.StateChanged;
                        }

                        short? bazaarSlot = FindFreeBazaarSlot(context, request.SellerCharacterId);
                        if (!bazaarSlot.HasValue)
                        {
                            transaction.Rollback();
                            return BazaarListingResult.ListingLimitReached;
                        }

                        request.BazaarItemAfter.CharacterId = request.SellerCharacterId;
                        request.BazaarItemAfter.Type = InventoryType.Bazaar;
                        request.BazaarItemAfter.Slot = bazaarSlot.Value;

                        bool fullTransfer = request.SourceAfter == null;
                        Guid sourceSerial = request.SourceBefore.EquipmentSerialId;

                        if (fullTransfer)
                        {
                            ItemInstanceMapper.ToItemInstance(request.BazaarItemAfter, source);
                        }
                        else
                        {
                            ItemInstanceMapper.ToItemInstance(request.SourceAfter, source);

                            if (context.ItemInstance.Any(item => item.Id == request.BazaarItemAfter.Id) ||
                                HasSerialConflict(
                                    context,
                                    request.BazaarItemAfter.Id,
                                    request.BazaarItemAfter.EquipmentSerialId))
                            {
                                transaction.Rollback();
                                return BazaarListingResult.StateChanged;
                            }

                            var bazaarEntity = new EfItemInstance();
                            ItemInstanceMapper.ToItemInstance(request.BazaarItemAfter, bazaarEntity);
                            context.ItemInstance.Add(bazaarEntity);
                            CloneEquipmentData(
                                context,
                                sourceSerial,
                                request.BazaarItemAfter.EquipmentSerialId);
                        }

                        request.Listing.AccountId = request.SellerAccountId;
                        request.Listing.SellerId = request.SellerCharacterId;
                        request.Listing.ItemInstanceId = request.BazaarItemAfter.Id;
                        request.Listing.Amount = request.BazaarItemAfter.Amount;
                        request.Listing.MedalUsed = hasMedal;
                        request.Listing.DateStart = DateTime.Now;

                        var listingEntity = new BazaarItem
                        {
                            AccountId = request.Listing.AccountId,
                            RegistrationIP = request.Listing.RegistrationIP,
                            CurrentIp = request.Listing.CurrentIp,
                            Amount = request.Listing.Amount,
                            DateStart = request.Listing.DateStart,
                            Duration = request.Listing.Duration,
                            IsPackage = request.Listing.IsPackage,
                            ItemInstanceId = request.Listing.ItemInstanceId,
                            MedalUsed = request.Listing.MedalUsed,
                            Price = request.Listing.Price,
                            SellerId = request.Listing.SellerId
                        };
                        context.BazaarItem.Add(listingEntity);

                        // The durable before-balance was checked while holding the SQL row lock.
                        seller.Gold = request.GoldAfter;
                        context.SaveChanges();

                        request.Listing.BazaarItemId = listingEntity.BazaarItemId;
                        InsertOperation(context, request, fullTransfer);
                        if (request.SourceAfter != null)
                        {
                            context.Entry(source).Reload();
                            request.SourceAfter.PersistedVersion = ItemInstanceMapper.CaptureVersion(source);
                        }
                        var persistedListing = context.ItemInstance.First(item => item.Id == request.BazaarItemAfter.Id);
                        context.Entry(persistedListing).Reload();
                        request.BazaarItemAfter.PersistedVersion = ItemInstanceMapper.CaptureVersion(persistedListing);
                        context.Entry(seller).Reload();
                        request.SellerWalletRevisionAfter = seller.EconomyWalletRevision;
                        transaction.Commit();
                        return BazaarListingResult.Success;
                    }
                }
            }
            catch (SqlException exception) when (exception.Number == 208)
            {
                Logger.Error("BazaarListingOperation table is missing. Run the bazaar listing migration.", exception);
                return BazaarListingResult.MissingSchema;
            }
            catch (SqlException exception) when (exception.Number == 2601 || exception.Number == 2627)
            {
                return ResolveDuplicateResult(request, exception);
            }
            catch (Exception exception)
            {
                Logger.Error($"Atomic bazaar listing failed for operation {request.OperationId}.", exception);
                return BazaarListingResult.Error;
            }
        }

        private static bool IsRequestValid(BazaarListingDTO request)
        {
            return request != null &&
                   request.OperationId != Guid.Empty &&
                   request.SellerAccountId > 0 &&
                   request.SellerCharacterId > 0 &&
                   request.MaximumGold > 0 &&
                   request.SourceBefore != null &&
                   request.SourceBefore.Id != Guid.Empty &&
                   request.SourceBefore.CharacterId == request.SellerCharacterId &&
                   request.SourceBefore.ItemVNum > 0 &&
                   request.SourceBefore.Amount > 0 &&
                   IsSupportedInventory(request.SourceBefore.Type) &&
                   request.BazaarItemAfter != null &&
                   request.BazaarItemAfter.Id != Guid.Empty &&
                   request.BazaarItemAfter.Amount > 0 &&
                   request.Listing != null &&
                   request.Listing.Price > 0 &&
                   IsSupportedDuration(request.Listing.Duration);
        }

        private static bool IsSupportedDuration(short duration) =>
            duration == 24 || duration == 168 || duration == 360 || duration == 720;

        private static bool IsSupportedInventory(InventoryType type) =>
            type == InventoryType.Equipment ||
            type == InventoryType.Main ||
            type == InventoryType.Etc;

        private static bool IsTradableLiveSource(ItemInstanceDTO source, Item itemDefinition)
        {
            if (!IsSupportedInventory(source.Type))
            {
                return false;
            }

            bool isBound = source.BoundCharacterId.HasValue &&
                           itemDefinition.ItemType != (byte)ItemType.Armor &&
                           itemDefinition.ItemType != (byte)ItemType.Weapon;

            return itemDefinition.IsSoldable &&
                   itemDefinition.IsTradable &&
                   !isBound &&
                   source.ItemDeleteTime == null &&
                   source.Amount > 0;
        }

        private static bool TryLoadDurableSource(
            NosGmContext context,
            BazaarListingDTO request,
            out EfItemInstance source)
        {
            ItemInstanceDTO live = request.SourceBefore;
            source = context.ItemInstance.FirstOrDefault(item => item.Id == live.Id);

            if (source == null ||
                (request.SellerSessionEpoch > 0 && !ItemInstanceMapper.HasBaseline(live)) ||
                (ItemInstanceMapper.HasBaseline(live) &&
                 live.PersistedVersion != ItemInstanceMapper.CaptureVersion(source)) ||
                context.BazaarItem.Any(listing => listing.ItemInstanceId == live.Id) ||
                source.CharacterId != request.SellerCharacterId ||
                source.ItemVNum != live.ItemVNum ||
                source.Type != live.Type ||
                source.Slot != live.Slot ||
                source.Amount != live.Amount ||
                source.BoundCharacterId != live.BoundCharacterId ||
                source.ItemDeleteTime != live.ItemDeleteTime)
                return false;

            Guid storedSerial = source.EquipmentSerialId ?? Guid.Empty;
            // The service deliberately normalizes legacy stack serials. Retain
            // that compatibility for Main/Etc; never ignore equipment identity.
            if (live.Type == InventoryType.Equipment &&
                (storedSerial == Guid.Empty || live.EquipmentSerialId != storedSerial ||
                 HasSerialConflict(context, live.Id, live.EquipmentSerialId)))
                return false;

            return true;
        }

        private static bool HasSerialConflict(
            NosGmContext context,
            Guid itemInstanceId,
            Guid equipmentSerialId)
        {
            return equipmentSerialId != Guid.Empty &&
                   context.ItemInstance.Any(item =>
                       item.Id != itemInstanceId &&
                       item.EquipmentSerialId == equipmentSerialId);
        }

        private static BazaarListingResult ValidatePriceAndTax(BazaarListingDTO request, bool hasMedal)
        {
            long totalPrice;
            try
            {
                totalPrice = checked(request.Listing.Price * request.BazaarItemAfter.Amount);
            }
            catch (OverflowException)
            {
                return BazaarListingResult.InvalidPrice;
            }

            long unitLimit = hasMedal ? request.MaximumGold : MaximumStandardUnitPrice;
            if (request.Listing.Price <= 0 ||
                request.Listing.Price >= unitLimit ||
                totalPrice <= 0 ||
                totalPrice >= request.MaximumGold)
            {
                return BazaarListingResult.InvalidPrice;
            }

            long standardTax = totalPrice > 100000 ? totalPrice / 200 : 500;
            long medalTax = totalPrice >= 4000
                ? Math.Min(10000, 60 + ((totalPrice - 4000) / 2000 * 30))
                : 50;
            long expectedTax = hasMedal ? medalTax : standardTax;

            if (request.GoldBefore < expectedTax)
            {
                return BazaarListingResult.NotEnoughGold;
            }

            request.Tax = expectedTax;
            request.GoldAfter = request.GoldBefore - expectedTax;
            return BazaarListingResult.Success;
        }

        private static bool ValidateInventoryPlan(BazaarListingDTO request)
        {
            ItemInstanceDTO before = request.SourceBefore;
            ItemInstanceDTO sourceAfter = request.SourceAfter;
            ItemInstanceDTO bazaarAfter = request.BazaarItemAfter;

            if (bazaarAfter.CharacterId != request.SellerCharacterId ||
                bazaarAfter.ItemVNum != before.ItemVNum ||
                bazaarAfter.Amount <= 0 ||
                bazaarAfter.Amount > before.Amount)
            {
                return false;
            }

            bool fullTransfer = bazaarAfter.Amount == before.Amount;
            if (before.Type == InventoryType.Equipment && !fullTransfer)
            {
                return false;
            }

            if (fullTransfer)
            {
                return sourceAfter == null &&
                       bazaarAfter.Id == before.Id &&
                       bazaarAfter.EquipmentSerialId == before.EquipmentSerialId;
            }

            return sourceAfter != null &&
                   sourceAfter.Id == before.Id &&
                   sourceAfter.CharacterId == before.CharacterId &&
                   sourceAfter.ItemVNum == before.ItemVNum &&
                   sourceAfter.Type == before.Type &&
                   sourceAfter.Slot == before.Slot &&
                   sourceAfter.EquipmentSerialId == before.EquipmentSerialId &&
                   sourceAfter.Amount == before.Amount - bazaarAfter.Amount &&
                   bazaarAfter.Id != before.Id &&
                   bazaarAfter.EquipmentSerialId != Guid.Empty &&
                   bazaarAfter.EquipmentSerialId != before.EquipmentSerialId;
        }

        private static short? FindFreeBazaarSlot(NosGmContext context, long sellerCharacterId)
        {
            var occupied = new HashSet<short>(context.ItemInstance
                .Where(item => item.CharacterId == sellerCharacterId && item.Type == InventoryType.Bazaar)
                .Select(item => item.Slot)
                .ToList());

            for (short slot = 0; slot < MaximumBazaarSlots; slot++)
            {
                if (!occupied.Contains(slot))
                {
                    return slot;
                }
            }

            return null;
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
                "SELECT CASE WHEN OBJECT_ID(N'dbo.BazaarListingOperation', N'U') IS NULL THEN 0 ELSE 1 END;";
            return context.Database.SqlQuery<int>(sql).Single() == 1;
        }

        private static long LoadCompletedListingId(NosGmContext context, Guid operationId)
        {
            const string sql = @"SELECT BazaarItemId
FROM dbo.BazaarListingOperation WITH (UPDLOCK, HOLDLOCK)
WHERE OperationId = @OperationId;";

            return context.Database.SqlQuery<long>(sql,
                new SqlParameter("@OperationId", operationId)).SingleOrDefault();
        }

        private static BazaarListingResult ResolveDuplicateResult(
            BazaarListingDTO request,
            SqlException exception)
        {
            try
            {
                using (var context = DataAccessHelper.CreateContext())
                {
                    if (HasSchema(context))
                    {
                        long listingId = LoadCompletedListingId(context, request.OperationId);
                        if (listingId > 0)
                        {
                            request.Listing.BazaarItemId = listingId;
                            return BazaarListingResult.AlreadyCommitted;
                        }
                    }
                }
            }
            catch (Exception lookupException)
            {
                Logger.Error(
                    $"Unable to verify duplicate bazaar listing operation {request.OperationId}.",
                    lookupException);
            }

            Logger.Error(
                $"Bazaar listing identity conflict for operation {request.OperationId}.",
                exception);
            return BazaarListingResult.StateChanged;
        }

        private static void InsertOperation(NosGmContext context, BazaarListingDTO request, bool fullTransfer)
        {
            const string sql = @"
INSERT INTO dbo.BazaarListingOperation
(OperationId, BazaarItemId, SellerAccountId, SellerCharacterId, SourceItemInstanceId,
 BazaarItemInstanceId, ItemVNum, AmountBefore, ListedAmount, AmountAfter,
 UnitPrice, Tax, GoldBefore, GoldAfter, FullTransfer, CompletedAtUtc)
VALUES
(@OperationId, @BazaarItemId, @SellerAccountId, @SellerCharacterId, @SourceItemInstanceId,
 @BazaarItemInstanceId, @ItemVNum, @AmountBefore, @ListedAmount, @AmountAfter,
 @UnitPrice, @Tax, @GoldBefore, @GoldAfter, @FullTransfer, @CompletedAtUtc);";

            context.Database.ExecuteSqlCommand(sql,
                new SqlParameter("@OperationId", request.OperationId),
                new SqlParameter("@BazaarItemId", request.Listing.BazaarItemId),
                new SqlParameter("@SellerAccountId", request.SellerAccountId),
                new SqlParameter("@SellerCharacterId", request.SellerCharacterId),
                new SqlParameter("@SourceItemInstanceId", request.SourceBefore.Id),
                new SqlParameter("@BazaarItemInstanceId", request.BazaarItemAfter.Id),
                new SqlParameter("@ItemVNum", request.SourceBefore.ItemVNum),
                new SqlParameter("@AmountBefore", request.SourceBefore.Amount),
                new SqlParameter("@ListedAmount", request.BazaarItemAfter.Amount),
                new SqlParameter("@AmountAfter",
                    request.SourceAfter == null ? 0 : request.SourceAfter.Amount),
                new SqlParameter("@UnitPrice", request.Listing.Price),
                new SqlParameter("@Tax", request.Tax),
                new SqlParameter("@GoldBefore", request.GoldBefore),
                new SqlParameter("@GoldAfter", request.GoldAfter),
                new SqlParameter("@FullTransfer", fullTransfer),
                new SqlParameter("@CompletedAtUtc", DateTime.UtcNow));
        }

        private static void CloneEquipmentData(NosGmContext context, Guid sourceSerial, Guid destinationSerial)
        {
            if (sourceSerial == Guid.Empty || destinationSerial == Guid.Empty || sourceSerial == destinationSerial)
            {
                return;
            }

            foreach (ShellEffect source in context.ShellEffect
                         .Where(effect => effect.EquipmentSerialId == sourceSerial).ToList())
            {
                context.ShellEffect.Add(new ShellEffect
                {
                    Effect = source.Effect,
                    EffectLevel = source.EffectLevel,
                    EquipmentSerialId = destinationSerial,
                    IsRune = source.IsRune,
                    Type = source.Type,
                    Upgrade = source.Upgrade,
                    Value = source.Value
                });
            }

            foreach (CellonOption source in context.CellonOption
                         .Where(option => option.EquipmentSerialId == sourceSerial).ToList())
            {
                context.CellonOption.Add(new CellonOption
                {
                    EquipmentSerialId = destinationSerial,
                    Level = source.Level,
                    Type = source.Type,
                    Value = source.Value
                });
            }

            foreach (RuneEffect source in context.RuneEffects
                         .Where(effect => effect.EquipmentSerialId == sourceSerial).ToList())
            {
                context.RuneEffects.Add(new RuneEffect
                {
                    EquipmentSerialId = destinationSerial,
                    Type = source.Type,
                    SubType = source.SubType,
                    FirstData = source.FirstData,
                    SecondData = source.SecondData,
                    ThirdData = source.ThirdData,
                    IsPower = source.IsPower
                });
            }

            foreach (FairyEnchantment source in context.FairyEnchantment
                         .Where(effect => effect.EquipmentSerialId == sourceSerial).ToList())
            {
                context.FairyEnchantment.Add(new FairyEnchantment
                {
                    EquipmentSerialId = destinationSerial,
                    Type = source.Type,
                    SubType = source.SubType,
                    FirstData = source.FirstData,
                    SecondData = source.SecondData,
                    ThirdData = source.ThirdData
                });
            }
        }
    }
}
