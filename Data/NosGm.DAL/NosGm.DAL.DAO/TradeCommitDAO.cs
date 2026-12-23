using NosGm.Core;
using NosGm.DAL.EF.Helpers;
using NosGm.Data;
using NosGm.Mapper.Mappers;
using System;
using System.Data;
using System.Collections.Generic;
using System.Data.SqlClient;
using System.Linq;
using EfItemInstance = NosGm.DAL.EF.ItemInstance;

namespace NosGm.DAL.DAO
{
    /// <summary>
    /// Persists the two characters and every affected item in one serializable SQL
    /// transaction. A completed OperationId is immutable and makes retries harmless.
    /// </summary>
    public sealed class TradeCommitDAO
    {
        public TradeCommitResult Commit(TradeCommitDTO request)
        {
            if (request == null || request.OperationId == Guid.Empty ||
                request.FirstCharacterId <= 0 || request.SecondCharacterId <= 0 ||
                request.FirstCharacterId == request.SecondCharacterId)
            {
                return TradeCommitResult.Error;
            }

            try
            {
                using (var context = DataAccessHelper.CreateContext())
                {
                    if (!HasSchema(context))
                    {
                        return TradeCommitResult.MissingSchema;
                    }

                    using (var transaction = context.Database.BeginTransaction(IsolationLevel.Serializable))
                    {
                        return TradeTransaction.Run(() =>
                        {
                            var lockResult = AcquireOperationLock(context, request.OperationId);
                            if (lockResult < 0)
                            {
                                return TradeCommitResult.Error;
                            }

                            if (IsCompleted(context, request.OperationId))
                            {
                                return TradeCommitResult.AlreadyCommitted;
                            }

                            var participants = new[] {
                                new { Id = request.FirstCharacterId, Epoch = request.FirstSessionEpoch },
                                new { Id = request.SecondCharacterId, Epoch = request.SecondSessionEpoch }
                            };
                            // Discover accounts without holding shared character
                            // locks while waiting for another account's update lock.
                            var accounts = participants.ToDictionary(p => p.Id, p =>
                                context.Database.SqlQuery<long>(
                                    "SELECT AccountId FROM dbo.[Character] WITH (READCOMMITTEDLOCK,FORCESEEK) WHERE CharacterId=@id",
                                    new SqlParameter("@id", p.Id)).SingleOrDefault());
                            if (accounts.Values.Any(id => id <= 0)) return TradeCommitResult.Conflict;
                            foreach (long account in accounts.Values.Distinct().OrderBy(id => id))
                                if (!context.Database.SqlQuery<long>(
                                    "SELECT AccountId FROM dbo.Account WITH (UPDLOCK,HOLDLOCK,ROWLOCK,FORCESEEK) WHERE AccountId=@id",
                                    new SqlParameter("@id", account)).Any()) return TradeCommitResult.Conflict;

                            // Serialize overlapping character pairs in a deterministic order,
                            // including saves that use the same SQL update locks.
                            foreach (long id in new[] { request.FirstCharacterId, request.SecondCharacterId }.OrderBy(id => id))
                            {
                                if (!context.Database.SqlQuery<long>(
                                    "SELECT CharacterId FROM dbo.[Character] WITH (UPDLOCK,HOLDLOCK,ROWLOCK,FORCESEEK) WHERE CharacterId=@id",
                                    new SqlParameter("@id", id)).Any())
                                    return TradeCommitResult.Conflict;
                            }

                            foreach (var participant in participants.OrderBy(p => p.Id))
                                if (!CharacterDAO.IsEconomySessionCurrent(context, participant.Id, participant.Epoch))
                                    return TradeCommitResult.Conflict;

                            var firstCharacter = context.Character.FirstOrDefault(c => c.CharacterId == request.FirstCharacterId);
                            var secondCharacter = context.Character.FirstOrDefault(c => c.CharacterId == request.SecondCharacterId);
                            if (firstCharacter == null || secondCharacter == null ||
                                firstCharacter.AccountId != accounts[request.FirstCharacterId] ||
                                secondCharacter.AccountId != accounts[request.SecondCharacterId] ||
                                firstCharacter.Gold != request.FirstGoldBefore ||
                                secondCharacter.Gold != request.SecondGoldBefore ||
                                firstCharacter.GoldBank != request.FirstGoldBankBefore ||
                                secondCharacter.GoldBank != request.SecondGoldBankBefore ||
                                (request.FirstSessionEpoch > 0 && !request.FirstWalletRevisionBefore.HasValue) ||
                                (request.SecondSessionEpoch > 0 && !request.SecondWalletRevisionBefore.HasValue) ||
                                (request.FirstWalletRevisionBefore.HasValue && request.FirstWalletRevisionBefore != firstCharacter.EconomyWalletRevision) ||
                                (request.SecondWalletRevisionBefore.HasValue && request.SecondWalletRevisionBefore != secondCharacter.EconomyWalletRevision) ||
                                !ValidBalances(request))
                            {
                                return TradeCommitResult.Conflict;
                            }

                            if (!ValidRows(request.BeforeItems, request) || !ValidRows(request.AfterItems, request))
                                return TradeCommitResult.Conflict;

                            var beforeById = request.BeforeItems.ToDictionary(item => item.Id);
                            var afterById = request.AfterItems.ToDictionary(item => item.Id);

                            // Validate the complete affected set before changing anything.
                            foreach (var before in beforeById.Values)
                            {
                                var entity = context.ItemInstance.FirstOrDefault(item => item.Id == before.Id);
                                long epoch = before.CharacterId == request.FirstCharacterId
                                    ? request.FirstSessionEpoch : request.SecondSessionEpoch;
                                if ((epoch > 0 && !ItemInstanceMapper.HasBaseline(before)) || !SameState(entity, before))
                                    return TradeCommitResult.Conflict;
                            }
                            foreach (var after in afterById.Values)
                            {
                                ItemInstanceDTO before;
                                if (beforeById.TryGetValue(after.Id, out before))
                                {
                                    if (before.ItemVNum != after.ItemVNum ||
                                        before.EquipmentSerialId != after.EquipmentSerialId)
                                        return TradeCommitResult.Conflict;
                                }
                                else if (context.ItemInstance.Any(item => item.Id == after.Id))
                                    return TradeCommitResult.Conflict;
                            }

                            var beforeAmounts = beforeById.Values.GroupBy(item => item.ItemVNum)
                                .ToDictionary(group => group.Key, group => group.Sum(item => (long)item.Amount));
                            var afterAmounts = afterById.Values.GroupBy(item => item.ItemVNum)
                                .ToDictionary(group => group.Key, group => group.Sum(item => (long)item.Amount));
                            if (beforeAmounts.Count != afterAmounts.Count ||
                                beforeAmounts.Any(pair => !afterAmounts.ContainsKey(pair.Key) || afterAmounts[pair.Key] != pair.Value))
                                return TradeCommitResult.Conflict;

                            // A new destination may not overwrite an unaffected occupied slot.
                            var affectedIds = beforeById.Keys.ToList();
                            var occupied = new HashSet<string>(context.ItemInstance
                                .Where(item => (item.CharacterId == request.FirstCharacterId ||
                                    item.CharacterId == request.SecondCharacterId) && !affectedIds.Contains(item.Id))
                                .Select(item => new { item.CharacterId, item.Type, item.Slot }).ToList()
                                .Select(item => SlotKey(item.CharacterId, (int)item.Type, item.Slot)));
                            foreach (var after in afterById.Values)
                                if (!occupied.Add(SlotKey(after.CharacterId, (int)after.Type, after.Slot)))
                                    return TradeCommitResult.Conflict;

                            foreach (var removedId in beforeById.Keys.Except(afterById.Keys).ToList())
                            {
                                var entity = context.ItemInstance.FirstOrDefault(item => item.Id == removedId);
                                if (entity != null)
                                {
                                    context.ItemInstance.Remove(entity);
                                }
                            }

                            foreach (var after in afterById.Values)
                            {
                                var entity = context.ItemInstance.FirstOrDefault(item => item.Id == after.Id);
                                if (entity == null)
                                {
                                    entity = new EfItemInstance();
                                    context.ItemInstance.Add(entity);
                                }
                                else if (!beforeById.ContainsKey(after.Id) &&
                                         entity.CharacterId != request.FirstCharacterId &&
                                         entity.CharacterId != request.SecondCharacterId)
                                {
                                    return TradeCommitResult.Conflict;
                                }

                                ItemInstanceMapper.ToItemInstance(after, entity);
                                if (!entity.EquipmentSerialId.HasValue || entity.EquipmentSerialId == Guid.Empty)
                                {
                                    entity.EquipmentSerialId = Guid.NewGuid();
                                    after.EquipmentSerialId = entity.EquipmentSerialId.Value;
                                }
                            }

                            firstCharacter.Gold = request.FirstGoldAfter;
                            firstCharacter.GoldBank = request.FirstGoldBankAfter;
                            secondCharacter.Gold = request.SecondGoldAfter;
                            secondCharacter.GoldBank = request.SecondGoldBankAfter;

                            context.SaveChanges();
                            InsertOperation(context, request);
                            context.Entry(firstCharacter).Reload();
                            context.Entry(secondCharacter).Reload();
                            request.FirstWalletRevisionAfter = firstCharacter.EconomyWalletRevision;
                            request.SecondWalletRevisionAfter = secondCharacter.EconomyWalletRevision;
                            foreach (var after in afterById.Values)
                            {
                                var persisted = context.ItemInstance.First(item => item.Id == after.Id);
                                context.Entry(persisted).Reload();
                                after.PersistedVersion = ItemInstanceMapper.CaptureVersion(persisted);
                            }
                            return TradeCommitResult.Success;
                        }, transaction.Commit, transaction.Rollback);
                    }
                }
            }
            catch (SqlException exception) when (exception.Number == 208)
            {
                Logger.Error("TradeOperation table is missing. Run the trade migration before enabling atomic trades.", exception);
                return TradeCommitResult.MissingSchema;
            }
            catch (SqlException exception) when (exception.Number == 2601 || exception.Number == 2627)
            {
                // A unique constraint on another table is not proof of a completed trade.
                Logger.Error("Trade unique constraint conflict.", exception);
                return TradeCommitResult.Conflict;
            }
            catch (Exception exception)
            {
                Logger.Error($"Atomic trade commit failed for operation {request.OperationId}.", exception);
                return TradeCommitResult.Error;
            }
        }

