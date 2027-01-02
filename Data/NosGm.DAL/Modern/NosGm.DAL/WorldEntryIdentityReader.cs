using System;
using System.Data.Common;
using System.Data.Entity;
using System.Data.Entity.Core;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NosGm.DAL.EF;
using NosGm.Domain;

namespace NosGm.DAL
{
    public enum WorldEntryIdentityStatus
    {
        InvalidRequest,
        NotFound,
        Ineligible,
        Ambiguous,
        Unavailable,
        Success
    }

    public readonly record struct LoginIdentityResult(WorldEntryIdentityStatus Status,
        long AccountId = 0, string Name = null, byte ActiveCharacters = 0);

    /// <summary>Minimal read result, not an authentication credential, session
    /// lease or authorization for gameplay or staff actions.</summary>
    public readonly record struct WorldEntryIdentityResult(
        WorldEntryIdentityStatus Status, long AccountId = 0, long CharacterId = 0);

    /// <summary>
    /// Read-only, uncached identity gate for the opt-in modern World. Never
    /// returns a password, email, verification token, penalty reason or DTO.
    /// Canonical account names use the existing database equality semantics.
    /// Protocol name/prefix parsing, IP policy, permits, configuration and
    /// actual session ownership remain separate mandatory host gates.
    /// </summary>
    public sealed class WorldEntryIdentityReader
    {
        private readonly Func<NosGmContext> _createContext;

        internal WorldEntryIdentityReader(Func<NosGmContext> createContext) =>
            _createContext = createContext ?? throw new ArgumentNullException(nameof(createContext));

        // A ticket establishes a canonical name, never an account id or privileges.
        // Read a small consistent snapshot. Only the minimum channel-list fields leave the DAL.
        // World still rechecks eligibility and ownership when consuming the permit and selecting a slot.
        public async ValueTask<LoginIdentityResult> ResolveLoginAsync(string canonicalName,
            bool maintenance, CancellationToken token)
        {
            if (string.IsNullOrWhiteSpace(canonicalName) || canonicalName.Length > 255)
                return new(WorldEntryIdentityStatus.InvalidRequest);
            token.ThrowIfCancellationRequested();
            try
            {
                using var context = _createContext();
                using var transaction = context.Database.BeginTransaction(System.Data.IsolationLevel.Serializable);
                DateTime now = DateTime.Now;
                var rows = await context.Account.AsNoTracking().Where(a => a.Name == canonicalName)
                    .Select(a => new
                    {
                        a.AccountId, a.Name, a.Authority,
                        Banned = context.PenaltyLog.Any(p => p.AccountId == a.AccountId &&
                            p.Penalty == PenaltyType.Banned && p.DateEnd > now)
                    }).Take(2).ToArrayAsync(token).ConfigureAwait(false);
                if (rows.Length == 0) return new(WorldEntryIdentityStatus.NotFound);
                if (rows.Length != 1) return new(WorldEntryIdentityStatus.Ambiguous);
                var row = rows[0];
                // SQL collation may match names that differ by case or trailing spaces.
                if (row.AccountId <= 0 || !string.Equals(canonicalName, row.Name, StringComparison.Ordinal) ||
                    !IsEligible(row.Authority, row.Banned) || (maintenance && row.Authority < AuthorityType.GM))
                    return new(WorldEntryIdentityStatus.Ineligible);

                long accountId = row.AccountId;
                var slots = await context.Character.AsNoTracking()
                    .Where(c => c.AccountId == accountId && c.State == (byte)CharacterState.Active)
                    .Select(c => c.Slot).Take(5).ToArrayAsync(token).ConfigureAwait(false);
                if (slots.Length > 4 || slots.Any(slot => slot > 3) || slots.Distinct().Count() != slots.Length)
                    return new(WorldEntryIdentityStatus.Ambiguous);
                token.ThrowIfCancellationRequested();
                transaction.Commit();
                return new(WorldEntryIdentityStatus.Success, accountId, row.Name, (byte)slots.Length);
            }
            catch (Exception ex) when (IsDataUnavailable(ex))
            {
                return new(WorldEntryIdentityStatus.Unavailable);
            }
        }

