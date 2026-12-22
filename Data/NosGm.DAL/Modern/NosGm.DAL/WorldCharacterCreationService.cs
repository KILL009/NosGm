using System;
using System.Collections.Immutable;
using System.Data;
using System.Data.Entity;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using NosGm.DAL.EF;
using NosGm.Domain;

namespace NosGm.DAL;

public enum CreationStatus
{
    Invalid, MissingProfile, Ineligible, LevelRequired, AlreadyMartialArtist,
    SlotOccupied, NameTaken, Unavailable, Created
}

public readonly record struct JobCreation(string Name, byte Slot, byte Gender, byte Hair, byte Color, byte Job)
{
    public ClassType Target => Job switch
    {
        1 => ClassType.MartialArtist,
        2 => ClassType.Swordsman,
        3 => ClassType.Archer,
        4 => ClassType.Magician,
        _ => ClassType.Unknown
    };

    // Host strips transport framing before passing the authorized command.
    public static bool TryParse(string command, out JobCreation request)
    {
        request = default;
        if (command == null || command.Length > 64) return false;
        var fields = command.Split(' ');
        if (fields.Length != 7 || fields[0] != "Char_NEW_JOB" ||
            fields.Skip(2).Any(f => f.Length != 1 || !char.IsAsciiDigit(f[0]))) return false;
        byte Digit(int i) => (byte)(fields[i][0] - '0');
        request = new(fields[1], Digit(2), Digit(3), Digit(4), Digit(5), Digit(6));
        return request.Valid;
    }

    internal bool Valid
    {
        get
        {
            if (Slot > 3 || Gender > 1 || Hair > 1 || Color > 9 || Target == ClassType.Unknown ||
                (Target == ClassType.MartialArtist && Hair != 0) || Name is not { Length: >= 4 and <= 16 })
                return false;
            var name = Name;
            return Regex.IsMatch(name, @"\A[A-Za-z0-9_áéíóúÁÉÍÓÚäëïöüÄËÏÖÜ]+\z") &&
                !new[] { "bitch", "ass", "dupe", "exploit", "steve" }
                    .Any(word => name.Contains(word, StringComparison.OrdinalIgnoreCase));
        }
    }
}

// Supplied exclusively by the trusted host. Never deserialize from a player frame.
public readonly record struct StarterItem(short VNum, InventoryType Type, short Slot,
    int Amount, bool Equipment, short Rare, byte Upgrade, short Design);
public readonly record struct StarterShortcut(short Morph, short Pos, short Q1, short Q2, short Slot, short Type);
public sealed record JobStarter(ClassType Class, short MapId, short X, short Y, int Hp, int Mp,
    ImmutableArray<StarterItem> Items, ImmutableArray<short> Skills, ImmutableArray<StarterShortcut> Shortcuts)
{
    internal bool Valid => MapId > 0 && X >= 0 && Y >= 0 && Hp > 0 && Mp > 0 &&
        !Items.IsDefaultOrEmpty && !Skills.IsDefaultOrEmpty && !Shortcuts.IsDefault &&
        Items.All(i => i.VNum > 0 && i.Amount > 0 && i.Slot >= 0 && Enum.IsDefined(i.Type) &&
            (!i.Equipment || i.Amount == 1) && (i.Type != InventoryType.Wear || i.Equipment)) &&
        Items.DistinctBy(i => (i.Type, i.Slot)).Count() == Items.Length &&
        Skills.All(s => s > 0) && Skills.Distinct().Count() == Skills.Length &&
        Shortcuts.DistinctBy(s => (s.Morph, s.Pos, s.Slot)).Count() == Shortcuts.Length;
}

public sealed class WorldCharacterCreationService
{
    private readonly Func<NosGmContext> _open;
    internal WorldCharacterCreationService(Func<NosGmContext> open) => _open = open;

