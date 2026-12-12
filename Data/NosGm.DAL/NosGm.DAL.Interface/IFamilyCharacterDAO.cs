using NosGm.Data;
using NosGm.Data.Enums;
using System.Collections.Generic;
using System;

namespace NosGm.DAL.Interface
{
    public interface IFamilyCharacterDAO
    {
        #region Methods

        DeleteResult Delete(long characterId);

        SaveResult InsertOrUpdate(ref FamilyCharacterDTO character);

        FamilyCharacterDTO LoadByCharacterId(long characterId);

        IList<FamilyCharacterDTO> LoadByFamilyId(long familyId);

        FamilyCharacterDTO LoadById(long familyCharacterId);

        // Null denotes rejection; returned rows are committed durable state.
        IList<ItemInstanceDTO> DepositWarehouse(long familyId, long actorId, long sessionEpoch,
            Guid sourceId, string beforeVersion, short amount, short destinationSlot);

        IList<ItemInstanceDTO> WithdrawWarehouse(long familyId, long actorId, long sessionEpoch,
            Guid sourceId, string beforeVersion, short amount, short destinationSlot);

        bool TransferHeadAndWarehouse(long familyId, long actorId, long sessionEpoch, long targetId);

        #endregion
    }
}