        public WorldEntryIdentityResult ResolveAccountByName(string canonicalName)
        {
            // Account.Name is mapped with MaxLength(255).
            if (string.IsNullOrWhiteSpace(canonicalName) || canonicalName.Length > 255)
                return new(WorldEntryIdentityStatus.InvalidRequest);
            return ReadAccount(context => context.Account.Where(a => a.Name == canonicalName));
        }

        public WorldEntryIdentityResult RecheckAccount(long accountId)
        {
            if (accountId <= 0) return new(WorldEntryIdentityStatus.InvalidRequest);
            return ReadAccount(context => context.Account.Where(a => a.AccountId == accountId));
        }

        private WorldEntryIdentityResult ReadAccount(Func<NosGmContext, IQueryable<Account>> filter)
        {
            try
            {
                using var context = _createContext();
                // Match the existing Login ban end-time comparison in its
                // local-time convention; never trust a client-provided clock.
                DateTime now = DateTime.Now;
                var rows = filter(context).AsNoTracking().Select(a => new
                {
                    a.AccountId,
                    a.Authority,
                    Banned = context.PenaltyLog.Any(p => p.AccountId == a.AccountId &&
                        p.Penalty == PenaltyType.Banned && p.DateEnd > now)
                }).Take(2).ToArray();
                if (rows.Length == 0) return new(WorldEntryIdentityStatus.NotFound);
                if (rows.Length != 1) return new(WorldEntryIdentityStatus.Ambiguous);
                var row = rows[0];
                return IsEligible(row.Authority, row.Banned) && row.AccountId > 0
                    ? new(WorldEntryIdentityStatus.Success, row.AccountId)
                    : new(WorldEntryIdentityStatus.Ineligible);
            }
            catch (Exception ex) when (IsDataUnavailable(ex))
            {
                // No exception text or connection/identity data crosses the gate.
                return new(WorldEntryIdentityStatus.Unavailable);
            }
        }

        /// <summary>
        /// Resolve a slot only within the trusted admitted account, using the
        /// existing Active state filter. Recheck authority and current ban in
        /// the same database query. This is a point-in-time read, not a durable
        /// lock; host code still needs the exact authority lease and cleanup.
        /// </summary>
        public WorldEntryIdentityResult ResolveCharacterBySlot(long admittedAccountId, byte slot)
        {
            if (admittedAccountId <= 0) return new(WorldEntryIdentityStatus.InvalidRequest);
            try
            {
                using var context = _createContext();
                return ResolveCharacterBySlot(context, admittedAccountId, slot);
            }
            catch (Exception ex) when (IsDataUnavailable(ex))
            {
                return new(WorldEntryIdentityStatus.Unavailable);
            }
        }

        // Shared by the bootstrap reader inside its own consistent read transaction.
        internal static WorldEntryIdentityResult ResolveCharacterBySlot(
            NosGmContext context, long admittedAccountId, byte slot)
        {
            DateTime now = DateTime.Now;
            var rows = (from c in context.Character.AsNoTracking()
                        join a in context.Account.AsNoTracking() on c.AccountId equals a.AccountId
                        where a.AccountId == admittedAccountId && c.Slot == slot &&
                              c.State == (byte)CharacterState.Active
                        select new
                        {
                            a.AccountId,
                            a.Authority,
                            c.CharacterId,
                            Banned = context.PenaltyLog.Any(p => p.AccountId == a.AccountId &&
                                p.Penalty == PenaltyType.Banned && p.DateEnd > now)
                        }).Take(2).ToArray();
            if (rows.Length == 0) return new(WorldEntryIdentityStatus.NotFound);
            if (rows.Length != 1) return new(WorldEntryIdentityStatus.Ambiguous);
            var row = rows[0];
            return IsEligible(row.Authority, row.Banned) && row.CharacterId > 0
                ? new(WorldEntryIdentityStatus.Success, row.AccountId, row.CharacterId)
                : new(WorldEntryIdentityStatus.Ineligible);
        }

        // Conservative pilot gate: reject negative/unknown authorities rather
        // than granting entry or implicitly elevating them. Staff authorization
        // remains an independent policy even for a known positive role.
        internal static bool IsEligible(AuthorityType authority, bool banned) =>
            !banned && authority >= AuthorityType.User &&
            Enum.IsDefined(typeof(AuthorityType), authority);

        private static bool IsDataUnavailable(Exception ex) =>
            ex is DbException || ex is EntityException || ex is InvalidOperationException;
    }
}
