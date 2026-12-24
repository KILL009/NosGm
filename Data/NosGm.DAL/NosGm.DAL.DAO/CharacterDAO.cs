using NosGm.Core;
using NosGm.Core.Threading;
using NosGm.DAL.EF;
using NosGm.DAL.EF.Helpers;
using NosGm.DAL.Interface;
using NosGm.Data;
using NosGm.Data.Enums;
using NosGm.Domain;
using NosGm.Mapper.Mappers;
using System;
using System.Collections.Generic;
using System.Data.Entity;
using System.Data;
using System.Data.SqlClient;
using System.Linq;
using System.Threading.Tasks;

namespace NosGm.DAL.DAO
{
    public class CharacterDAO : ICharacterDAO
    {
        #region Methods

        public DeleteResult DeleteByPrimaryKey(long accountId, byte characterSlot)
        {
            try
            {
                using (var context = DataAccessHelper.CreateContext())
                {
                    // actually a Character wont be deleted, it just will be disabled for future traces
                    var character = context.Character.SingleOrDefault(c =>
                        c.AccountId.Equals(accountId) && c.Slot.Equals(characterSlot) &&
                        c.State.Equals((byte)CharacterState.Active));

                    if (character != null)
                    {
                        character.State = (byte)CharacterState.Inactive;
                        character.Name = $"[DELETED]{character.Name}";
                        Logger.Info($"CharacterId {character.CharacterId} was deleted!");
                        context.SaveChanges();
                    }

                    return DeleteResult.Deleted;
                }
            }
            catch (Exception e)
            {
                Logger.Error(string.Format(Language.Instance.GetMessageFromKey("DELETE_CHARACTER_ERROR"), characterSlot, e.Message), e);
                return DeleteResult.Error;
            }
        }

        public bool CheckNameAlreadyExists(string name)
        {
            var context = DataAccessHelper.CreateContext();
            return context.Account.Any(x => x.Name == name);
        }

        /// <summary>
        ///     Returns first 30 occurences of highest Compliment
        /// </summary>
        /// <returns></returns>
        public List<CharacterDTO> GetTopCompliment()
        {
            using (var context = DataAccessHelper.CreateContext())
            {
                var result = new List<CharacterDTO>();
                foreach (var entity in context.Character.AsNoTracking()
                    .Where(c => c.State == (byte)CharacterState.Active && c.Account.Authority == AuthorityType.User &&
                                !c.Account.PenaltyLog.Any(l =>
                                    l.Penalty == PenaltyType.Banned && l.DateEnd > DateTime.Now))
                    .OrderByDescending(c => c.Compliment).Take(30))
                {
                    var dto = new CharacterDTO();
                    CharacterMapper.ToCharacterDTO(entity, dto);
                    result.Add(dto);
                }

                return result;
            }
        }

        /// <summary>
        ///     Returns first 30 occurences of highest Act4Points
        /// </summary>
        /// <returns></returns>
        public List<CharacterDTO> GetTopPoints()
        {
            using (var context = DataAccessHelper.CreateContext())
            {
                var result = new List<CharacterDTO>();
                foreach (var entity in context.Character.AsNoTracking()
                    .Where(c => c.State == (byte)CharacterState.Active && c.Account.Authority == AuthorityType.User &&
                                !c.Account.PenaltyLog.Any(l =>
                                    l.Penalty == PenaltyType.Banned && l.DateEnd > DateTime.Now))
                    .OrderByDescending(c => c.Act4Points).Take(30))
                {
                    var dto = new CharacterDTO();
                    CharacterMapper.ToCharacterDTO(entity, dto);
                    result.Add(dto);
                }

                return result;
            }
        }

        /// <summary>
        ///     Returns first 30 occurences of highest Reputation
        /// </summary>
        /// <returns></returns>
        public List<CharacterDTO> GetTopReputation()
        {
            using (var context = DataAccessHelper.CreateContext())
            {
                var result = new List<CharacterDTO>();
                foreach (var entity in context.Character.AsNoTracking()
                    .Where(c => c.State == (byte)CharacterState.Active && c.Account.Authority <= AuthorityType.GS &&
                                !c.Account.PenaltyLog.Any(l =>
                                    l.Penalty == PenaltyType.Banned && l.DateEnd > DateTime.Now))
                    .OrderByDescending(c => c.Reputation).Take(43))
                {
                    var dto = new CharacterDTO();
                    CharacterMapper.ToCharacterDTO(entity, dto);
                    result.Add(dto);
                }

                return result;
            }
        }

