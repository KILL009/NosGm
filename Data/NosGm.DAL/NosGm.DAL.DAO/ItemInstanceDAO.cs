using System.Data.Entity;
using NosGm.Core;
using NosGm.DAL.EF;
using NosGm.DAL.EF.Helpers;
using NosGm.DAL.Interface;
using NosGm.Data;
using NosGm.Data.Enums;
using NosGm.Domain;
using NosGm.Mapper.Mappers;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Data;
using System.Data.SqlClient;
using System.Threading.Tasks;

namespace NosGm.DAL.DAO
{
    public class ItemInstanceDAO : IItemInstanceDAO
    {
        #region Methods

        public virtual DeleteResult Delete(Guid id)
        {
            try
            {
                using (var context = DataAccessHelper.CreateContext())
                using (var transaction = context.Database.BeginTransaction(IsolationLevel.Serializable))
                {
                    context.Database.SqlQuery<Guid>(
                        "SELECT Id FROM dbo.ItemInstance WITH (UPDLOCK,HOLDLOCK) WHERE Id=@id",
                        new SqlParameter("@id",id)).ToList();
                    var entity = context.Set<ItemInstance>().FirstOrDefault(i => i.Id == id);
                    if (entity == null) return DeleteResult.NotFound;
                    if (entity.Type == InventoryType.FamilyWareHouse || entity.Type == InventoryType.Bazaar ||
                        !CharacterDAO.IsEconomySessionCurrent(context, entity.CharacterId, 0))
                        return DeleteResult.Error;
                    context.Set<ItemInstance>().Remove(entity);
                    context.SaveChanges();
                    transaction.Commit();
                    return DeleteResult.Deleted;
                }
            }
            catch (Exception e)
            {
                Logger.Log.Error("Delete", e);
                return DeleteResult.Error;
            }
        }

        public DeleteResult DeleteFromSlotAndType(long characterId, short slot, InventoryType type)
        {
            try
            {
                var dto = LoadBySlotAndType(characterId, slot, type);
                if (dto != null) return Delete(dto.Id);

                return DeleteResult.Unknown;
            }
            catch (Exception e)
            {
                Logger.Error($"characterId: {characterId} slot: {slot} type: {type}", e);
                return DeleteResult.Error;
            }
        }

        public DeleteResult DeleteGuidList(IEnumerable<Guid> guids)
        {
            if (guids == null) return DeleteResult.Error;
            try
            {
                using (var context = DataAccessHelper.CreateContext())
                using (var transaction = context.Database.BeginTransaction(IsolationLevel.Serializable))
                {
                    foreach (var id in guids.Distinct().OrderBy(x => x))
                    {
                        context.Database.SqlQuery<Guid>(
                            "SELECT Id FROM dbo.ItemInstance WITH (UPDLOCK,HOLDLOCK) WHERE Id=@id",
                            new SqlParameter("@id",id)).ToList();
                        var entity = context.ItemInstance.FirstOrDefault(i => i.Id == id);
                        if (entity == null) continue;
                        if (entity.Type == InventoryType.FamilyWareHouse || entity.Type == InventoryType.Bazaar ||
                            !CharacterDAO.IsEconomySessionCurrent(context, entity.CharacterId, 0))
                            return DeleteResult.Error;
                        context.ItemInstance.Remove(entity);
                    }
                    context.SaveChanges();
                    transaction.Commit();
                    return DeleteResult.Deleted;
                }
            }
            catch (Exception ex)
            {
                Logger.Error("Atomic legacy item deletion rejected.",ex);
                return DeleteResult.Error;
            }
        }

        public IEnumerable<ItemInstanceDTO> InsertOrUpdate(IEnumerable<ItemInstanceDTO> dtos)
        {
            try
            {
                IList<ItemInstanceDTO> results = new List<ItemInstanceDTO>();
                foreach (var dto in dtos) results.Add(InsertOrUpdate(dto, 0));

                return results;
            }
            catch (Exception e)
            {
                Logger.Error($"Message: {e.Message}", e);
                return Enumerable.Empty<ItemInstanceDTO>();
            }
        }

