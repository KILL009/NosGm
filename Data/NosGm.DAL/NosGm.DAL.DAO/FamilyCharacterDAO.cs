using NosGm.Core;
using NosGm.DAL.EF;
using NosGm.DAL.EF.Helpers;
using NosGm.DAL.Interface;
using NosGm.Data;
using NosGm.Data.Enums;
using NosGm.Mapper.Mappers;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Data;
using System.Data.SqlClient;
using NosGm.Domain;

namespace NosGm.DAL.DAO
{
    public class FamilyCharacterDAO : IFamilyCharacterDAO
    {
        #region Methods

        public DeleteResult Delete(long characterId)
        {
            try
            {
                using (var context = DataAccessHelper.CreateContext())
                using (var transaction = context.Database.BeginTransaction(IsolationLevel.Serializable))
                {
                    var familyCharacter = context.FamilyCharacter.FirstOrDefault(c => c.CharacterId == characterId);

                    if (familyCharacter == null) return DeleteResult.NotFound;
                    if (!LockFamily(context, familyCharacter.FamilyId) ||
                        familyCharacter.Authority == FamilyAuthority.Head ||
                        context.ItemInstance.Any(i => i.CharacterId == characterId &&
                            i.Type == InventoryType.FamilyWareHouse)) return DeleteResult.Error;

                    context.FamilyCharacter.Remove(familyCharacter);
                    context.SaveChanges();
                    transaction.Commit();

                    return DeleteResult.Deleted;
                }
            }
            catch (Exception e)
            {
                Logger.Error(
                    string.Format(Language.Instance.GetMessageFromKey("DELETE_FAMILYCHARACTER_ERROR"), e.Message), e);
                return DeleteResult.Error;
            }
        }

        public SaveResult InsertOrUpdate(ref FamilyCharacterDTO character)
        {
            try
            {
                using (var context = DataAccessHelper.CreateContext())
                using (var transaction = context.Database.BeginTransaction(IsolationLevel.Serializable))
                {
                    if (character == null) return SaveResult.Error;
                    long familyId = character.FamilyId;
                    if (!LockFamily(context, familyId)) return SaveResult.Error;
                    var familyCharacterId = character.FamilyCharacterId;
                    var entity =
                        context.FamilyCharacter.FirstOrDefault(c => c.FamilyCharacterId.Equals(familyCharacterId));

                    if (entity == null)
                    {
                        if (character.Authority == FamilyAuthority.Head &&
                            context.FamilyCharacter.Any(f => f.FamilyId == familyId && f.Authority == FamilyAuthority.Head))
                            return SaveResult.Error;
                        character = insert(character, context);
                        if (character == null) return SaveResult.Error;
                        transaction.Commit();
                        return SaveResult.Inserted;
                    }

                    if (entity.FamilyId != character.FamilyId || entity.CharacterId != character.CharacterId ||
                        (entity.Authority != character.Authority &&
                         (entity.Authority == FamilyAuthority.Head || character.Authority == FamilyAuthority.Head)))
                        return SaveResult.Error;
                    character = update(entity, character, context);
                    if (character == null) return SaveResult.Error;
                    transaction.Commit();
                    return SaveResult.Updated;
                }
            }
            catch (Exception e)
            {
                Logger.Error(string.Format(Language.Instance.GetMessageFromKey("INSERT_ERROR"), character, e.Message),
                    e);
                return SaveResult.Error;
            }
        }

        public FamilyCharacterDTO LoadByCharacterId(long characterId)
        {
            try
            {
                using (var context = DataAccessHelper.CreateContext())
                {
                    var dto = new FamilyCharacterDTO();
                    if (FamilyCharacterMapper.ToFamilyCharacterDTO(
                        context.FamilyCharacter.FirstOrDefault(c => c.CharacterId == characterId), dto)) return dto;

                    return null;
                }
            }
            catch (Exception e)
            {
                Logger.Error(e);
                return null;
            }
        }