        /// <summary>
        ///     Returns first 30 occurences of highest Duel
        /// </summary>
        /// <returns></returns>
        public List<CharacterDTO> GetTopDuel()
        {
            using (var context = DataAccessHelper.CreateContext())
            {
                var result = new List<CharacterDTO>();
                foreach (var entity in context.Character.AsNoTracking()
                    .Where(c => c.State == (byte)CharacterState.Active && c.Account.Authority <= AuthorityType.GS &&
                                !c.Account.PenaltyLog.Any(l =>
                                    l.Penalty == PenaltyType.Banned && l.DateEnd > DateTime.Now))
                    .OrderByDescending(c => c.DuelWon).Take(43))
                {
                    var dto = new CharacterDTO();
                    CharacterMapper.ToCharacterDTO(entity, dto);
                    result.Add(dto);
                }

                return result;
            }
        }

        /// <summary>
        ///     Returns first 30 occurences of highest Monster's killed
        /// </summary>
        /// <returns></returns>
        public List<CharacterDTO> GetTopMonster()
        {
            using (var context = DataAccessHelper.CreateContext())
            {
                var result = new List<CharacterDTO>();
                foreach (var entity in context.Character.AsNoTracking()
                    .Where(c => c.State == (byte)CharacterState.Active && c.Account.Authority <= AuthorityType.GS &&
                                !c.Account.PenaltyLog.Any(l =>
                                    l.Penalty == PenaltyType.Banned && l.DateEnd > DateTime.Now))
                    .OrderByDescending(c => c.MonsterCount).Take(43))
                {
                    var dto = new CharacterDTO();
                    CharacterMapper.ToCharacterDTO(entity, dto);
                    result.Add(dto);
                }

                return result;
            }
        }

        public Task<SaveResult> InsertOrUpdate(CharacterDTO character)
        {
            return InsertOrUpdateAsync(character);
        }

        public IEnumerable<CharacterDTO> LoadAll()
        {
            using (var context = DataAccessHelper.CreateContext())
            {
                var result = new List<CharacterDTO>();
                foreach (var chara in context.Character.AsNoTracking())
                {
                    var dto = new CharacterDTO();
                    CharacterMapper.ToCharacterDTO(chara, dto);
                    result.Add(dto);
                }

                return result;
            }
        }

        public IEnumerable<CharacterDTO> LoadAllByAccount(long accountId)
        {
            using (var context = DataAccessHelper.CreateContext())
            {
                var result = new List<CharacterDTO>();
                foreach (var entity in context.Character.AsNoTracking().Where(c => c.AccountId.Equals(accountId))
                    .OrderByDescending(c => c.Slot))
                {
                    var dto = new CharacterDTO();
                    CharacterMapper.ToCharacterDTO(entity, dto);
                    result.Add(dto);
                }

                return result;
            }
        }

        public IEnumerable<CharacterDTO> LoadByAccount(long accountId)
        {
            using (var context = DataAccessHelper.CreateContext())
            {
                var result = new List<CharacterDTO>();
                foreach (var entity in context.Character.AsNoTracking()
                    .Where(c => c.AccountId.Equals(accountId) && c.State.Equals((byte)CharacterState.Active))
                    .OrderByDescending(c => c.Slot))
                {
                    var dto = new CharacterDTO();
                    CharacterMapper.ToCharacterDTO(entity, dto);
                    result.Add(dto);
                }

                return result;
            }
        }

        public CharacterDTO LoadById(long characterId)
        {
            try
            {
                using (var context = DataAccessHelper.CreateContext())
                {
                    var dto = new CharacterDTO();
                    if (CharacterMapper.ToCharacterDTO(
                        context.Character.AsNoTracking().FirstOrDefault(c => c.CharacterId.Equals(characterId)), dto)) return dto;

                    return null;
                }
            }
            catch (Exception e)
            {
                Logger.Error(e);
                return null;
            }
        }

