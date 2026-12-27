using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using NosGm.DAL.Management;
using NosGm.Data.Management;
using NosGm.Domain;

internal static class Program
{
    private static int _passed;
    private static Fixture New() => new Fixture();

    private static void Main()
    {
        Run("unauthenticated identity never opens the data store", () =>
        {
            var f = New(); f.Actor.Authenticated = false;
            AssertFailure(f.Service.GetAccount(1), ManagementReadStatus.Unauthorized);
            Check(f.Store.AuthReads == 0 && f.Store.TargetReads == 0);
        });
        Run("nonpositive actor id is rejected", () =>
        {
            var f = New(); f.Actor.Id = 0;
            AssertFailure(f.Service.GetAccount(1), ManagementReadStatus.Unauthorized);
            Check(f.Store.AuthReads == 0);
        });
        Run("identity adapter failure is closed", () =>
        {
            var f = New(); f.Actor.Throw = true;
            AssertFailure(f.Service.GetAccount(1), ManagementReadStatus.Unavailable);
            Check(f.Store.AuthReads == 0);
        });
        Run("missing staff profile is denied across every operation", () =>
        {
            var f = New(); f.Store.Access = null;
            CheckDeniedAll(f);
        });
        Run("disabled profiles never grant access including DEV", () =>
        {
            var f = New(); f.Store.Access = new ManagementStaffAccess(AuthorityType.DEV, false, StaffPermission.All);
            CheckDeniedAll(f);
        });
        Run("low and unknown authorities never elevate with all bits", () =>
        {
            foreach (AuthorityType authority in new[] { AuthorityType.Banned, AuthorityType.User, AuthorityType.GS,
                AuthorityType.Closed, AuthorityType.Unconfirmed, (AuthorityType)99 })
            {
                var f = New(); f.Store.Access = new ManagementStaffAccess(authority, true, StaffPermission.All);
                CheckDeniedAll(f);
            }
        });
        Run("undefined capability bits fail closed", () =>
        {
            var f = New(); f.Store.Access = new ManagementStaffAccess(AuthorityType.GM, true,
                StaffPermission.All | (StaffPermission)(1L << 40));
            CheckDeniedAll(f);
        });
        Run("zero permissions grant no read access", () =>
        {
            var f = New(); f.Store.Access = new ManagementStaffAccess(AuthorityType.ADMIN, true, StaffPermission.None);
            CheckDeniedAll(f);
        });
        Run("persisted authorization is read using session actor, not target", () =>
        {
            var f = New();
            var result = f.Service.GetAccount(500);
            Check(result.Status == ManagementReadStatus.Ok && result.Value.AccountId == 500);
            Check(f.Store.LastActorId == 42 && f.Store.LastTargetId == 500);
        });
        Run("permission changes are observed on the next call", () =>
        {
            var f = New(); Check(f.Service.GetCharacter(7).Status == ManagementReadStatus.Ok);
            f.Store.Access = new ManagementStaffAccess(AuthorityType.GM, false, StaffPermission.All);
            AssertFailure(f.Service.GetCharacter(7), ManagementReadStatus.Forbidden);
            Check(f.Store.AuthReads == 2 && f.Store.TargetReads == 1);
        });
        Run("authorization storage failure has no data or diagnostic leak", () =>
        {
            var f = New(); f.Store.ThrowAuth = true;
            AssertFailure(f.Service.GetAccount(1), ManagementReadStatus.Unavailable);
            Check(f.Store.TargetReads == 0);
        });
        Run("target query failure has no payload", () =>
        {
            var f = New(); f.Store.ThrowTarget = true;
            AssertFailure(f.Service.GetAccount(1), ManagementReadStatus.Unavailable);
        });
        Run("investigation permission allows account and character but not inventory or audit", () =>
        {
            var f = New(); f.Store.Access = new ManagementStaffAccess(AuthorityType.GM, true, StaffPermission.Investigation);
            Check(f.Service.GetAccount(1).Status == ManagementReadStatus.Ok);
            Check(f.Service.GetCharacter(2).Status == ManagementReadStatus.Ok);
            Check(f.Service.GetCharacters(1, 0, 1).Status == ManagementReadStatus.Ok);
            int reads = f.Store.TargetReads;
            AssertFailure(f.Service.GetInventory(2, InventoryType.Main, 0, 1), ManagementReadStatus.Forbidden);
            AssertFailure(f.Service.GetAudit(1, 0, 1), ManagementReadStatus.Forbidden);
            Check(f.Store.TargetReads == reads);
        });
        Run("economy alone is insufficient for inventory", () =>
        {
            var f = New(); f.Store.Access = new ManagementStaffAccess(AuthorityType.GM, true, StaffPermission.Economy);
            AssertFailure(f.Service.GetInventory(2, InventoryType.Main, 0, 1), ManagementReadStatus.Forbidden);
            Check(f.Store.TargetReads == 0);
        });
        Run("security alone grants audit but not account", () =>
        {
            var f = New(); f.Store.Access = new ManagementStaffAccess(AuthorityType.GM, true, StaffPermission.Security);
            Check(f.Service.GetAudit(5, 0, 10).Status == ManagementReadStatus.Ok);
            int reads = f.Store.TargetReads;
            AssertFailure(f.Service.GetAccount(5), ManagementReadStatus.Forbidden);
            Check(f.Store.TargetReads == reads);
        });
        Run("authorized lookup reports missing targets", () =>
        {
            var f = New(); f.Store.Missing = true;
            AssertFailure(f.Service.GetAccount(1), ManagementReadStatus.NotFound);
            AssertFailure(f.Service.GetCharacter(1), ManagementReadStatus.NotFound);
            AssertFailure(f.Service.GetCharacters(1, 0, 1), ManagementReadStatus.NotFound);
            AssertFailure(f.Service.GetInventory(1, InventoryType.Main, 0, 1), ManagementReadStatus.NotFound);
            Check(f.Store.ListReads == 0);
        });
        Run("invalid ids, page bounds and inventory type reach no target data", () =>
        {
            var f = New();
            AssertFailure(f.Service.GetAccount(0), ManagementReadStatus.InvalidRequest);
            AssertFailure(f.Service.GetCharacter(-1), ManagementReadStatus.InvalidRequest);
            AssertFailure(f.Service.GetCharacters(1, -1, 1), ManagementReadStatus.InvalidRequest);
            AssertFailure(f.Service.GetCharacters(1, 10001, 1), ManagementReadStatus.InvalidRequest);
            AssertFailure(f.Service.GetInventory(1, (InventoryType)255, 0, 1), ManagementReadStatus.InvalidRequest);
            AssertFailure(f.Service.GetAudit(1, 0, 0), ManagementReadStatus.InvalidRequest);
            AssertFailure(f.Service.GetAudit(1, 0, 101), ManagementReadStatus.InvalidRequest);
            Check(f.Store.TargetReads == 0);
        });
        Run("authorization is evaluated before input validation", () =>
        {
            var f = New(); f.Actor.Authenticated = false;
            AssertFailure(f.Service.GetAccount(-1), ManagementReadStatus.Unauthorized);
            Check(f.Store.AuthReads == 0);
        });
        Run("character page is scoped, bounded and signals another page", () =>
        {
            var f = New();
            var page = f.Service.GetCharacters(2, 10, 100).Value;
            Check(page.Items.Count == 100 && page.HasMore);
            Check(f.Store.LastOffset == 10 && f.Store.LastTake == 101 && f.Store.LastTargetId == 2);
            Check(page.Items.All(c => c.AccountId == 2));
        });
        Run("inventory query is scoped to character and inventory type", () =>
        {
            var f = New();
            var page = f.Service.GetInventory(3, InventoryType.Main, 2, 2).Value;
            Check(page.Items.Count == 2 && page.HasMore && f.Store.LastType == InventoryType.Main);
            Check(page.Items.All(i => i.CharacterId == 3 && i.Type == InventoryType.Main));
        });
        Run("empty audit page succeeds without claiming nonexistent accounts", () =>
        {
            var f = New(); f.Store.Empty = true;
            var result = f.Service.GetAudit(8, 10000, 1);
            Check(result.Status == ManagementReadStatus.Ok && result.Value.Items.Count == 0 && !result.Value.HasMore);
        });
        Run("full final page does not claim more rows", () =>
        {
            var f = New(); f.Store.Final = true;
            var page = f.Service.GetCharacters(1, 0, 3).Value;
            Check(page.Items.Count == 3 && !page.HasMore);
        });
        Run("adapter overfetch and null pages fail closed", () =>
        {
            var f = New(); f.Store.Overfetch = true;
            AssertFailure(f.Service.GetCharacters(1, 0, 3), ManagementReadStatus.Unavailable);
            f.Store.Overfetch = false; f.Store.NullPage = true;
            AssertFailure(f.Service.GetInventory(1, InventoryType.Main, 0, 3), ManagementReadStatus.Unavailable);
        });
        Run("read-only result and audit projection expose only allowlisted fields", () =>
        {
            AssertProperties<ManagementAccount>("AccountId", "Authority", "Name");
            AssertProperties<ManagementCharacter>("AccountId", "CharacterId", "HeroLevel", "JobLevel", "Level", "Name");
            AssertProperties<ManagementInventoryItem>("Amount", "CharacterId", "Id", "ItemVNum", "Slot", "Type");
            AssertProperties<ManagementAuditEntry>("AccountId", "AuditId", "OccurredAtUtc", "Outcome");
            var f = New(); var page = f.Service.GetAudit(1, 0, 1).Value;
            Check(page.Items is IList<ManagementAuditEntry> list && list.IsReadOnly);
        });
        Run("concurrent independent authenticated requests do not share actor state", () =>
        {
            Parallel.For(1, 65, i =>
            {
                var f = New(); f.Actor.Id = i;
                if (i % 2 == 0) f.Store.Access = null;
                var result = f.Service.GetAccount(500);
                Check(f.Store.LastActorId == i);
                Check(result.Status == (i % 2 == 0 ? ManagementReadStatus.Forbidden : ManagementReadStatus.Ok));
                Check(f.Store.TargetReads == (i % 2 == 0 ? 0 : 1));
            });
        });
        Run("SQL adapter staff access projection and parameters", AdapterChecks.StaffProfile);
        Run("SQL adapter account projection and parameters", AdapterChecks.AccountProjection);
        Run("SQL adapter character projection and parameters", AdapterChecks.CharacterProjection);
        Run("SQL adapter scoped character paging", AdapterChecks.CharacterPaging);
        Run("SQL adapter scoped inventory projection and paging", AdapterChecks.InventoryProjection);
        Run("SQL adapter minimal audit projection and paging", AdapterChecks.AuditProjection);
        Run("SQL adapter bounds and failure disposal", AdapterChecks.BoundsAndFailures);
        Console.WriteLine($"PASS: {_passed} management read tests (production policy and SQL adapter, synthetic data).");
    }