        public ItemInstanceDTO InsertOrUpdate(ItemInstanceDTO dto, long characterId)
        {
            try
            {
                using (var context = DataAccessHelper.CreateContext())
                {
                    if (characterId != 0)
                    {
                        dto.CharacterId = characterId;
                    }
                    return InsertOrUpdate(context, dto);
                }
            }
            catch (Exception e)
            {
                Logger.Error($"Message: {e.Message}", e);
                return null;
            }
        }

        public SaveResult InsertOrUpdateFromList(IEnumerable<ItemInstanceDTO> items)
        {
            return InsertOrUpdateFromListAsync(items).ConfigureAwait(false).GetAwaiter().GetResult();
        }

        public IEnumerable<ItemInstanceDTO> LoadByCharacterId(long characterId)
        {
            using (var context = DataAccessHelper.CreateContext())
            {
                var result = new List<ItemInstanceDTO>();
                foreach (var itemInstance in context.ItemInstance.AsNoTracking().Where(i => i.CharacterId.Equals(characterId)))
                {
                    var output = new ItemInstanceDTO();
                    map(itemInstance, output);
                    result.Add(output);
                }

                return result;
            }
        }

        public ItemInstanceDTO LoadById(Guid id)
        {
            using (var context = DataAccessHelper.CreateContext())
            {
                var ItemInstanceDTO = new ItemInstanceDTO();
                if (map(context.ItemInstance.AsNoTracking().FirstOrDefault(i => i.Id.Equals(id)), ItemInstanceDTO))
                    return ItemInstanceDTO;

                return null;
            }
        }

        public ItemInstanceDTO LoadBySlotAndType(long characterId, short slot, InventoryType type)
        {
            try
            {
                using (var context = DataAccessHelper.CreateContext())
                {
                    var entity = context.ItemInstance.AsNoTracking().FirstOrDefault(i =>
                        i.CharacterId == characterId && i.Slot == slot && i.Type == type);
                    var output = new ItemInstanceDTO();
                    if (map(entity, output)) return output;

                    return null;
                }
            }
            catch (Exception e)
            {
                Logger.Error(e);
                return null;
            }
        }

        public IEnumerable<ItemInstanceDTO> LoadByType(long characterId, InventoryType type)
        {
            using (var context = DataAccessHelper.CreateContext())
            {
                var result = new List<ItemInstanceDTO>();
                foreach (var itemInstance in context.ItemInstance.AsNoTracking().Where(i =>
                    i.CharacterId == characterId && i.Type == type))
                {
                    var output = new ItemInstanceDTO();
                    map(itemInstance, output);
                    result.Add(output);
                }

                return result;
            }
        }

        public IList<Guid> LoadSlotAndTypeByCharacterId(long characterId)
        {
            try
            {
                using (var context = DataAccessHelper.CreateContext())
                {
                    return context.ItemInstance.AsNoTracking().Where(i => i.CharacterId.Equals(characterId)).Select(i => i.Id)
                        .ToList();
                }
            }
            catch (Exception e)
            {
                Logger.Error(e);
                return null;
            }
        }

        protected static ItemInstanceDTO Insert(ItemInstanceDTO dto, NosGmContext context)
        {
            var entity = new ItemInstance();
            map(dto, entity);
            context.Set<ItemInstance>().Add(entity);
            context.SaveChanges();
            if (map(entity, dto)) return dto;

            return null;
        }

        protected static ItemInstanceDTO InsertOrUpdate(NosGmContext context, ItemInstanceDTO dto)
        {
            if (dto == null || dto.Id == Guid.Empty || dto.Type == InventoryType.FamilyWareHouse) return null;
            try
            {
                using (var transaction = context.Database.BeginTransaction(IsolationLevel.Serializable))
                {
                    context.Database.SqlQuery<Guid>(
                        "SELECT Id FROM dbo.ItemInstance WITH (UPDLOCK,HOLDLOCK) WHERE Id=@id",
                        new SqlParameter("@id", dto.Id)).ToList();
                    var entity = context.ItemInstance.FirstOrDefault(c => c.Id == dto.Id);
                    if (entity == null)
                    {
                        if (ItemInstanceMapper.HasBaseline(dto)) return null;
                        entity = new ItemInstance();
                        context.ItemInstance.Add(entity);
                    }
                    else
                    {
                        if (entity.Type == InventoryType.FamilyWareHouse || entity.Type == InventoryType.Bazaar ||
                            !CharacterDAO.IsEconomySessionCurrent(context, entity.CharacterId, 0) ||
                            !CharacterDAO.IsEconomySessionCurrent(context, dto.CharacterId, 0)) return null;
                        string actual = ItemInstanceMapper.CaptureVersion(entity);
                        if (!string.Equals(dto.PersistedVersion, actual, StringComparison.Ordinal) &&
                            (ItemInstanceMapper.HasBaseline(dto) || !string.Equals(ItemInstanceMapper.CaptureVersion(dto), ItemInstanceMapper.CaptureContentVersion(entity), StringComparison.Ordinal)))
                            return null;
                    }
                    if (!map(dto, entity)) return null;
                    context.SaveChanges();
                    context.Entry(entity).Reload();
                    transaction.Commit();
                    return map(entity, dto) ? dto : null;
                }
            }
            catch (Exception e)
            {
                Logger.Error(e);
                return null;
            }
        }

