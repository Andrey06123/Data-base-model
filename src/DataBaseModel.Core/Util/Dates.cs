namespace DataBaseModel.Util
{
    /// <summary>
    /// Calendar dates stored as the number of days since 01.01.1970 (negative before it).
    /// Conversion uses the proleptic Gregorian calendar (algorithm by Howard Hinnant).
    /// </summary>
    public static class Dates
    {
        public const int MinYear = 1;
        public const int MaxYear = 9999;

        public static int ToDays(int year, int month, int day)
        {
            int y = month <= 2 ? year - 1 : year;
            int era = (y >= 0 ? y : y - 399) / 400;
            int yoe = y - era * 400;
            int doy = (153 * (month > 2 ? month - 3 : month + 9) + 2) / 5 + day - 1;
            int doe = yoe * 365 + yoe / 4 - yoe / 100 + doy;
            return era * 146097 + doe - 719468;
        }

        public static void FromDays(int days, out int year, out int month, out int day)
        {
            int z = days + 719468;
            int era = (z >= 0 ? z : z - 146096) / 146097;
            int doe = z - era * 146097;
            int yoe = (doe - doe / 1460 + doe / 36524 - doe / 146096) / 365;
            int doy = doe - (365 * yoe + yoe / 4 - yoe / 100);
            int mp = (5 * doy + 2) / 153;
            day = doy - (153 * mp + 2) / 5 + 1;
            month = mp < 10 ? mp + 3 : mp - 9;
            year = yoe + era * 400 + (month <= 2 ? 1 : 0);
        }

        public static bool IsLeapYear(int y) => (y % 4 == 0 && y % 100 != 0) || y % 400 == 0;

        public static int DaysInMonth(int y, int m)
        {
            switch (m)
            {
                case 2: return IsLeapYear(y) ? 29 : 28;
                case 4: case 6: case 9: case 11: return 30;
                default: return 31;
            }
        }

        /// <summary>Accepts dd.MM.yyyy (also d.M.yyyy, '/' or '-' as separator) and yyyy-MM-dd.</summary>
        public static bool TryParse(string s, out int days)
        {
            days = 0;
            s = Text.Strip(s);
            int[] parts = new int[3];
            int[] lengths = new int[3];
            char separator = '\0';
            int part = 0;
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (Text.IsDigit(c))
                {
                    if (lengths[part] >= 4) return false;
                    parts[part] = parts[part] * 10 + (c - '0');
                    lengths[part]++;
                }
                else if (c == '.' || c == '/' || c == '-')
                {
                    if (separator == '\0') separator = c;
                    else if (c != separator) return false;
                    if (lengths[part] == 0 || part == 2) return false;
                    part++;
                }
                else
                {
                    return false;
                }
            }
            if (part != 2 || lengths[2] == 0) return false;

            int year, month, day;
            if (lengths[0] == 4)
            {
                year = parts[0]; month = parts[1]; day = parts[2];
                if (lengths[1] > 2 || lengths[2] > 2) return false;
            }
            else
            {
                if (lengths[0] > 2 || lengths[1] > 2 || lengths[2] != 4) return false;
                day = parts[0]; month = parts[1]; year = parts[2];
            }
            if (year < MinYear || year > MaxYear || month < 1 || month > 12) return false;
            if (day < 1 || day > DaysInMonth(year, month)) return false;
            days = ToDays(year, month, day);
            return true;
        }

        public static string Format(int days)
        {
            FromDays(days, out int y, out int m, out int d);
            return Digits(d, 2) + "." + Digits(m, 2) + "." + Digits(y, 4);
        }

        private static string Digits(int v, int width)
        {
            string s = Text.FromLong(v);
            return s.Length >= width ? s : Text.Repeat('0', width - s.Length) + s;
        }
    }
}
