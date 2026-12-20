using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace Epic_Games_Account_Switcher_Globals
{
    public static class EpicSignInPage
    {
        public const string SignInHost = "www.epicgames.com";
        public const string SignInPath = "/id/login";
        public const string CallbackPath = "/launcher/authorized";

        private static readonly Regex EmailPattern = new Regex(@"^[^@\s]+@[^@\s]+\.[^@\s]+$", RegexOptions.CultureInvariant);

        public static bool IsEpicPage(string url) => TryGetEpicUri(url, out _);

        public static bool IsSignInForm(string url)
        {
            if (!TryGetEpicUri(url, out var uri)) return false;
            var path = uri.AbsolutePath.TrimEnd('/');
            return path.Equals(SignInPath, StringComparison.Ordinal) || path.StartsWith(SignInPath + "/", StringComparison.Ordinal);
        }

        public static bool BelongsTo(string url, int? callbackPort)
        {
            if (!callbackPort.HasValue || callbackPort.Value <= 0 || callbackPort.Value > 65535) return false;
            return TryGetEpicUri(url, out var uri) && HasCallback(uri, callbackPort.Value, 0);
        }

        public static bool AcceptsCredentials(string url, int? callbackPort) => IsSignInForm(url) && BelongsTo(url, callbackPort);

        public static bool IsLoginEmail(string value) => !string.IsNullOrWhiteSpace(value) && EmailPattern.IsMatch(value.Trim());

        private static bool TryGetEpicUri(string url, out Uri uri)
        {
            uri = null;
            if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url, UriKind.Absolute, out var parsed)) return false;
            if (!string.Equals(parsed.Scheme, Uri.UriSchemeHttps, StringComparison.Ordinal) || !parsed.IsDefaultPort || !string.IsNullOrEmpty(parsed.UserInfo)) return false;
            if (!string.Equals(parsed.IdnHost, SignInHost, StringComparison.OrdinalIgnoreCase)) return false;
            uri = parsed;
            return true;
        }

        private static bool HasCallback(Uri page, int port, int depth)
        {
            var parameters = Parameters(page).ToList();
            var direct = parameters.Where(p => p.Key.Equals("redirect_uri", StringComparison.OrdinalIgnoreCase)).ToList();
            if (direct.Count > 1) return false;
            if (direct.Count == 1) return IsCallback(direct[0].Value, port);
            if (depth >= 2) return false;
            var nested = parameters.Where(p => p.Key.Equals("redirectUrl", StringComparison.OrdinalIgnoreCase)).ToList();
            return nested.Count == 1 && TryGetEpicUri(nested[0].Value, out var inner) && HasCallback(inner, port, depth + 1);
        }

        private static bool IsCallback(string value, int port)
        {
            return Uri.TryCreate(value, UriKind.Absolute, out var callback)
                && callback.Scheme == Uri.UriSchemeHttp
                && callback.Host == "127.0.0.1"
                && callback.Port == port
                && string.IsNullOrEmpty(callback.UserInfo)
                && callback.AbsolutePath == CallbackPath;
        }

        private static IEnumerable<KeyValuePair<string, string>> Parameters(Uri uri)
        {
            foreach (var part in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var cut = part.IndexOf('=');
                var name = cut < 0 ? part : part.Substring(0, cut);
                var value = cut < 0 ? "" : part.Substring(cut + 1);
                yield return new KeyValuePair<string, string>(Uri.UnescapeDataString(name), Uri.UnescapeDataString(value.Replace('+', ' ')));
            }
        }
    }
}