        protected static ItemInstanceDTO Update(ItemInstance entity, ItemInstanceDTO inventory, NosGmContext context)
        {
            if (entity != null)
            {
                map(inventory, entity);
                context.SaveChanges();
            }

            if (map(entity, inventory)) return inventory;
            return null;
        }

        // TODO: Implement Exists
        private static bool map(ItemInstance input, ItemInstanceDTO output)
        {
            if (input == null)
            {
                output = null;
                return false;
            }

            ItemInstanceMapper.ToItemInstanceDTO(input, output);
            if (output.EquipmentSerialId == Guid.Empty) output.EquipmentSerialId = Guid.NewGuid();
            return true;
        }

        private static bool map(ItemInstanceDTO input, ItemInstance output)
        {
            if (input == null)
            {
                output = null;
                return false;
            }

            ItemInstanceMapper.ToItemInstance(input, output);
            if (output.EquipmentSerialId == Guid.Empty) output.EquipmentSerialId = Guid.NewGuid();
            return true;
        }

        // All rows are validated before the first write. Caller owns the
        // serializable transaction and must roll back on false or exception.
        internal static bool TryApplyVersionedChanges(NosGmContext context,
            IList<ItemInstanceDTO> items, IList<ItemInstanceDTO> deletions,
            long? ownerId, long? accountId, out Dictionary<Guid, ItemInstance> written)
        {
            written = new Dictionary<Guid, ItemInstance>();
            if (items == null || deletions == null ||
                items.Concat(deletions).Any(x => x == null || x.Id == Guid.Empty) ||
                items.Concat(deletions).Select(x => x.Id).Distinct().Count() != items.Count + deletions.Count)
                return false;

            var rows = new Dictionary<Guid, ItemInstance>();
            var affectedIds = items.Concat(deletions).Select(x => x.Id).OrderBy(x => x).ToList();
            // Bound parameter count below SQL Server's 2100 limit. Under the
            // existing serializable transaction the update/range locks protect
            // both existing rows and absent keys until commit.
            for (int offset = 0; offset < affectedIds.Count; offset += 256)
            {
                var keys = affectedIds.Skip(offset).Take(256).ToList();
                var parameters = keys.Select((id, index) =>
                    new SqlParameter("@item" + index, id)).ToArray();
                string sql = "SELECT * FROM dbo.ItemInstance WITH (UPDLOCK,HOLDLOCK,ROWLOCK,FORCESEEK) WHERE Id IN (" +
                    string.Join(",", parameters.Select(p => p.ParameterName)) + ") ORDER BY Id";
                // DbSet.SqlQuery tracks the locked entities. No second
                // optimizer-selected scan of the entire inventory is needed.
                var found = context.ItemInstance.SqlQuery(sql, parameters.Cast<object>().ToArray())
                    .ToList().ToDictionary(row => row.Id);
                foreach (var key in keys)
                {
                    ItemInstance row;
                    found.TryGetValue(key, out row);
                    rows.Add(key, row);
                }
            }

            foreach (var dto in items)
            {
                var row = rows[dto.Id];
                if (dto.CharacterId <= 0 || dto.Amount <= 0 || dto.ItemVNum <= 0 || dto.Slot < 0 ||
                    dto.Type == InventoryType.FamilyWareHouse || (row != null && row.Type == InventoryType.FamilyWareHouse))
                    return false;
                if (ownerId.HasValue && (dto.CharacterId != ownerId.Value ||
                    dto.Type == InventoryType.Bazaar || dto.Type == InventoryType.FamilyWareHouse))
                    return false;
                if (row == null)
                {
                    // A previously loaded ID must not be resurrected. A new
                    // ID (including a split clone with another ID) may insert.
                    if (ItemInstanceMapper.HasBaseline(dto)) return false;
                    continue;
                }
                if (!ownerId.HasValue && (!CharacterDAO.IsEconomySessionCurrent(context, row.CharacterId, 0) ||
                    !CharacterDAO.IsEconomySessionCurrent(context, dto.CharacterId, 0))) return false;
                string current = ItemInstanceMapper.CaptureVersion(row);
                bool matches = string.Equals(dto.PersistedVersion, current, StringComparison.Ordinal);
                bool unchanged = !ItemInstanceMapper.HasBaseline(dto) &&
                    string.Equals(ItemInstanceMapper.CaptureVersion(dto), ItemInstanceMapper.CaptureContentVersion(row), StringComparison.Ordinal);
                if (!matches && !unchanged) return false;
                if (row.CharacterId != dto.CharacterId)
                {
                    // Periodic shared warehouse ownership can move only
                    // within the verified account and only from its snapshot.
                    if (!matches || !ownerId.HasValue || !accountId.HasValue ||
                        row.Type != InventoryType.Warehouse ||
                        !context.Character.Any(c => c.CharacterId == row.CharacterId && c.AccountId == accountId.Value))
                        return false;
                }
                if (ownerId.HasValue && (row.Type == InventoryType.Bazaar ||
                    row.Type == InventoryType.FamilyWareHouse)) return false;
            }
            foreach (var dto in deletions)
            {
                var row = rows[dto.Id];
                if (row == null || !ItemInstanceMapper.HasBaseline(dto) ||
                    !string.Equals(dto.PersistedVersion, ItemInstanceMapper.CaptureVersion(row), StringComparison.Ordinal) ||
                    row.Type == InventoryType.Bazaar || row.Type == InventoryType.FamilyWareHouse)
                    return false;
                if (!ownerId.HasValue || (row.CharacterId != ownerId.Value &&
                    (!accountId.HasValue || row.Type != InventoryType.Warehouse ||
                    !context.Character.Any(c => c.CharacterId == row.CharacterId && c.AccountId == accountId.Value))))
                    return false;
            }
            if (ownerId.HasValue && accountId.HasValue)
            {
                var affected = new HashSet<Guid>(affectedIds);
                var warehouse = items.Where(item => item.Type == InventoryType.Warehouse).ToList();
                if (warehouse.Count != 0)
                {
                    var accountOwners = context.Database.SqlQuery<long>(
                        "SELECT CharacterId FROM dbo.[Character] WITH (HOLDLOCK,ROWLOCK,INDEX(IX_NosGM_EconomyAccountCharacter),FORCESEEK) WHERE AccountId=@account ORDER BY CharacterId",
                        new SqlParameter("@account", accountId.Value)).ToList();
                    var warehouseSlots = new HashSet<short>();
                    foreach (long id in accountOwners)
                        foreach (var slot in ReadOccupiedSlots(context, id, true))
                            if (!affected.Contains(slot.Id)) warehouseSlots.Add(slot.Slot);
                    foreach (var dto in warehouse)
                        if (!warehouseSlots.Add(dto.Slot)) return false;
                }

                var ordinary = items.Where(item => item.Type == InventoryType.Main ||
                    item.Type == InventoryType.Etc || item.Type == InventoryType.Equipment ||
                    item.Type == InventoryType.Raid).ToList();
                if (ordinary.Count != 0)
                {
                    var slots = new HashSet<string>(ReadOccupiedSlots(context, ownerId.Value, false)
                        .Where(item => !affected.Contains(item.Id))
                        .Select(item => item.TypeValue + ":" + item.Slot));
                    foreach (var dto in ordinary)
                        if (!slots.Add((int)dto.Type + ":" + dto.Slot)) return false;
                }
            }
            foreach (var dto in deletions) context.ItemInstance.Remove(rows[dto.Id]);
            foreach (var dto in items)
            {
                var row = rows[dto.Id];
                if (row == null)
                {
                    row = new ItemInstance();
                    context.ItemInstance.Add(row);
                }
                // Validate every baseline above, including unchanged items.
                // Avoid normalizing nullable fields or updating rowversion on
                // unchanged rows. Missing serials still follow the old mapper.
                if (rows[dto.Id] == null || !row.EquipmentSerialId.HasValue ||
                    row.EquipmentSerialId == Guid.Empty ||
                    !string.Equals(ItemInstanceMapper.CaptureVersion(dto),
                        ItemInstanceMapper.CaptureContentVersion(row), StringComparison.Ordinal))
                {
                    if (!map(dto, row)) return false;
                }
                written.Add(dto.Id, row);
            }
            return true;
        }

