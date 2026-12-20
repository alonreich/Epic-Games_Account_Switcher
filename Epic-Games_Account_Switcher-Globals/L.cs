using System;
using System.Globalization;
using System.Resources;
using System.Text;

namespace Epic_Games_Account_Switcher_Globals
{
    public static class L
    {
        private static readonly ResourceManager Resources = new ResourceManager("Epic_Games_Account_Switcher_Globals.Strings", typeof(L).Assembly) { IgnoreCase = true };

        public static string T(string text) => Lookup(text);

        public static string Lookup(string text)
        {
            if (string.IsNullOrEmpty(text)) return text ?? "";
            string value;
            try { value = Resources.GetString(text, CultureInfo.CurrentUICulture); }
            catch { return text; }
            if (string.IsNullOrEmpty(value) || string.Equals(value, text, StringComparison.OrdinalIgnoreCase)) return text;
            return IsAllCaps(text) ? ToUpperOutsidePlaceholders(value) : value;
        }

        public static string T(string text, params object[] args)
        {
            var format = T(text);
            if (args == null || args.Length == 0) return format;
            try { return string.Format(CultureInfo.CurrentCulture, format, args); }
            catch (FormatException)
            {
                try { return string.Format(CultureInfo.CurrentCulture, text, args); } catch (FormatException) { return text; }
            }
        }

        private static bool IsAllCaps(string text)
        {
            var letters = false;
            foreach (var c in text)
            {
                if (!char.IsLetter(c)) continue;
                if (char.IsLower(c)) return false;
                letters = true;
            }
            return letters;
        }

        private static string ToUpperOutsidePlaceholders(string value)
        {
            var result = new StringBuilder(value.Length);
            var depth = 0;
            foreach (var c in value)
            {
                if (c == '{') depth++;
                else if (c == '}' && depth > 0) depth--;
                result.Append(depth > 0 ? c : char.ToUpper(c, CultureInfo.CurrentUICulture));
            }
            return result.ToString();
        }
    }
}