        public CharacterDTO LoadByName(string name)
        {
            try
            {
                using (var context = DataAccessHelper.CreateContext())
                {
                    var dto = new CharacterDTO();
                    if (CharacterMapper.ToCharacterDTO(context.Character.AsNoTracking().SingleOrDefault(c => c.Name.Equals(name)), dto)
                    ) return dto;

                    return null;
                }
            }
            catch (Exception e)
            {
                Logger.Error(e);
            }

            return null;
        }

        public CharacterDTO LoadBySlot(long accountId, byte slot)
        {
            try
            {
                using (var context = DataAccessHelper.CreateContext())
                {
                    var dto = new CharacterDTO();
                    if (CharacterMapper.ToCharacterDTO(
                        context.Character.AsNoTracking().SingleOrDefault(c =>
                            c.AccountId.Equals(accountId) && c.Slot.Equals(slot) &&
                            c.State.Equals((byte)CharacterState.Active)), dto)) return dto;

                    return null;
                }
            }
            catch (Exception e)
            {
                Logger.Error($"There should be only 1 character per slot, AccountId: {accountId} Slot: {slot}", e);
                return null;
            }
        }

        private static CharacterDTO Insert(CharacterDTO character, NosGmContext context)
        {
            var entity = new Character();
            CharacterMapper.ToCharacter(character, entity);
            context.Character.Add(entity);
            context.SaveChanges();
            if (CharacterMapper.ToCharacterDTO(entity, character)) return character;
            return null;
        }

        private static CharacterDTO Update(Character entity, CharacterDTO character, NosGmContext context)
        {
            if (entity != null)
            {
                CharacterMapper.ToCharacter(character, entity);
                context.SaveChanges();
            }

            if (CharacterMapper.ToCharacterDTO(entity, character)) return character;

            return null;
        }

        public async Task<SaveResult> InsertOrUpdateAsync(CharacterDTO character)
        {
            if (character == null || character.Gold < 0 || character.GoldBank < 0)
                return SaveResult.Error;
            try
            {
                using (var context = DataAccessHelper.CreateContext())
                using (var transaction = context.Database.BeginTransaction(IsolationLevel.Serializable))
                {
                    long characterId = character.CharacterId;
                    if (characterId == 0)
                    {
                        var created = new Character();
                        if (!CharacterMapper.ToCharacter(character, created))
                            return SaveResult.Error;
                        context.Character.Add(created);
                        await context.SaveChangesAsync().ConfigureAwait(false);
                        transaction.Commit();
                        CharacterMapper.ToCharacterDTO(created, character);
                        return SaveResult.Inserted;
                    }

                    // Acquire account before character, matching checkpoints.
                    // A read-committed lookup only discovers the account;
                    // the locked entity below revalidates the association.
                    long actualAccount = context.Database.SqlQuery<long>(
                        "SELECT AccountId FROM dbo.[Character] WITH (READCOMMITTEDLOCK,FORCESEEK) WHERE CharacterId=@id",
                        new SqlParameter("@id", characterId)).SingleOrDefault();
                    if (actualAccount <= 0 || actualAccount != character.AccountId ||
                        !context.Database.SqlQuery<long>(
                            "SELECT AccountId FROM dbo.Account WITH (UPDLOCK,HOLDLOCK,ROWLOCK,FORCESEEK) WHERE AccountId=@id",
                            new SqlParameter("@id", actualAccount)).Any()) return SaveResult.Error;

                    // Same update-lock protocol as atomic trades. The lock is held
                    // until SaveChanges and commit, not just during snapshot checking.
                    if (!context.Database.SqlQuery<long>(
                        "SELECT CharacterId FROM dbo.[Character] WITH (UPDLOCK,HOLDLOCK) WHERE CharacterId=@id",
                        new SqlParameter("@id", characterId)).Any())
                        return SaveResult.Error;

                    Character entity = await context.Character.FirstOrDefaultAsync(c =>
                        c.CharacterId == characterId).ConfigureAwait(false);
                    if (entity == null || entity.AccountId != actualAccount) return SaveResult.Error;

                    bool unchanged = entity.Gold == character.Gold && entity.GoldBank == character.GoldBank;
                    if ((!unchanged || character.EconomySessionEpoch != 0 || character.PersistedWalletRevision.HasValue) &&
                        !IsEconomySessionCurrent(context, characterId, character.EconomySessionEpoch))
                        return SaveResult.Error;
                    if ((character.PersistedWalletRevision.HasValue &&
                         character.PersistedWalletRevision.Value != entity.EconomyWalletRevision) ||
                        (!character.PersistedWalletRevision.HasValue && !unchanged))
                        return SaveResult.Error;
                    bool baselineMatches = character.PersistedGold == entity.Gold &&
                        character.PersistedGoldBank == entity.GoldBank;
                    if (!unchanged && !baselineMatches)
                    {
                        transaction.Rollback();
                        Logger.Warn("Rejected stale character wallet save for " + characterId);
                        return SaveResult.Error;
                    }

                    if (!CharacterMapper.ToCharacter(character, entity))
                        return SaveResult.Error;
                    await context.SaveChangesAsync().ConfigureAwait(false);
                    context.Entry(entity).Reload();
                    transaction.Commit();
                    CharacterMapper.ToCharacterDTO(entity, character);
                    return SaveResult.Updated;
                }
            }
            catch (Exception e)
            {
                Logger.Error("Character persistence failed for " + character.CharacterId, e);
                return SaveResult.Error;
            }
        }