        private sealed class OccupiedSlot
        {
            public OccupiedSlot() { }
            public Guid Id { get; set; }
            public short Slot { get; set; }
            public int TypeValue { get; set; }
        }

        private static List<OccupiedSlot> ReadOccupiedSlots(NosGmContext context, long owner, bool warehouse)
        {
            // A covering seek keeps the serializable predicate/range protection
            // without locking unrelated owners through a table scan.
            string types = warehouse ? "10" : "0,1,2,23";
            return context.Database.SqlQuery<OccupiedSlot>(
                "SELECT Id,Slot,CONVERT(int,Type) AS TypeValue FROM dbo.ItemInstance " +
                "WITH (HOLDLOCK,ROWLOCK,INDEX(IX_NosGM_EconomyOwnerTypeSlot),FORCESEEK) " +
                "WHERE CharacterId=@owner AND Type IN (" + types + ")",
                new SqlParameter("@owner", owner)).ToList();
        }

        internal static void RefreshVersions(NosGmContext context, IList<ItemInstanceDTO> items,
            Dictionary<Guid, ItemInstance> written)
        {
            // EF SaveChanges has refreshed generated rowversions. Read the
            // stored values in bounded batches, including SQL-rounded dates.
            // AsNoTracking avoids reusing a stale tracked entity instance.
            var ids = items.Select(dto => dto.Id).OrderBy(id => id).ToList();
            for (int offset = 0; offset < ids.Count; offset += 256)
            {
                var keys = ids.Skip(offset).Take(256).ToList();
                var parameters = keys.Select((id,index) => new SqlParameter("@item" + index,id)).ToArray();
                string sql = "SELECT * FROM dbo.ItemInstance WITH (ROWLOCK,FORCESEEK) WHERE Id IN (" +
                    string.Join(",",parameters.Select(p=>p.ParameterName)) + ")";
                var durable = context.ItemInstance.SqlQuery(sql,parameters.Cast<object>().ToArray())
                    .AsNoTracking().ToList();
                if (durable.Count != keys.Count)
                    throw new InvalidOperationException("Checkpoint durable row count mismatch.");
                foreach (var row in durable) written[row.Id] = row;
            }
        }

