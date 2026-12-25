#if NET11_0_OR_GREATER
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NosGm.DAL;
using NosGm.DAL.EF;
using NosGm.Domain;
using NosGm.World.Runtime;
using Result = NosGm.Communication.Client.CommunicationTransportResultCode;

internal static partial class TradeSqlIntegration
{
    private const string CreationOwner = "CreationOwner27";
    private static void RunFoundation27CreationScenarios() =>
        RunFoundation27CreationAsync().GetAwaiter().GetResult();

    private static async Task RunFoundation27CreationAsync()
    {
        foreach (var invalid in new[] { "Char_NEW_JOB Test 0 0 0 3", "Char_NEW_JOB Test 0 0 0 3 0",
            "Char_NEW_JOB Test 0 0 0 3 5", "Char_NEW_JOB Test 0 0 0 3 1 81",
            "Char_NEW_JOB Test 0 2 0 3 2", "Char_NEW_JOB Test 0 0 0 3 1\n" })
            Check(!JobCreation.TryParse(invalid, out _), "reject malformed job request");

        // Synthetic spawn and vitals only. Direct creation grants nothing.
        static JobStarter Profile(ClassType target) => new(target, DefinitionKey, 1, 1, 100, 100);
        long id;
        using (var db = CreateSecondaryDefinitionContext())
        {
            var account = db.Account.Add(new Account { Name = CreationOwner, Authority = AuthorityType.User, Language = "en" });
            db.SaveChanges();
            id = account.AccountId;
        }
        var token = CancellationToken.None;
        using var scope = new RuntimePersistenceScope(CreateSecondaryDefinitionContext);
        var session = new ModernWorldSessionAdmission(scope, new SessionTestPort());
        Check(JobCreation.TryParse("Char_NEW_JOB FighterOne 3 0 0 0 1", out var fighter), "parse MA");
        var martial = Profile(ClassType.MartialArtist);
        Task<CreationStatus> Attempt() => session.CreateJobAsync(fighter, martial, token);
        Equal(CreationStatus.Ineligible, await Attempt(), "no anonymous creation");
        Equal(Result.Success, (await session.AdmitAsync(CreationOwner, token)).Status, "admit creation owner");
        Equal(CreationStatus.LevelRequired, await Attempt(), "empty roster");
        var targets = new[] { ClassType.Swordsman, ClassType.Archer, ClassType.Magician };
        for (byte i = 0; i < 3; i++)
        {
            Check(JobCreation.TryParse($"Char_NEW_JOB TestHero{i} {i} 1 1 3 {i + 2}", out var request)
                && request.Target == targets[i], "wire job mapping");
            Equal(CreationStatus.MissingProfile, await session.CreateJobAsync(request, martial, token), "wrong starter");
            var profile = Profile(targets[i]);
            Equal(CreationStatus.MissingProfile,
                await session.CreateJobAsync(request, profile with { X = 2, Y = 0 }, token), "blocked spawn");
            Equal(CreationStatus.MissingProfile,
                await session.CreateJobAsync(request, profile with { Y = 2 }, token), "outside map");
            Equal(CreationStatus.Created, await session.CreateJobAsync(request, profile, token), "direct creation");
            Equal(CreationStatus.SlotOccupied, await session.CreateJobAsync(request, profile, token), "occupied slot");
            Equal(CreationStatus.NameTaken, await session.CreateJobAsync(request with { Slot = 3 }, profile, token), "name reuse");
        }
        using (var db = CreateSecondaryDefinitionContext())
        {
            var rows = db.Character.Where(c => c.AccountId == id).OrderBy(c => c.Slot).ToArray();
            Check(rows.Length == 3 && rows.All(c => c.Level == 81 && c.JobLevel == 80 &&
                c.Reputation == 10000 && c.Gold == 0 && c.HeroLevel == 0), "persisted starting values");
            foreach (var row in rows) row.Level = 80;
            db.SaveChanges();
            Equal(CreationStatus.LevelRequired, await Attempt(), "level 80 rejected");
            rows[0].State = (byte)CharacterState.Inactive;
            rows[0].Level = 82;
            rows[1].State = (byte)CharacterState.Inactive;
            db.SaveChanges();
            Equal(CreationStatus.LevelRequired, await Attempt(), "inactive 82 cannot qualify");
            rows[2].Level = 81;
            db.SaveChanges();
        }

        var denied = new ModernWorldSessionAdmission(scope, new SessionTestPort { PulseResult = Result.Conflict });
        Equal(Result.Success, (await denied.AdmitAsync(CreationOwner, token)).Status, "admit stale lease fixture");
        Equal(CreationStatus.Unavailable, await denied.CreateJobAsync(fighter, martial, token), "lost lease blocks creation");

        var other = fighter with { Name = "FighterTwo", Slot = 1 };
        var results = await Task.WhenAll(Attempt(), scope.CharacterCreation.CreateAsync(id, other, martial, token));
        Check(results.Count(s => s == CreationStatus.Created) == 1 &&
            results.Count(s => s == CreationStatus.AlreadyMartialArtist) == 1, "one MA across competing writers at 81");
        Equal(CreationStatus.AlreadyMartialArtist, await Attempt(), "duplicate MA");
        var selected = await session.SelectCharacterAsync(results[0] == CreationStatus.Created ? fighter.Slot : other.Slot, token);
        Check(selected.Status == Result.Success && selected.Bootstrap.Class == (byte)ClassType.MartialArtist &&
            selected.Bootstrap.Map.MapId == DefinitionKey && selected.Bootstrap.Map.Name == "secondary-map" &&
            selected.Bootstrap.Inventory.Count == 0 && selected.Bootstrap.Skills.Count == 0 &&
            selected.Bootstrap.Quicklist.Count == 0, "selection accepts empty inventory, skills and quicklist");
        Equal(CreationStatus.Ineligible, await Attempt(), "reserved session cannot create");
        await session.CloseAsync();
        VerifyFoundation27CreationScenarios();
        Pass("Foundation 27 direct creation and active martial artist uniqueness");
    }

    private static void VerifyFoundation27CreationScenarios()
    {
        using var db = CreateSecondaryDefinitionContext();
        var owner = db.Account.Single(a => a.Name == CreationOwner).AccountId;
        var roster = db.Character.Where(c => c.AccountId == owner).ToArray();
        Check(roster.Length == 4 && roster.Count(c => c.Class == (byte)ClassType.MartialArtist) == 1,
            "one durable MA without extra rows");
        var ids = roster.Select(c => c.CharacterId).ToArray();
        Check(!db.ItemInstance.Any(i => ids.Contains(i.CharacterId)), "no initial equipment or inventory");
        Check(!db.CharacterSkill.Any(s => ids.Contains(s.CharacterId)), "no initial skills");
        Check(!db.QuicklistEntry.Any(q => ids.Contains(q.CharacterId)), "no initial shortcuts");
    }
}
#endif