        // Account epoch is a fence, not a timeout or an authentication credential.
        // A zero generation is supported only for accounts never activated by
        // a fenced World. Never copy the current epoch into a generic DTO load.
        internal static bool IsEconomySessionCurrent(NosGmContext context, long characterId, long epoch)
        {
            if (characterId <= 0 || epoch < 0) return false;
            // Discover the account without retaining a read lock on Character,
            // then acquire Account before Character. Recheck the relationship
            // under a held character update lock before trusting the epoch.
            long account = context.Database.SqlQuery<long>(
                "SELECT AccountId FROM dbo.[Character] WITH (READCOMMITTEDLOCK,FORCESEEK) WHERE CharacterId=@character",
                new SqlParameter("@character", characterId)).SingleOrDefault();
            if (account <= 0) return false;
            bool current = context.Database.SqlQuery<int>(
                @"SELECT CASE WHEN EconomySessionEpoch=@epoch
                    AND (@epoch=0 OR EconomySessionCharacterId=@character)
                    THEN 1 ELSE 0 END
                  FROM dbo.Account WITH (UPDLOCK,HOLDLOCK,ROWLOCK,FORCESEEK)
                  WHERE AccountId=@account
                    AND EXISTS (SELECT 1 FROM sys.triggers
                        WHERE object_id=OBJECT_ID(N'dbo.NosGM_WalletRevision')
                          AND parent_id=OBJECT_ID(N'dbo.Character') AND is_disabled=0)",
                new SqlParameter("@account", account), new SqlParameter("@epoch", epoch),
                new SqlParameter("@character", characterId)).SingleOrDefault() == 1;
            if (!current) return false;
            return context.Database.SqlQuery<long>(
                "SELECT AccountId FROM dbo.[Character] WITH (UPDLOCK,HOLDLOCK,ROWLOCK,FORCESEEK) WHERE CharacterId=@character",
                new SqlParameter("@character", characterId)).SingleOrDefault() == account;
        }

