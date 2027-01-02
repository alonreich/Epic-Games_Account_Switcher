using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace Epic_Games_Account_Switcher_Globals
{
    public static class FortniteRanks
    {
        private static readonly Regex Progress = new Regex(
            @"HabaneroProgress: \{LastUpdatedTime: '([^']{1,40})'[^{}]{0,100}?AccountId: '([0-9a-fA-F]{32})' / HabaneroType: '(ranked-br-combined|ranked-br|ranked-zb)'[^{}]{0,100}?Games Played '(-?\d+)' / Current rank: (\d+)\b",
            RegexOptions.CultureInvariant);

        public static Dictionary<string, string> RanksIn(IEnumerable<string> lines, ISet<string> wanted)
        {
            var ranks = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var account in lines.Where(line => line.Contains("HabaneroProgress: {", StringComparison.Ordinal)).SelectMany(line => Progress.Matches(line).Cast<Match>()).Where(m => wanted.Contains(m.Groups[2].Value)).GroupBy(m => m.Groups[2].Value))
            {
                var labels = new List<string>();
                foreach (var mode in account.GroupBy(m => m.Groups[3].Value))
                {
                    var latest = mode.OrderBy(m => m.Groups[1].Value, StringComparer.Ordinal).Last();
                    var label = mode.Key == "ranked-zb" ? L.T("Zero Build") : mode.Key == "ranked-br" ? L.T("Battle Royale") : L.T("Combined");
                    var tier = latest.Groups[4].Value is "-1" or "0" ? L.T("No placement recorded") : L.T("Rank {0}", latest.Groups[5].Value);
                    labels.Add(label + " · " + tier);
                }
                ranks[account.Key] = string.Join(Environment.NewLine, labels);
            }
            return ranks;
        }

        public static Dictionary<string, string> RecentRanks(IEnumerable<string> ids)
        {
            var remaining = new HashSet<string>(ids, StringComparer.OrdinalIgnoreCase);
            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                var folder = new DirectoryInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FortniteGame", "Saved", "Logs"));
                foreach (var file in folder.EnumerateFiles("FortniteGame*.log").OrderByDescending(f => f.LastWriteTimeUtc).Take(40))
                {
                    if (remaining.Count == 0) break;
                    try
                    {
                        using var stream = file.Open(FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                        using var reader = new StreamReader(stream);
                        IEnumerable<string> Lines()
                        {
                            while (reader.ReadLine() is string line) yield return line;
                        }
                        var latest = RanksIn(Lines(), remaining);
                        foreach (var pair in latest)
                        {
                            result[pair.Key] = L.T("Rank from game log · {0}", file.LastWriteTime.ToString("g")) + Environment.NewLine + pair.Value;
                            remaining.Remove(pair.Key);
                        }
                    }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            return result;
        }
    }
}
