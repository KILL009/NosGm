using NosGm.DAL.EF;
using NosGm.Data;

namespace NosGm.Mapper.Mappers
{
    public static class FamilyMapper
    {
        #region Methods

        public static bool ToFamily(FamilyDTO input, Family output)
        {
            if (input == null) return false;

            output.FamilyFaction = input.FamilyFaction;
            output.FamilyExperience = input.FamilyExperience;
            output.FamilyHeadGender = input.FamilyHeadGender;
            output.FamilyId = input.FamilyId;
            output.FamilyLevel = input.FamilyLevel;
            output.FamilyMessage = input.FamilyMessage;
            output.LastFactionChange = input.LastFactionChange;
            output.ManagerAuthorityType = input.ManagerAuthorityType;
            output.ManagerCanGetHistory = input.ManagerCanGetHistory;
            output.ManagerCanInvite = input.ManagerCanInvite;
            output.ManagerCanNotice = input.ManagerCanNotice;
            output.ManagerCanShout = input.ManagerCanShout;
            output.MaxSize = input.MaxSize;
            output.MemberAuthorityType = input.MemberAuthorityType;
            output.MemberCanGetHistory = input.MemberCanGetHistory;
            output.Name = input.Name;
            output.WarehouseSize = input.WarehouseSize;
            output.IconTopOne = input.IconTopOne;
            output.IconTopRaid = input.IconTopRaid;
#if NET11_0_OR_GREATER
            output.FamilySkill1 = input.FamilySkill1;
            output.FamilySkill2 = input.FamilySkill2;
            output.FamilySkill3 = input.FamilySkill3;
            output.FamilySkill4 = input.FamilySkill4;
            output.FamilySkill5 = input.FamilySkill5;
            output.FamilySkill6 = input.FamilySkill6;
            output.FamilySkill7 = input.FamilySkill7;
#endif

            return true;
        }

        public static bool ToFamilyDTO(Family input, FamilyDTO output)
        {
            if (input == null) return false;

            output.FamilyFaction = input.FamilyFaction;
            output.FamilyExperience = input.FamilyExperience;
            output.FamilyHeadGender = input.FamilyHeadGender;
            output.FamilyId = input.FamilyId;
            output.FamilyLevel = input.FamilyLevel;
            output.FamilyMessage = input.FamilyMessage;
            output.LastFactionChange = input.LastFactionChange;
            output.ManagerAuthorityType = input.ManagerAuthorityType;
            output.ManagerCanGetHistory = input.ManagerCanGetHistory;
            output.ManagerCanInvite = input.ManagerCanInvite;
            output.ManagerCanNotice = input.ManagerCanNotice;
            output.ManagerCanShout = input.ManagerCanShout;
            output.MaxSize = input.MaxSize;
            output.MemberAuthorityType = input.MemberAuthorityType;
            output.MemberCanGetHistory = input.MemberCanGetHistory;
            output.Name = input.Name;
            output.WarehouseSize = input.WarehouseSize;
            output.IconTopOne = input.IconTopOne;
            output.IconTopRaid = input.IconTopRaid;
#if NET11_0_OR_GREATER
            output.FamilySkill1 = input.FamilySkill1;
            output.FamilySkill2 = input.FamilySkill2;
            output.FamilySkill3 = input.FamilySkill3;
            output.FamilySkill4 = input.FamilySkill4;
            output.FamilySkill5 = input.FamilySkill5;
            output.FamilySkill6 = input.FamilySkill6;
            output.FamilySkill7 = input.FamilySkill7;
#endif

            return true;
        }

        #endregion
    }
}