        public CharacterDTO BeginEconomySession(long accountId, long characterId)
        {
            if (accountId <= 0 || characterId <= 0) return null;
            try
            {
                using (var context = DataAccessHelper.CreateContext())
                using (var transaction = context.Database.BeginTransaction(IsolationLevel.Serializable))
                {
                    if (!context.Database.SqlQuery<long>(
                        "SELECT AccountId FROM dbo.Account WITH (UPDLOCK,HOLDLOCK) WHERE AccountId=@id",
                        new SqlParameter("@id", accountId)).Any()) return null;
                    var entity = context.Character.SingleOrDefault(c =>
                        c.CharacterId == characterId && c.AccountId == accountId);
                    if (entity == null) return null;
                    var epochs = context.Database.SqlQuery<long>(
                        @"UPDATE dbo.Account SET EconomySessionEpoch=EconomySessionEpoch+1,
                          EconomySessionCharacterId=@character
                          OUTPUT INSERTED.EconomySessionEpoch
                          WHERE AccountId=@id AND EconomySessionEpoch>=0 AND EconomySessionEpoch<9223372036854775807",
                        new SqlParameter("@character", characterId),
                        new SqlParameter("@id", accountId)).ToList();
                    if (epochs.Count != 1 || epochs[0] <= 0) return null;
                    var dto = new CharacterDTO();
                    if (!CharacterMapper.ToCharacterDTO(entity, dto)) return null;
                    dto.EconomySessionEpoch = epochs[0];
                    transaction.Commit();
                    return dto;
                }
            }
            catch (Exception ex)
            {
                Logger.Error("Economic session acquisition failed for character " + characterId, ex);
                return null;
            }
        }

        // 1205 is the SQL Server deadlock victim: the engine rolled the
        // transaction back. Never replay timeouts, transport failures,
        // business conflicts or any uncertain commit acknowledgement.
        private static SqlException FindCheckpointSqlException(Exception exception)
        {
            for (var current = exception; current != null; current = current.InnerException)
            {
                var sql = current as SqlException;
                if (sql != null) return sql;
            }
            return null;
        }

        // One gate per process, independent of the full-character save
        // handler. Direct trade/bazaar checkpoints also use this gate.
        private static readonly AdaptiveCheckpointGate CheckpointGate =
            new AdaptiveCheckpointGate(2, 4, 8, 100);

        private static long checkpointObservations;

        public static AdaptiveCheckpointGate.Snapshot ReadCheckpointPressure()
        {
            return CheckpointGate.Read();
        }

        // Optional per-call metrics: no callback and no logging of DTO data.
        // TransactionAttemptsMs includes connection acquisition and disposal,
        // excluding admission wait and retry backoff.
        public sealed class CheckpointTiming
        {
            public double AdmissionWaitMs { get; internal set; }
            public double AdmissionResumeMs { get; internal set; }
            public double ContextOpenMs { get; internal set; }
            public double SqlTransactionMs { get; internal set; }
            public double ServiceMs { get; internal set; }
            public double TransactionAttemptsMs { get; internal set; }
            public int Attempts { get; internal set; }
        }

        public Task<SaveResult> SaveEconomyAsync(CharacterDTO character,
            IEnumerable<ItemInstanceDTO> items, IEnumerable<ItemInstanceDTO> expectedDeletions)
        {
            return SaveEconomyAsync(character, items, expectedDeletions, null);
        }

        public async Task<SaveResult> SaveEconomyAsync(CharacterDTO character,
            IEnumerable<ItemInstanceDTO> items, IEnumerable<ItemInstanceDTO> expectedDeletions,
            CheckpointTiming timing)
        {
            if (character == null || character.CharacterId <= 0 || character.AccountId <= 0 ||
                character.Gold < 0 || character.GoldBank < 0 || items == null || expectedDeletions == null)
                return SaveResult.Error;
            // Acquire before opening any SQL connection. No caller gets
            // success on admission alone, and no save is silently dropped.
            SaveResult result;
            var admissionClock=System.Diagnostics.Stopwatch.StartNew();
            using (var lease = await CheckpointGate.EnterAsync().ConfigureAwait(false))
            {
                if(timing!=null)
                {
                    timing.AdmissionWaitMs=lease.WaitMs;
                    timing.AdmissionResumeMs=Math.Max(0,admissionClock.Elapsed.TotalMilliseconds-lease.WaitMs);
                }
                var serviceClock=System.Diagnostics.Stopwatch.StartNew();
                try
                {
                    result = await SaveEconomyCoreAsync(character, items, expectedDeletions, lease, timing)
                        .ConfigureAwait(false);
                    lease.Complete(result == SaveResult.Updated);
                }
                finally
                {
                    if(timing!=null) timing.ServiceMs=serviceClock.Elapsed.TotalMilliseconds;
                }
            }
            // Aggregate process-local pressure metrics only. Never log
            // connection strings, DTO contents, balances or item identities.
            if (System.Threading.Interlocked.Increment(ref checkpointObservations) % 128 == 0)
            {
                var pressure = CheckpointGate.Read();
                Logger.Info("[EconomyCheckpointPressure] limit=" + pressure.Limit +
                    " active=" + pressure.Active + " waiting=" + pressure.Waiting +
                    " completed=" + pressure.Completed + " failed=" + pressure.Failed +
                    " pressure_events=" + pressure.PressureEvents +
                    " ewma_service_ms=" + pressure.ServiceEwmaMs.ToString("F2",System.Globalization.CultureInfo.InvariantCulture));
            }
            return result;
        }