        public IList<FamilyCharacterDTO> LoadByFamilyId(long familyId)
        {
            using (var context = DataAccessHelper.CreateContext())
            {
                var result = new List<FamilyCharacterDTO>();
                foreach (var entity in context.FamilyCharacter.Where(fc => fc.FamilyId.Equals(familyId)))
                {
                    var dto = new FamilyCharacterDTO();
                    FamilyCharacterMapper.ToFamilyCharacterDTO(entity, dto);
                    result.Add(dto);
                }

                return result;
            }
        }

        public FamilyCharacterDTO LoadById(long familyCharacterId)
        {
            try
            {
                using (var context = DataAccessHelper.CreateContext())
                {
                    var dto = new FamilyCharacterDTO();
                    if (FamilyCharacterMapper.ToFamilyCharacterDTO(
                        context.FamilyCharacter.FirstOrDefault(c => c.FamilyCharacterId.Equals(familyCharacterId)),
                        dto)) return dto;

                    return null;
                }
            }
            catch (Exception e)
            {
                Logger.Error(e);
                return null;
            }
        }

        private static bool LockFamily(NosGmContext context, long familyId)
        {
            return context.Database.SqlQuery<long>(
                "SELECT FamilyId FROM dbo.Family WITH (UPDLOCK,HOLDLOCK) WHERE FamilyId=@id",
                new SqlParameter("@id", familyId)).Any();
        }

        public IList<ItemInstanceDTO> DepositWarehouse(long familyId, long actorId, long sessionEpoch,
            Guid sourceId, string beforeVersion, short amount, short destinationSlot)
        {
            if (familyId <= 0 || actorId <= 0 || sourceId == Guid.Empty ||
                string.IsNullOrEmpty(beforeVersion) || amount <= 0 || destinationSlot < 0)
                return null;
            try
            {
                using (var context = DataAccessHelper.CreateContext())
                using (var transaction = context.Database.BeginTransaction(IsolationLevel.Serializable))
                {
                    if (!CharacterDAO.IsEconomySessionCurrent(context, actorId, sessionEpoch) ||
                        !LockFamily(context, familyId)) return null;
                    var family = context.Family.SingleOrDefault(f => f.FamilyId == familyId);
                    var member = context.FamilyCharacter.SingleOrDefault(f => f.FamilyId == familyId && f.CharacterId == actorId);
                    var head = context.FamilyCharacter.SingleOrDefault(f => f.FamilyId == familyId && f.Authority == FamilyAuthority.Head);
                    if (family == null || member == null || head == null || destinationSlot >= family.WarehouseSize)
                        return null;
                    if ((member.Authority == FamilyAuthority.Member && family.MemberAuthorityType == FamilyAuthorityType.NONE) ||
                        (member.Authority == FamilyAuthority.Familykeeper && family.ManagerAuthorityType == FamilyAuthorityType.NONE))
                        return null;

                    context.Database.SqlQuery<Guid>(
                        "SELECT Id FROM dbo.ItemInstance WITH (UPDLOCK,HOLDLOCK) WHERE Id=@id",
                        new SqlParameter("@id", sourceId)).ToList();
                    var source = context.ItemInstance.SingleOrDefault(i => i.Id == sourceId);
                    if (source == null || source.CharacterId != actorId || source.Amount < amount ||
                        (source.Type != InventoryType.Main && source.Type != InventoryType.Etc &&
                         source.Type != InventoryType.Equipment) ||
                        !string.Equals(beforeVersion, ItemInstanceMapper.CaptureVersion(source), StringComparison.Ordinal))
                        return null;
                    var definition = context.Item.SingleOrDefault(i => i.VNum == source.ItemVNum);
                    if (definition == null || !definition.IsTradable ||
                        (source.BoundCharacterId.HasValue && definition.ItemType != (byte)ItemType.Armor &&
                         definition.ItemType != (byte)ItemType.Weapon) ||
                        source.ItemDeleteTime.HasValue ||
                        (source.Type == InventoryType.Equipment && source.Amount != amount))
                        return null;
                    // Empty-slot deposit only. Never overwrite/swap another
                    // member's stash using a stale cache of the family.
                    if (context.ItemInstance.Any(i => i.CharacterId == head.CharacterId &&
                        i.Type == InventoryType.FamilyWareHouse && i.Slot == destinationSlot))
                        return null;
                    ItemInstance destination = source;
                    if (source.Amount != amount)
                    {
                        var split = new ItemInstanceDTO();
                        if (!ItemInstanceMapper.ToItemInstanceDTO(source, split)) return null;
                        split.Id = Guid.NewGuid();
                        split.Amount = amount;
                        split.EquipmentSerialId = Guid.NewGuid();
                        destination = new ItemInstance();
                        if (!ItemInstanceMapper.ToItemInstance(split, destination)) return null;
                        context.ItemInstance.Add(destination);
                        source.Amount -= amount;
                    }
                    destination.CharacterId = head.CharacterId;
                    destination.Type = InventoryType.FamilyWareHouse;
                    destination.Slot = destinationSlot;
                    context.SaveChanges();
                    var results = new List<ItemInstanceDTO>();
                    foreach (var row in new[] { source, destination }.Distinct())
                    {
                        context.Entry(row).Reload();
                        var dto = new ItemInstanceDTO();
                        if (!ItemInstanceMapper.ToItemInstanceDTO(row, dto)) return null;
                        results.Add(dto);
                    }
                    transaction.Commit();
                    return results;
                }
            }
            catch (Exception ex)
            {
                Logger.Error("Atomic family deposit failed for family " + familyId, ex);
                return null;
            }
        }