        private static bool ValidBalances(TradeCommitDTO request)
        {
            return request.FirstGoldBefore >= 0 && request.SecondGoldBefore >= 0 &&
                request.FirstGoldBankBefore >= 0 && request.SecondGoldBankBefore >= 0 &&
                request.FirstGoldAfter >= 0 && request.SecondGoldAfter >= 0 &&
                request.FirstGoldBankAfter >= 0 && request.SecondGoldBankAfter >= 0 &&
                (decimal)request.FirstGoldBefore + request.SecondGoldBefore ==
                    (decimal)request.FirstGoldAfter + request.SecondGoldAfter &&
                (decimal)request.FirstGoldBankBefore + request.SecondGoldBankBefore ==
                    (decimal)request.FirstGoldBankAfter + request.SecondGoldBankAfter;
        }

        private static bool ValidRows(List<ItemInstanceDTO> rows, TradeCommitDTO request)
        {
            return rows != null && rows.All(item => item != null && item.Id != Guid.Empty &&
                item.ItemVNum > 0 && item.Amount > 0 && item.Slot >= 0 &&
                (item.CharacterId == request.FirstCharacterId || item.CharacterId == request.SecondCharacterId)) &&
                rows.Select(item => item.Id).Distinct().Count() == rows.Count;
        }