        private async Task<SaveResult> SaveEconomyCoreAsync(CharacterDTO character,
            IEnumerable<ItemInstanceDTO> items, IEnumerable<ItemInstanceDTO> expectedDeletions,
            AdaptiveCheckpointGate.Lease lease, CheckpointTiming timing)
        {
            if (character == null || character.CharacterId <= 0 || character.AccountId <= 0 ||
                character.Gold < 0 || character.GoldBank < 0 || items == null || expectedDeletions == null)
                return SaveResult.Error;
            // Materialize once. Each retry uses a fresh EF context and exactly
            // the original baselines; no reload/rebase of a stale live snapshot.
            IList<ItemInstanceDTO> batch;
            IList<ItemInstanceDTO> deletions;
            try { batch = items.ToList(); deletions = expectedDeletions.ToList(); }
            catch (Exception ex) { Logger.Error("Invalid economic checkpoint input", ex); return SaveResult.Error; }
            const int maximumAttempts = 5;
            for (int attempt = 1; attempt <= maximumAttempts; attempt++)
            {
                string phase = "open";
                bool commitStarted = false;
                var attemptClock=System.Diagnostics.Stopwatch.StartNew();
                System.Diagnostics.Stopwatch transactionClock=null;
                if(timing!=null) timing.Attempts++;
                try
                {
                    using (var context = DataAccessHelper.CreateContext())
                    using (var transaction = context.Database.BeginTransaction(IsolationLevel.Serializable))
                    {
                        if(timing!=null) timing.ContextOpenMs+=attemptClock.Elapsed.TotalMilliseconds;
                        transactionClock=System.Diagnostics.Stopwatch.StartNew();
                        phase = "account-lock-and-session-fence";
                        // Validate the generation and migration under the
                        // very first account lock. The locked owner range and
                        // entity association below complete the fence; no
                        // redundant account/character lookup is necessary.
                        if (!context.Database.SqlQuery<long>(
                            @"SELECT AccountId FROM dbo.Account WITH (UPDLOCK,HOLDLOCK,ROWLOCK,FORCESEEK)
                              WHERE AccountId=@id AND EconomySessionEpoch=@epoch
                                AND (@epoch=0 OR EconomySessionCharacterId=@character)
                                AND EXISTS (SELECT 1 FROM sys.triggers
                                    WHERE object_id=OBJECT_ID(N'dbo.NosGM_WalletRevision')
                                      AND parent_id=OBJECT_ID(N'dbo.Character') AND is_disabled=0)",
                            new SqlParameter("@id", character.AccountId),
                            new SqlParameter("@epoch", character.EconomySessionEpoch),
                            new SqlParameter("@character", character.CharacterId)).Any())
                            return SaveResult.Error;
                        phase = "character-range-lock";
                        // Seek the account-scoped covering index instead of
                        // taking shared locks across unrelated character rows.
                        var owners = context.Database.SqlQuery<long>(
                            "SELECT CharacterId FROM dbo.[Character] WITH (UPDLOCK,HOLDLOCK,ROWLOCK,INDEX(IX_NosGM_EconomyAccountCharacter),FORCESEEK) WHERE AccountId=@account ORDER BY CharacterId",
                            new SqlParameter("@account", character.AccountId)).ToList();
                        if (!owners.Contains(character.CharacterId)) return SaveResult.Error;
                        foreach (long id in owners.OrderBy(x => x))
                        {
                            if (!context.Database.SqlQuery<long>(
                                "SELECT CharacterId FROM dbo.[Character] WITH (UPDLOCK,HOLDLOCK,ROWLOCK,FORCESEEK) WHERE CharacterId=@id",
                                new SqlParameter("@id", id)).Any()) return SaveResult.Error;
                        }
                        phase = "wallet-validation";
                        var entity = context.Character.FirstOrDefault(c => c.CharacterId == character.CharacterId);
                        if (entity == null || entity.AccountId != character.AccountId ||
                            character.PersistedWalletRevision != entity.EconomyWalletRevision ||
                            ((entity.Gold != character.Gold || entity.GoldBank != character.GoldBank) &&
                             (character.PersistedGold != entity.Gold || character.PersistedGoldBank != entity.GoldBank)))
                        {
                            Logger.Warn("[EconomyCheckpoint] rejected phase=wallet-validation");
                            return SaveResult.Error;
                        }
                        phase = "inventory-validation";
                        Dictionary<Guid, ItemInstance> written;
                        if (!ItemInstanceDAO.TryApplyVersionedChanges(context, batch, deletions,
                            character.CharacterId, character.AccountId, out written))
                        {
                            Logger.Warn("[EconomyCheckpoint] rejected phase=inventory-validation");
                            return SaveResult.Error;
                        }
                        phase = "map";
                        if (!CharacterMapper.ToCharacter(character, entity)) return SaveResult.Error;
                        phase = "save";
                        await context.SaveChangesAsync().ConfigureAwait(false);
                        phase = "refresh";
                        ItemInstanceDAO.RefreshVersions(context, batch, written);
                        context.Entry(entity).Reload();
                        phase = "commit";
                        commitStarted = true;
                        transaction.Commit();
                        transactionClock.Stop();
                        phase = "publish";
                        ItemInstanceDAO.PublishVersions(batch, written);
                        CharacterMapper.ToCharacterDTO(entity, character);
                        return SaveResult.Updated;
                    }
                }
                catch (Exception ex)
                {
                    // Stop before any retry backoff.
                    attemptClock.Stop();
                    if(transactionClock!=null) transactionClock.Stop();
                    var sql = FindCheckpointSqlException(ex);
                    bool deadlock = sql != null && sql.Number == 1205;
                    if (deadlock || (sql != null && (sql.Number == -2 || sql.Number == 1222)))
                        lease.MarkPressure();
                    string diagnostic = "[EconomyCheckpoint] phase=" + phase +
                        " attempt=" + attempt + " sql_number=" + (sql == null ? "none" : sql.Number.ToString()) +
                        " commit_started=" + commitStarted;
                    if (!commitStarted && deadlock && attempt < maximumAttempts)
                    {
                        Logger.Warn(diagnostic + " retry=deadlock-victim", ex);
                        // The failed context/transaction have been disposed.
                        // Small bounded jitter avoids synchronized retries.
                        int jitter = (int)((uint)Guid.NewGuid().GetHashCode() % 40);
                        await Task.Delay((25 << (attempt - 1)) + jitter).ConfigureAwait(false);
                        continue;
                    }
                    Logger.Error(diagnostic + " retry=no", ex);
                    return SaveResult.Error;
                }
                finally
                {
                    if(timing!=null)
                    {
                        timing.TransactionAttemptsMs+=attemptClock.Elapsed.TotalMilliseconds;
                        if(transactionClock!=null) timing.SqlTransactionMs+=transactionClock.Elapsed.TotalMilliseconds;
                        else timing.ContextOpenMs+=attemptClock.Elapsed.TotalMilliseconds;
                    }
                }
            }
            return SaveResult.Error;
        }

        private async Task<CharacterDTO> InsertAsync(CharacterDTO character, NosGmContext context)
        {
            Character entity = new Character();
            CharacterMapper.ToCharacter(character, entity);
            context.Character.Add(entity);
            await context.SaveChangesAsync().ConfigureAwait(false);
            if (CharacterMapper.ToCharacterDTO(entity, character))
            {
                return character;
            }
            return null;
        }

        #endregion
    }
}