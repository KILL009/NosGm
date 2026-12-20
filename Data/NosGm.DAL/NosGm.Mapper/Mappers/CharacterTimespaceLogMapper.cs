using NosGm.DAL.EF;
using NosGm.Data;

namespace NosGm.Mapper.Mappers
{
    public static class CharacterTimespaceLogMapper
    {
        #region Methods

        public static bool ToTimespaceLog(CharacterTimespaceLogDTO input, CharacterTimespaceLog output)
        {
            if (input == null)
            {
                return false;
            }

#if NET11_0_OR_GREATER
            output.LogId = input.LogId;
#else
            output.LogId = input.CharacterId;
#endif
            output.CharacterId = input.CharacterId;
            output.ScriptedInstanceId = input.ScriptedInstanceId;
            output.Score = input.Score;
            output.Date = input.Date;
            output.IsFailed = input.IsFailed;

            return true;
        }

        public static bool ToTimespaceLogDTO(CharacterTimespaceLog input, CharacterTimespaceLogDTO output)
        {
            if (input == null)
            {
                return false;
            }

#if NET11_0_OR_GREATER
            output.LogId = input.LogId;
#else
            output.LogId = input.CharacterId;
#endif
            output.CharacterId = input.CharacterId;
            output.ScriptedInstanceId = input.ScriptedInstanceId;
            output.Score = input.Score;
            output.Date = input.Date;
            output.IsFailed = input.IsFailed;

            return true;
        }

        #endregion
    }
}