        private static bool SameState(EfItemInstance entity, ItemInstanceDTO before)
        {
            return entity != null &&
                (!ItemInstanceMapper.HasBaseline(before) || before.PersistedVersion == ItemInstanceMapper.CaptureVersion(entity)) &&
                entity.CharacterId == before.CharacterId &&
                entity.ItemVNum == before.ItemVNum && entity.Amount == before.Amount &&
                entity.Type == before.Type && entity.Slot == before.Slot &&
                (entity.EquipmentSerialId ?? Guid.Empty) == before.EquipmentSerialId;
        }

        private static string SlotKey(long owner, int type, short slot)
        {
            return owner + ":" + type + ":" + slot;
        }

        private static int AcquireOperationLock(NosGm.DAL.EF.NosGmContext context, Guid operationId)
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
                new SqlParameter("@Resource", "NosGM.Trade." + operationId.ToString("N"))).Single();
        }

        private static bool HasSchema(NosGm.DAL.EF.NosGmContext context)
        {
            const string sql = "SELECT CASE WHEN OBJECT_ID(N'dbo.TradeOperation', N'U') IS NULL THEN 0 ELSE 1 END;";
            return context.Database.SqlQuery<int>(sql).Single() == 1;
        }

        private static bool IsCompleted(NosGm.DAL.EF.NosGmContext context, Guid operationId)
        {
            const string sql = "SELECT COUNT(1) FROM dbo.TradeOperation WITH (UPDLOCK, HOLDLOCK) WHERE OperationId = @OperationId;";
            return context.Database.SqlQuery<int>(sql,
                new SqlParameter("@OperationId", operationId)).Single() > 0;
        }

        private static void InsertOperation(NosGm.DAL.EF.NosGmContext context, TradeCommitDTO request)
        {
            const string sql = @"
INSERT INTO dbo.TradeOperation
(OperationId, FirstCharacterId, SecondCharacterId,
 FirstGoldBefore, FirstGoldAfter, FirstGoldBankBefore, FirstGoldBankAfter,
 SecondGoldBefore, SecondGoldAfter, SecondGoldBankBefore, SecondGoldBankAfter,
 AffectedItemCount, CompletedAtUtc)
VALUES
(@OperationId, @FirstCharacterId, @SecondCharacterId,
 @FirstGoldBefore, @FirstGoldAfter, @FirstGoldBankBefore, @FirstGoldBankAfter,
 @SecondGoldBefore, @SecondGoldAfter, @SecondGoldBankBefore, @SecondGoldBankAfter,
 @AffectedItemCount, @CompletedAtUtc);";

            context.Database.ExecuteSqlCommand(sql,
                new SqlParameter("@OperationId", request.OperationId),
                new SqlParameter("@FirstCharacterId", request.FirstCharacterId),
                new SqlParameter("@SecondCharacterId", request.SecondCharacterId),
                new SqlParameter("@FirstGoldBefore", request.FirstGoldBefore),
                new SqlParameter("@FirstGoldAfter", request.FirstGoldAfter),
                new SqlParameter("@FirstGoldBankBefore", request.FirstGoldBankBefore),
                new SqlParameter("@FirstGoldBankAfter", request.FirstGoldBankAfter),
                new SqlParameter("@SecondGoldBefore", request.SecondGoldBefore),
                new SqlParameter("@SecondGoldAfter", request.SecondGoldAfter),
                new SqlParameter("@SecondGoldBankBefore", request.SecondGoldBankBefore),
                new SqlParameter("@SecondGoldBankAfter", request.SecondGoldBankAfter),
                new SqlParameter("@AffectedItemCount", request.BeforeItems.Select(i => i.Id)
                    .Union(request.AfterItems.Select(i => i.Id)).Distinct().Count()),
                new SqlParameter("@CompletedAtUtc", DateTime.UtcNow));
        }
    }
}