    private static void CheckDeniedAll(Fixture f)
    {
        AssertFailure(f.Service.GetAccount(1), ManagementReadStatus.Forbidden);
        AssertFailure(f.Service.GetCharacter(1), ManagementReadStatus.Forbidden);
        AssertFailure(f.Service.GetCharacters(1, 0, 1), ManagementReadStatus.Forbidden);
        AssertFailure(f.Service.GetInventory(1, InventoryType.Main, 0, 1), ManagementReadStatus.Forbidden);
        AssertFailure(f.Service.GetAudit(1, 0, 1), ManagementReadStatus.Forbidden);
        Check(f.Store.TargetReads == 0 && f.Store.AuthReads == 5);
    }

    private static void AssertProperties<T>(params string[] allowed)
    {
        var properties = typeof(T).GetProperties();
        Check(properties.Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal)
            .SequenceEqual(allowed.OrderBy(n => n, StringComparer.Ordinal)));
        Check(properties.All(p => !p.CanWrite));
    }

    private static void AssertFailure<T>(ManagementReadResult<T> result, ManagementReadStatus status) where T : class =>
        Check(result.Status == status && result.Value == null);

    private static void Check(bool condition)
    {
        if (!condition) throw new InvalidOperationException("Assertion failed.");
    }

    private static void Run(string name, Action test)
    {
        try { test(); _passed++; Console.WriteLine("PASS " + name); }
        catch (Exception ex) { throw new InvalidOperationException("FAILED: " + name, ex); }
    }

    private sealed class Fixture
    {
        public readonly ActorContext Actor = new ActorContext();
        public readonly Store Store = new Store();
        public readonly ManagementReadService Service;
        public Fixture() => Service = new ManagementReadService(Actor, Store);
    }

    private sealed class ActorContext : IManagementActorContext
    {
        public bool Authenticated = true, Throw;
        public long Id = 42;
        public bool TryGetAuthenticatedAccountId(out long accountId)
        {
            if (Throw) throw new InvalidOperationException("identity adapter diagnostic");
            accountId = Id;
            return Authenticated;
        }
    }

    private sealed class Store : IManagementReadStore
    {
        public ManagementStaffAccess Access = new ManagementStaffAccess(AuthorityType.GM, true, StaffPermission.All);
        public int AuthReads, TargetReads, ListReads, LastOffset, LastTake;
        public long LastActorId, LastTargetId;
        public InventoryType LastType;
        public bool ThrowAuth, ThrowTarget, Missing, Empty, Final, Overfetch, NullPage;

        public ManagementStaffAccess LoadStaffAccess(long actorId)
        {
            AuthReads++; LastActorId = actorId;
            if (ThrowAuth) throw new InvalidOperationException("private storage diagnostic");
            return Access;
        }

        public ManagementAccount FindAccount(long accountId)
        {
            Touch(accountId);
            return Missing ? null : new ManagementAccount(accountId, "synthetic", AuthorityType.User);
        }

        public ManagementCharacter FindCharacter(long characterId)
        {
            Touch(characterId);
            return Missing ? null : new ManagementCharacter(characterId, 1, "synthetic", 10, 5, 0);
        }

        public IReadOnlyList<ManagementCharacter> ListCharacters(long accountId, int offset, int take)
        {
            Track(accountId, offset, take);
            return NullPage ? null : Enumerable.Range(0, Count(take))
                .Select(i => new ManagementCharacter(offset + i + 1, accountId, "synthetic", 10, 5, 0)).ToList();
        }

        public IReadOnlyList<ManagementInventoryItem> ListInventory(long characterId, InventoryType type, int offset, int take)
        {
            Track(characterId, offset, take); LastType = type;
            return NullPage ? null : Enumerable.Range(0, Count(take))
                .Select(i => new ManagementInventoryItem(Guid.NewGuid(), characterId, type, (short)i, 1, 1)).ToList();
        }

        public IReadOnlyList<ManagementAuditEntry> ListAudit(long accountId, int offset, int take)
        {
            Track(accountId, offset, take);
            return NullPage ? null : Enumerable.Range(0, Count(take))
                .Select(i => new ManagementAuditEntry(i + 1, accountId, DateTime.UtcNow, GmCommandAuditOutcome.Executed)).ToList();
        }

        private int Count(int take) => Empty ? 0 : Final ? take - 1 : Overfetch ? take + 1 : take;

        private void Touch(long id)
        {
            TargetReads++; LastTargetId = id;
            if (ThrowTarget) throw new InvalidOperationException("private target diagnostic");
        }

        private void Track(long id, int offset, int take)
        {
            Touch(id); ListReads++; LastOffset = offset; LastTake = take;
        }
    }
}
