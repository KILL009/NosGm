#if NET11_0_OR_GREATER
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.Data.SqlClient;
using NosGm.DAL.DAO;
using NosGm.Data;
using NosGm.Data.Enums;
using NosGm.Domain;

internal static partial class TradeSqlIntegration
{
    private static readonly DateTime SocialFixtureDate = new DateTime(2090, 1, 1, 12, 0, 0);
    private static Guid SocialDeliveryOperation => Id(2301);

    private static FamilyDTO SocialFamily(string name, int experience) => new FamilyDTO
    {
        Name = name, FamilyMessage = "synthetic family", FamilyExperience = experience,
        FamilyLevel = 3, MaxSize = 20, WarehouseSize = 2, ManagerCanInvite = true,
        FamilySkill1 = 1, FamilySkill2 = 2, FamilySkill3 = 3, FamilySkill4 = 4,
        FamilySkill5 = 5, FamilySkill6 = 6, FamilySkill7 = 7
    };

    private static MailDTO SocialMail(Guid? operation = null) => new MailDTO
    {
        SenderId = ids[0], ReceiverId = ids[1], Title = "synthetic mail", Message = "fixture only",
        Date = SocialFixtureDate, AttachmentAmount = 1, AttachmentVNum = DefinitionKey,
        DeliveryOperationId = operation
    };