    public async Task<CreationStatus> CreateAsync(long accountId, JobCreation request,
        JobStarter starter, CancellationToken token)
    {
        if (accountId <= 0 || !request.Valid) return CreationStatus.Invalid;
        if (starter == null || starter.Class != request.Target || !starter.Valid)
            return CreationStatus.MissingProfile;

        using var db = _open();
        using var tx = db.Database.BeginTransaction(IsolationLevel.Serializable);
        // Serialize only this infrequent pilot operation across hosts in this catalog.
        // The name namespace spans accounts. No ambient/global DAO or retry on uncertain commit.
        var locked = await db.Database.SqlQuery<int>(
            "DECLARE @r int; EXEC @r = sys.sp_getapplock @Resource=N'NosGM:JobCreation', " +
            "@LockMode='Exclusive', @LockOwner='Transaction', @LockTimeout=5000; SELECT @r;")
            .SingleAsync(token).ConfigureAwait(false);
        if (locked < 0) return CreationStatus.Unavailable;

        var now = DateTime.Now;
        var user = await db.Account.Where(a => a.AccountId == accountId).Select(a => new
        {
            a.Authority,
            Banned = db.PenaltyLog.Any(p => p.AccountId == a.AccountId &&
                p.Penalty == PenaltyType.Banned && p.DateEnd > now)
        }).SingleOrDefaultAsync(token).ConfigureAwait(false);
        if (user == null || !WorldEntryIdentityReader.IsEligible(user.Authority, user.Banned))
            return CreationStatus.Ineligible;

        var active = db.Character.Where(c => c.State == (byte)CharacterState.Active);
        var roster = await active.Where(c => c.AccountId == accountId)
            .Select(c => new { c.Slot, c.Level, c.Class }).ToListAsync(token).ConfigureAwait(false);
        if (request.Target == ClassType.MartialArtist)
        {
            if (roster.Any(c => c.Class == (byte)ClassType.MartialArtist)) return CreationStatus.AlreadyMartialArtist;
            if (!roster.Any(c => c.Level >= 81)) return CreationStatus.LevelRequired;
        }
        if (roster.Any(c => c.Slot == request.Slot)) return CreationStatus.SlotOccupied;
        var name = request.Name;
        if (await active.AnyAsync(c => c.Name == name, token).ConfigureAwait(false))
            return CreationStatus.NameTaken;

        var row = db.Character.Add(new Character
        {
            AccountId = accountId, Name = name, Slot = request.Slot, Class = (byte)request.Target,
            State = (byte)CharacterState.Active, Gender = (GenderType)request.Gender,
            HairStyle = (HairStyleType)request.Hair, HairColor = (HairColorType)request.Color,
            Level = 81, JobLevel = 80, HeroLevel = 0, Reputation = 10000, Gold = 0,
            MapId = starter.MapId, MapX = starter.X, MapY = starter.Y, Hp = starter.Hp, Mp = starter.Mp
        });
        await db.SaveChangesAsync(token).ConfigureAwait(false);
        foreach (var item in starter.Items)
            db.ItemInstance.Add(new ItemInstance
            {
                Id = Guid.NewGuid(), CharacterId = row.CharacterId, ItemVNum = item.VNum,
                Slot = item.Slot, Type = item.Type, Amount = item.Amount, Rare = item.Rare,
                Upgrade = item.Upgrade, Design = item.Design,
                EquipmentSerialId = item.Equipment ? Guid.NewGuid() : null
            });
        foreach (var skill in starter.Skills)
            db.CharacterSkill.Add(new CharacterSkill
                { Id = Guid.NewGuid(), CharacterId = row.CharacterId, SkillVNum = skill });
        foreach (var q in starter.Shortcuts)
            db.QuicklistEntry.Add(new QuicklistEntry
            {
                Id = Guid.NewGuid(), CharacterId = row.CharacterId, Morph = q.Morph, Pos = q.Pos,
                Q1 = q.Q1, Q2 = q.Q2, Slot = q.Slot, Type = q.Type
            });
        await db.SaveChangesAsync(token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        tx.Commit();
        return CreationStatus.Created;
    }
}