        public IList<ItemInstanceDTO> WithdrawWarehouse(long familyId, long actorId, long sessionEpoch,
            Guid sourceId, string beforeVersion, short amount, short destinationSlot)
        {
            if (familyId <= 0 || actorId <= 0 || sourceId == Guid.Empty ||
                string.IsNullOrEmpty(beforeVersion) || amount <= 0 ||
                destinationSlot < 0 || destinationSlot >= 48)
                return null;
            try
            {
                using (var context = DataAccessHelper.CreateContext())
                using (var transaction = context.Database.BeginTransaction(IsolationLevel.Serializable))
                {
                    if (!CharacterDAO.IsEconomySessionCurrent(context, actorId, sessionEpoch) ||
                        !LockFamily(context, familyId)) return null;
                    var family = context.Family.SingleOrDefault(f => f.FamilyId == familyId);
                    var member = context.FamilyCharacter.SingleOrDefault(f => f.FamilyId == familyId && f.CharacterId == actorId);
                    var head = context.FamilyCharacter.SingleOrDefault(f => f.FamilyId == familyId && f.Authority == FamilyAuthority.Head);
                    if (family == null || member == null || head == null ||
                        (member.Authority == FamilyAuthority.Member && family.MemberAuthorityType != FamilyAuthorityType.ALL) ||
                        (member.Authority == FamilyAuthority.Familykeeper && family.ManagerAuthorityType != FamilyAuthorityType.ALL))
                        return null;
                    if (!context.Database.SqlQuery<long>(
                        "SELECT CharacterId FROM dbo.[Character] WITH (UPDLOCK,HOLDLOCK) WHERE CharacterId=@id",
                        new SqlParameter("@id", actorId)).Any()) return null;
                    context.Database.SqlQuery<Guid>(
                        "SELECT Id FROM dbo.ItemInstance WITH (UPDLOCK,HOLDLOCK) WHERE Id=@id",
                        new SqlParameter("@id", sourceId)).ToList();
                    var source = context.ItemInstance.SingleOrDefault(i => i.Id == sourceId);
                    if (source == null || source.CharacterId != head.CharacterId ||
                        source.Type != InventoryType.FamilyWareHouse || source.Amount < amount ||
                        !string.Equals(beforeVersion, ItemInstanceMapper.CaptureVersion(source), StringComparison.Ordinal))
                        return null;
                    var definition = context.Item.SingleOrDefault(i => i.VNum == source.ItemVNum);
                    if (definition == null || !definition.IsTradable || source.BoundCharacterId.HasValue ||
                        source.ItemDeleteTime.HasValue) return null;
                    var destinationType = (InventoryType)definition.Type;
                    if ((destinationType != InventoryType.Main && destinationType != InventoryType.Etc &&
                         destinationType != InventoryType.Equipment) ||
                        (destinationType == InventoryType.Equipment && source.Amount != amount) ||
                        context.ItemInstance.Any(i => i.CharacterId == actorId && i.Type == destinationType &&
                            i.Slot == destinationSlot)) return null;
                    ItemInstance destination = source;
                    if (source.Amount != amount)
                    {
                        var split = new ItemInstanceDTO();
                        if (!ItemInstanceMapper.ToItemInstanceDTO(source, split)) return null;
                        split.Id = Guid.NewGuid();
                        split.Amount = amount;
                        split.EquipmentSerialId = Guid.NewGuid();
                        destination = new ItemInstance();
                        if (!ItemInstanceMapper.ToItemInstance(split, destination)) return null;
                        context.ItemInstance.Add(destination);
                        source.Amount -= amount;
                    }
                    destination.CharacterId = actorId;
                    destination.Type = destinationType;
                    destination.Slot = destinationSlot;
                    context.SaveChanges();
                    var result = new List<ItemInstanceDTO>();
                    foreach (var row in new[] { source, destination }.Distinct())
                    {
                        context.Entry(row).Reload();
                        var dto = new ItemInstanceDTO();
                        if (!ItemInstanceMapper.ToItemInstanceDTO(row, dto)) return null;
                        result.Add(dto);
                    }
                    transaction.Commit();
                    return result;
                }
            }
            catch (Exception ex)
            {
                Logger.Error("Atomic family withdrawal failed for family " + familyId, ex);
                return null;
            }
        }

