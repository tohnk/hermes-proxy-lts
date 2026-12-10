using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Framework.Constants
{
    public enum Locale
    {
        enUS = 0,
        koKR = 1,
        frFR = 2,
        deDE = 3,
        zhCN = 4,
        zhTW = 5,
        esES = 6,
        esMX = 7,
        ruRU = 8,
        None = 9,
        ptBR = 10,
        itIT = 11,
        Total = 12
    }

    public static class LocaleChecker
    {
        public static bool IsValidLocale(Locale locale)
        {
            return locale >= Locale.enUS && locale < Locale.Total && locale != Locale.None;
        }

        public static bool IsValidLocale(string locale)
        {
            if (string.IsNullOrEmpty(locale) || locale.Length != 4)
                return false;

            if (!Enum.TryParse<Locale>(locale, ignoreCase: false, out Locale parsed))
                return false;

            return IsValidLocale(parsed) && string.Equals(parsed.ToString(), locale, StringComparison.Ordinal);
        }
    }
}