        internal static void PublishVersions(IList<ItemInstanceDTO> items, Dictionary<Guid, ItemInstance> written)
        {
            foreach (var dto in items)
            {
                var row = written[dto.Id];
                dto.EquipmentSerialId = row.EquipmentSerialId ?? Guid.Empty;
                dto.PersistedVersion = ItemInstanceMapper.CaptureVersion(row);
            }
        }

        public async Task<SaveResult> InsertOrUpdateFromListAsync(IEnumerable<ItemInstanceDTO> items)
        {
            try
            {
                var batch = items.ToList();
                using (var context = DataAccessHelper.CreateContext())
                using (var transaction = context.Database.BeginTransaction(IsolationLevel.Serializable))
                {
                    Dictionary<Guid, ItemInstance> written;
                    if (!TryApplyVersionedChanges(context, batch, new List<ItemInstanceDTO>(), null, null, out written))
                        return SaveResult.Error;
                    await context.SaveChangesAsync().ConfigureAwait(false);
                    RefreshVersions(context, batch, written);
                    transaction.Commit();
                    PublishVersions(batch, written);
                    return SaveResult.Updated;
                }
            }
            catch (Exception e)
            {
                Logger.Error(e);
                return SaveResult.Error;
            }
        }
        #endregion
    }
}