    private static void RunFoundation10SocialEquipmentScenarios()
    {
        using var primary = new PlayerDaoScope(CreateContext);
        using var secondary = new PlayerDaoScope(CreateSecondaryDefinitionContext);

        var family = SocialFamily("primary-family", 12);
        var secondFamily = SocialFamily("secondary-family", 23);
        Equal(SaveResult.Inserted, primary.Families.InsertOrUpdate(ref family), "family insert");
        Equal(SaveResult.Inserted, secondary.Families.InsertOrUpdate(ref secondFamily), "secondary family insert");
        Check(family.FamilyId > 0 && family.FamilyId == secondFamily.FamilyId, "same family key in private catalogs");
        family.FamilyExperience = 15;
        Equal(SaveResult.Updated, primary.Families.InsertOrUpdate(ref family), "family update");
        var member = new FamilyCharacterDTO { FamilyId = family.FamilyId, CharacterId = ids[0],
            Authority = FamilyAuthority.Head, DailyMessage = "fixture member", Experience = 8 };
        Equal(SaveResult.Inserted, primary.FamilyCharacters.InsertOrUpdate(ref member), "family member insert");
        member.Experience = 11;
        Equal(SaveResult.Updated, primary.FamilyCharacters.InsertOrUpdate(ref member), "family member update");
        var duplicate = new FamilyCharacterDTO { FamilyId = family.FamilyId, CharacterId = ids[0] };
        Equal(SaveResult.Error, primary.FamilyCharacters.InsertOrUpdate(ref duplicate), "duplicate membership refused");
        var wrongOwner = new FamilyCharacterDTO { FamilyCharacterId = member.FamilyCharacterId,
            FamilyId = family.FamilyId, CharacterId = ids[1] };
        Equal(SaveResult.Error, primary.FamilyCharacters.InsertOrUpdate(ref wrongOwner), "membership identity ownership");
        var scratchMember = new FamilyCharacterDTO { FamilyId = family.FamilyId, CharacterId = ids[1],
            Authority = FamilyAuthority.Member };
        Equal(SaveResult.Inserted, primary.FamilyCharacters.InsertOrUpdate(ref scratchMember), "scratch membership");
        Equal(DeleteResult.Deleted, primary.FamilyCharacters.Delete(ids[1]), "scratch membership delete");
        Equal(DeleteResult.NotFound, primary.FamilyCharacters.Delete(ids[1]), "absent membership delete");
        var log = new FamilyLogDTO { FamilyId = family.FamilyId, FamilyLogData = "fixture",
            FamilyLogType = FamilyLogType.FamilyXP, Timestamp = SocialFixtureDate };
        Equal(SaveResult.Inserted, primary.FamilyLogs.InsertOrUpdate(ref log), "family log insert");
        log.FamilyLogData = "fixture updated";
        Equal(SaveResult.Updated, primary.FamilyLogs.InsertOrUpdate(ref log), "family log update");
        var scratchFamily = SocialFamily("scratch-family", 0);
        Equal(SaveResult.Inserted, primary.Families.InsertOrUpdate(ref scratchFamily), "scratch family");
        Equal(DeleteResult.Deleted, primary.Families.Delete(scratchFamily.FamilyId), "scratch family delete");
        Equal(DeleteResult.NotFound, primary.Families.Delete(scratchFamily.FamilyId), "absent family delete");
        Equal(DeleteResult.NotFound, primary.FamilyLogs.Delete(long.MaxValue), "absent family log delete");
        Pass("Foundation 10 scoped families, membership identity and durable family log");

        // A normal message can exist without the optional ledger; a tracked delivery may not.
        var ordinary = SocialMail();
        ordinary.AttachmentVNum = null;
        ordinary.AttachmentAmount = 0;
        Equal(SaveResult.Inserted, primary.Mail.InsertOrUpdate(ref ordinary), "ordinary message insert");
        Check(primary.Mail.LoadById(ordinary.MailId)?.Title == ordinary.Title, "ordinary read without ledger");
        var blocked = SocialMail(SocialDeliveryOperation);
        Equal(SaveResult.Error, primary.Mail.InsertOrUpdate(ref blocked), "missing delivery ledger fails closed");
        Equal(1, primary.Mail.LoadAll().Count(), "missing ledger did not issue reward");
        var migration = File.ReadAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "MailDeliveryOperation.sql"));
        Execute(migration);
        Execute(migration); // Existing production migration is deliberately idempotent.

        var deliveries = Race<long>(
            () => { var dto = SocialMail(SocialDeliveryOperation);
                return primary.Mail.InsertOrUpdate(ref dto) == SaveResult.Error ? 0 : dto.MailId; },
            () => { var dto = SocialMail(SocialDeliveryOperation);
                return primary.Mail.InsertOrUpdate(ref dto) == SaveResult.Error ? 0 : dto.MailId; });
        Check(deliveries[0] > 0 && deliveries[0] == deliveries[1], "same operation creates exactly one mail");
        var deliveryId = deliveries[0];
        var delivered = primary.Mail.LoadById(deliveryId);
        Check(delivered != null && delivered.DeliveryOperationId == SocialDeliveryOperation &&
            delivered.AttachmentVNum == DefinitionKey && delivered.ReceiverId == ids[1], "delivery metadata");
        var conflict = SocialMail(SocialDeliveryOperation);
        conflict.ReceiverId = ids[2];
        Equal(SaveResult.Error, primary.Mail.InsertOrUpdate(ref conflict), "operation recipient mismatch rejected");
        Equal(2, primary.Mail.LoadSentToCharacterAsync(ids[1]).GetAwaiter().GetResult().Count(),
            "receiver mailbox and metadata (materialized SQL read)");
        Check(!primary.Mail.LoadSentToCharacterAsync(ids[2]).GetAwaiter().GetResult().Any(), "no conflicting delivery");
        var senderCopy = SocialMail(SocialDeliveryOperation);
        senderCopy.IsSenderCopy = true;
        Check(primary.Mail.InsertOrUpdate(ref senderCopy) != SaveResult.Error &&
            senderCopy.MailId != deliveryId && primary.Mail.LoadSentByCharacter(ids[0]).Count() == 1,
            "sender and receiver copies are separate idempotency keys");
        // Only the existing mark/ledger API is tested: no item is granted or consumed.
        primary.Mail.MarkDeliveryClaimed(deliveryId, Id(8));
        primary.Mail.MarkDeliveryClaimed(deliveryId, Id(6));
        Equal(Id(8), (Guid)Scalar("SELECT ClaimItemInstanceId FROM dbo.MailDeliveryOperation WHERE MailId=@id",
            new SqlParameter("@id", deliveryId)), "claim marker is first-write-wins");
        Equal(DeleteResult.Deleted, primary.Mail.DeleteById(deliveryId), "consumed message removed");
        var retry = SocialMail(SocialDeliveryOperation);
        Check(primary.Mail.InsertOrUpdate(ref retry) != SaveResult.Error && retry.MailId == deliveryId &&
            primary.Mail.LoadById(deliveryId) == null, "retry does not recreate consumed parcel");
        Equal(DeleteResult.Deleted, primary.Mail.DeleteById(senderCopy.MailId), "sender copy removed");
        ordinary.IsOpened = true;
        Equal(SaveResult.Updated, primary.Mail.InsertOrUpdate(ref ordinary), "regular message update");
        Pass("Foundation 10 real mail ledger, fail-closed missing schema, concurrent retry and claim marker");

        long sellerAccount;
        using (var context = CreateContext())
            sellerAccount = context.Character.Find(ids[0]).AccountId;
        var listing = new BazaarItemDTO { AccountId = sellerAccount, SellerId = ids[0], ItemInstanceId = Id(8),
            Amount = 1, Price = 15, DateStart = SocialFixtureDate, Duration = 1,
            RegistrationIP = "127.0.0.1", CurrentIp = "127.0.0.1" };
        Equal(SaveResult.Inserted, primary.BazaarItems.InsertOrUpdate(ref listing), "synthetic listing");
        listing.Price = 21;
        Equal(SaveResult.Updated, primary.BazaarItems.InsertOrUpdate(ref listing), "listing price update");
        var moved = new BazaarItemDTO { BazaarItemId = listing.BazaarItemId, AccountId = sellerAccount,
            SellerId = ids[1], ItemInstanceId = listing.ItemInstanceId, DateStart = SocialFixtureDate };
        Equal(SaveResult.Error, primary.BazaarItems.InsertOrUpdate(ref moved), "listing seller identity unchanged");
        var oldListing = new BazaarItemDTO { AccountId = sellerAccount, SellerId = ids[0],
            ItemInstanceId = Id(1), Amount = 1, Price = 2, DateStart = new DateTime(2000, 1, 1), Duration = 1 };
        Equal(SaveResult.Inserted, primary.BazaarItems.InsertOrUpdate(ref oldListing), "expired listing fixture");
        primary.BazaarItems.RemoveOutDated();
        Check(primary.BazaarItems.LoadById(oldListing.BazaarItemId) == null &&
            primary.BazaarItems.LoadById(listing.BazaarItemId)?.Price == 21, "expiry retains live listing");
        Equal(DeleteResult.NotFound, primary.BazaarItems.Delete(oldListing.BazaarItemId), "absent listing");
        Pass("Foundation 10 bazaar projections, expiry and identity; no purchase or item transfer");

        var serial = Serial(8);
        var otherSerial = Serial(6);
        var shell = new ShellEffectDTO { EquipmentSerialId = serial, Effect = 1, Value = 5, Type = 2, Upgrade = 3 };
        Check(primary.ShellEffects.InsertOrUpdate(shell) != null && shell.ShellEffectId > 0, "shell identity");
        shell.Value = 7;
        var runeShell = new ShellEffectDTO { IsRune = true, Effect = 3, Value = 8 };
        primary.ShellEffects.InsertOrUpdateFromListAsync(new List<ShellEffectDTO> { shell, runeShell }, serial)
            .GetAwaiter().GetResult();
        Check(runeShell.ShellEffectId > 0 && runeShell.EquipmentSerialId == serial, "async shell batch identity");
        var invalidShell = new ShellEffectDTO { ShellEffectId = shell.ShellEffectId, EquipmentSerialId = otherSerial, Value = 99 };
        Check(primary.ShellEffects.InsertOrUpdate(invalidShell) == null, "cross-equipment shell update rejected");
        var uncommittedShell = new ShellEffectDTO { Effect = 2, Value = 3 };
        try
        {
            primary.ShellEffects.InsertOrUpdateFromList(new List<ShellEffectDTO> { uncommittedShell, shell }, otherSerial);
            throw new Exception("invalid shell batch reported success");
        }
        catch (InvalidOperationException) { }
        Check(uncommittedShell.ShellEffectId == 0 && !primary.ShellEffects.LoadByEquipmentSerialId(otherSerial, false).Any(),
            "rejected shell batch leaves no partial insert");

        var cellon = new CellonOptionDTO { EquipmentSerialId = serial, Level = 2, Type = CellonOptionType.HPMax, Value = 7 };
        Check(primary.CellonOptions.InsertOrUpdate(cellon) != null && cellon.CellonOptionId > 0, "cellon identity");
        cellon.Value = 9;
        var cellon2 = new CellonOptionDTO { Type = CellonOptionType.MPMax, Level = 1, Value = 4 };
        primary.CellonOptions.InsertOrUpdateFromListAsync(new List<CellonOptionDTO> { cellon, cellon2 }, serial)
            .GetAwaiter().GetResult();
        var uncommittedCellon = new CellonOptionDTO { Value = 2 };
        try
        {
            primary.CellonOptions.InsertOrUpdateFromList(new List<CellonOptionDTO> { uncommittedCellon, cellon }, otherSerial);
            throw new Exception("invalid cellon batch reported success");
        }
        catch (InvalidOperationException) { }
        Check(uncommittedCellon.CellonOptionId == 0 && !primary.CellonOptions.GetOptionsByWearableInstanceId(otherSerial).Any(),
            "rejected cellon batch leaves no partial insert");

        var rune = new RuneEffectDTO { EquipmentSerialId = serial, Type = (BCardType.CardType)200,
            SubType = 201, FirstData = -2, SecondData = 3, ThirdData = 4, IsPower = true };
        Check(primary.RuneEffects.InsertOrUpdate(rune) != null && rune.RuneEffectId > 0, "rune identity");
        rune.FirstData = -7;
        var rune2 = new RuneEffectDTO { Type = (BCardType.CardType)200, SubType = 202, FirstData = 5 };
        primary.RuneEffects.InsertOrUpdateFromList(new List<RuneEffectDTO> { rune, rune2 }, serial);
        var uncommittedRune = new RuneEffectDTO { SubType = 203 };
        try
        {
            primary.RuneEffects.InsertOrUpdateFromList(new List<RuneEffectDTO> { uncommittedRune, rune }, otherSerial);
            throw new Exception("invalid rune batch reported success");
        }
        catch (InvalidOperationException) { }
        Check(uncommittedRune.RuneEffectId == 0 && !primary.RuneEffects.LoadByEquipmentSerialId(otherSerial).Any(),
            "rejected rune batch leaves no partial insert");
        Pass("Foundation 10 shell/cellon/rune batch persistence, signed fields and serial ownership");
        VerifyFoundation10SocialEquipmentScenarios();
        var retained = secondary.ShellEffects;
        secondary.Dispose();
        ExpectDisposed(() => retained.LoadByEquipmentSerialId(serial, false).ToList(), "disposed equipment scope");
    }

    private static void VerifyFoundation10SocialEquipmentScenarios()
    {
        using var primary = new PlayerDaoScope(CreateContext);
        using var secondary = new PlayerDaoScope(CreateSecondaryDefinitionContext);
        var family = primary.Families.LoadByName("primary-family");
        Check(family != null && family.FamilyExperience == 15 && family.ManagerCanInvite && family.FamilySkill1 == 1 &&
            family.FamilySkill2 == 2 && family.FamilySkill3 == 3 && family.FamilySkill4 == 4 &&
            family.FamilySkill5 == 5 && family.FamilySkill6 == 6 && family.FamilySkill7 == 7 &&
            primary.Families.LoadById(family.FamilyId)?.Name == family.Name &&
            primary.Families.LoadByCharacterId(ids[0])?.FamilyId == family.FamilyId, "recovered family fields");
        var member = primary.FamilyCharacters.LoadByFamilyId(family.FamilyId).Single();
        Check(member.CharacterId == ids[0] && member.Experience == 11 &&
            primary.FamilyCharacters.LoadById(member.FamilyCharacterId)?.CharacterId == ids[0] &&
            primary.FamilyCharacters.LoadByCharacterId(ids[1]) == null, "recovered member and ownership");
        Check(primary.FamilyLogs.LoadByFamilyId(family.FamilyId).Single().FamilyLogData == "fixture updated" &&
            secondary.Families.LoadById(family.FamilyId)?.Name == "secondary-family" &&
            !secondary.FamilyCharacters.LoadByFamilyId(family.FamilyId).Any(), "family catalog isolation");
        Check(primary.Mail.LoadAll().Single().IsOpened && !secondary.Mail.LoadAll().Any(),
            "ordinary mail persists, consumed copies remain absent");
        Equal(2, Convert.ToInt32(Scalar("SELECT COUNT(*) FROM dbo.MailDeliveryOperation WHERE OperationId=@id",
            new SqlParameter("@id", SocialDeliveryOperation))), "exact durable mail operation rows");
        var receiverMail = Convert.ToInt64(Scalar("SELECT MailId FROM dbo.MailDeliveryOperation WHERE OperationId=@id AND IsSenderCopy=0",
            new SqlParameter("@id", SocialDeliveryOperation)));
        var replay = SocialMail(SocialDeliveryOperation);
        Check(primary.Mail.InsertOrUpdate(ref replay) != SaveResult.Error &&
            replay.MailId == receiverMail && primary.Mail.LoadById(receiverMail) == null, "durable replay cannot recreate parcel");
        var listing = primary.BazaarItems.LoadByCharacterId(ids[0]).Single();
        var hydrated = primary.BazaarItems.LoadAllHydrated().Single();
        Check(listing.Price == 21 && listing.ItemInstanceId == Id(8) && hydrated.BazaarItem.BazaarItemId == listing.BazaarItemId &&
            hydrated.ItemInstance?.Id == Id(8) && hydrated.OwnerName == Names[0] &&
            !secondary.BazaarItems.LoadAll().Any(), "recovered detached bazaar projection");
        var serial = Serial(8);
        Check(primary.ShellEffects.LoadByEquipmentSerialId(serial, false).Single().Value == 7 &&
            primary.ShellEffects.LoadByEquipmentSerialId(serial, true).Single().Value == 8, "recovered shell and rune partition");
        Check(primary.CellonOptions.GetOptionsByWearableInstanceId(serial).Count() == 2 &&
            primary.CellonOptions.GetOptionsByWearableInstanceId(serial).Single(x => x.Type == CellonOptionType.HPMax).Value == 9,
            "recovered cellon fields");
        var rune = primary.RuneEffects.LoadByEquipmentSerialId(serial).Single(x => x.SubType == 201);
        Check(rune.FirstData == -7 && rune.SecondData == 3 && rune.ThirdData == 4 && rune.IsPower &&
            primary.RuneEffects.LoadByEquipmentSerialId(serial).Count() == 2, "recovered rune fields");
        Check(!secondary.ShellEffects.LoadByEquipmentSerialId(serial, false).Any() &&
            !secondary.CellonOptions.GetOptionsByWearableInstanceId(serial).Any() &&
            !secondary.RuneEffects.LoadByEquipmentSerialId(serial).Any(), "effects isolated between catalogs");
        Pass("Foundation 10 fresh scopes recover family, durable mail ledger, bazaar and equipment fields");
    }
}
#endif
