using System;
using System.Collections.Generic;
using System.Linq;

namespace Epic_Games_Account_Switcher_Globals
{
    /// <summary>
    /// Rules for names and emails read from Epic's files. Those files keep values from EARLIER sign-ins (the switcher
    /// itself writes the last switched account's email into LastCheckedEmail), so a detected value is only trusted when
    /// no other saved account owns it, and it never replaces what the user typed for a saved account.
    /// </summary>
    public static class IdentityRules
    {
        private const string Placeholder = "N/A";
        private const string UnknownEmail = "Unknown Email";

        /// <summary>Null for empty, "N/A" and the "Unknown Email" placeholder; otherwise the trimmed value.</summary>
        public static string Clean(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return null;
            var v = value.Trim();
            if (string.Equals(v, Placeholder, StringComparison.OrdinalIgnoreCase) || string.Equals(v, UnknownEmail, StringComparison.OrdinalIgnoreCase)) return null;
            return v;
        }

        /// <summary>The detected email, or null when it is empty or already belongs to another saved account.</summary>
        public static string FilterDetectedEmail(string detectedEmail, string accountId, IEnumerable<Account> savedAccounts)
        {
            var email = Clean(detectedEmail);
            if (email == null) return null;
            return OwnedByOther(savedAccounts, accountId, a => a.Email, email) ? null : email;
        }

        /// <summary>The detected display name, or null when it is empty or already belongs to another saved account.</summary>
        public static string FilterDetectedName(string detectedName, string accountId, IEnumerable<Account> savedAccounts)
        {
            var name = Clean(detectedName);
            if (name == null) return null;
            return OwnedByOther(savedAccounts, accountId, a => a.Name, name) ? null : name;
        }

        private static bool OwnedByOther(IEnumerable<Account> savedAccounts, string accountId, Func<Account, string> field, string value)
        {
            if (savedAccounts == null) return false;
            return savedAccounts.Any(a => a != null
                && !string.Equals(a.Id, accountId, StringComparison.OrdinalIgnoreCase)
                && string.Equals(Clean(field(a)), value, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>
        /// Fills name and email when an account is saved. Typed values (overrides) always win. A NEW account gets the
        /// detected values that passed the filters. An account that is already saved keeps its own name and email; a
        /// detected value only fills a field that is still empty.
        /// </summary>
        public static void ApplyDetectedIdentity(Account account, bool isNew, string nameOverride, string emailOverride, string detectedName, string detectedEmail, IEnumerable<Account> savedAccounts)
        {
            if (account == null) return;
            var name = FilterDetectedName(detectedName, account.Id, savedAccounts);
            var email = FilterDetectedEmail(detectedEmail, account.Id, savedAccounts);

            if (!string.IsNullOrWhiteSpace(nameOverride)) account.Name = nameOverride.Trim();
            else if (isNew || Clean(account.Name) == null) account.Name = name ?? (Clean(account.Name) ?? L.T("Epic Account"));

            if (emailOverride != null) account.Email = emailOverride.Trim();
            else if (isNew || Clean(account.Email) == null) account.Email = email ?? "";
        }
    }
}
