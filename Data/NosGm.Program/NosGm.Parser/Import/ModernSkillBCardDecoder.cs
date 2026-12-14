using NosGm.Data;
using System;
using System.Globalization;

namespace NosGm.Parser.Import
{
    // Decode only skill BASIC rows for the audited modern families.
    // The layout and sign/scale conventions follow the existing importer;
    // this does not infer the gameplay meaning of any subtype.
    public static class ModernSkillBCardDecoder
    {
        public static bool IsModernType(int type) => type >= 118 && type <= 123;

        public static bool TryDecode(string[] fields, short skillVNum, out BCardDTO result)
        {
            result = null;
            if (fields == null || fields.Length < 4 || fields[1] != "BASIC" ||
                !int.TryParse(fields[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out int type) ||
                !IsModernType(type))
                return false;

            if (fields.Length < 8 || skillVNum <= 0)
                throw new FormatException("Modern BASIC row lacks fields or a valid skill VNUM.");

            int index = Parse(fields[4], "subtype index");
            int first = Parse(fields[5], "FirstData");
            int second = Parse(fields[6], "SecondData");
            int third = Parse(fields[7], "ThirdData");

            // Preserve the legacy sign convention, but reject a subtype
            // that would silently wrap in the stored byte.
            long subtype = ((long)index + 1) * 10 + 1 + (first < 0 ? 1 : 0);
            if (index < 0 || subtype > byte.MaxValue)
                throw new FormatException("Modern BASIC subtype is outside the stored byte range.");

            result = new BCardDTO
            {
                SkillVNum = skillVNum,
                Type = (byte)type,
                SubType = (byte)subtype,
                IsLevelScaled = first % 4 != 0,
                IsLevelDivided = first % 4 == 2,
                FirstData = (int)(Math.Abs((long)first) / 4),
                SecondData = second / 4,
                ThirdData = third / 4
            };
            return true;
        }

        // Validate the same immutable source lines before the importer
        // deletes any existing skill BCards. Not a full import transaction:
        // unrelated legacy parsing/DAO errors remain outside this gate.
        public static int ValidateRows(System.Collections.Generic.IEnumerable<string> lines)
        {
            if (lines == null) throw new ArgumentNullException(nameof(lines));
            short skillVNum = 0;
            int count = 0;
            int lineNumber = 0;
            foreach (string line in lines)
            {
                lineNumber++;
                string[] fields = line.Split('\t');
                if (fields.Length > 1 && fields[1] == "VNUM")
                {
                    skillVNum = 0;
                    if (fields.Length > 2)
                        short.TryParse(fields[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out skillVNum);
                }

                try
                {
                    if (TryDecode(fields, skillVNum, out _)) count++;
                }
                catch (FormatException exception)
                {
                    throw new FormatException("Skill.dat line " + lineNumber + ", skill " +
                        skillVNum + ": " + exception.Message, exception);
                }
            }
            return count;
        }

        private static int Parse(string value, string field)
        {
            if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed))
                throw new FormatException("Invalid modern BASIC " + field + ".");
            return parsed;
        }
    }
}