        public bool TransferHeadAndWarehouse(long familyId, long actorId, long sessionEpoch, long targetId)
        {
            if (familyId <= 0 || actorId <= 0 || targetId <= 0 || actorId == targetId)
                return false;
            try
            {
                using (var context = DataAccessHelper.CreateContext())
                using (var transaction = context.Database.BeginTransaction(IsolationLevel.Serializable))
                {
                    if (!CharacterDAO.IsEconomySessionCurrent(context, actorId, sessionEpoch) ||
                        !LockFamily(context, familyId)) return false;
                    var members = context.FamilyCharacter.Where(f => f.FamilyId == familyId).ToList();
                    var head = members.SingleOrDefault(f => f.Authority == FamilyAuthority.Head);
                    var target = members.SingleOrDefault(f => f.CharacterId == targetId);
                    if (head == null || head.CharacterId != actorId || target == null ||
                        target.Authority != FamilyAuthority.Familydeputy ||
                        context.ItemInstance.Any(i => i.CharacterId == targetId && i.Type == InventoryType.FamilyWareHouse))
                        return false;
                    foreach (var row in context.ItemInstance.Where(i => i.CharacterId == actorId &&
                        i.Type == InventoryType.FamilyWareHouse).ToList())
                        row.CharacterId = targetId;
                    head.Authority = FamilyAuthority.Familydeputy;
                    target.Authority = FamilyAuthority.Head;
                    context.SaveChanges();
                    transaction.Commit();
                    return true;
                }
            }
            catch (Exception ex)
            {
                Logger.Error("Atomic family leadership transfer failed for family " + familyId, ex);
                return false;
            }
        }

        private static FamilyCharacterDTO insert(FamilyCharacterDTO character, NosGmContext context)
        {
            var entity = new FamilyCharacter();
            FamilyCharacterMapper.ToFamilyCharacter(character, entity);
            context.FamilyCharacter.Add(entity);
            context.SaveChanges();
            if (FamilyCharacterMapper.ToFamilyCharacterDTO(entity, character)) return character;

            return null;
        }

        private static FamilyCharacterDTO update(FamilyCharacter entity, FamilyCharacterDTO character,
            NosGmContext context)
        {
            if (entity != null)
            {
                FamilyCharacterMapper.ToFamilyCharacter(character, entity);
                context.SaveChanges();
            }

            if (FamilyCharacterMapper.ToFamilyCharacterDTO(entity, character)) return character;

            return null;
        }

        #endregion
    }
}