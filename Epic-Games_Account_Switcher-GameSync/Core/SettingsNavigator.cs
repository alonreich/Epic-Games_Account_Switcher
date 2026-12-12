using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;

namespace Epic_Games_Account_Switcher_GameSync
{
    public sealed class ScreenText
    {
        public ScreenText(string text, double x, double y, double w = 0.05, double h = 0.02) { Text = text ?? ""; X = x; Y = y; W = w; H = h; }
        public string Text { get; }
        public double X { get; }
        public double Y { get; }
        public double W { get; }
        public double H { get; }
        public override string ToString() => Text + " @" + X.ToString("0.###") + "," + Y.ToString("0.###");
    }

    public interface IGameScreen
    {
        IReadOnlyList<ScreenText> Read();
        void Click(double x, double y);
        bool Press(string key);
        void Scroll(double x, double y, int notches);
        void Wait(int ms);
        (double X, double Y)? FindIcon(string name);
        double PixelWidth => 1.0 / 2560;
    }

    public sealed class UnexpectedScreenException : Exception
    {
        public UnexpectedScreenException(string message) : base(message) { }
        public UnexpectedScreenException(string message, bool forUser) : base(message) { ForUser = forUser; }
        public bool ForUser { get; }
    }

    public sealed class ScreenRow
    {
        public ScreenText Label { get; set; }
        public ScreenText Value { get; set; }
    }

    public sealed class SettingsNavigator
    {
        public const double AvatarX = 0.943, AvatarY = 0.063, GearX = 0.8117, GearY = 0.066;
        public const double TabY = 0.045, FirstTabX = 0.25, TabStep = 0.05;
        public const double ArrowLeft = -0.0967, ArrowRight = 0.0963, BarLeft = -0.1073, BarRight = 0.1088;
        public const double KeySlot1X = 0.369, KeySlot2X = 0.4313, KeyClearX = 0.490;

        private static readonly string[] PopupButtons = { "KEEP PLAYING", "DISMISS", "CLOSE", "CONTINUE", "SKIP", "GOT IT", "NOT NOW", "LATER", "NO THANKS", "OKAY", "OK" };

        private readonly IGameScreen _screen;
        private readonly CancellationToken _ct;
        private readonly Action<string> _log;

        public SettingsNavigator(IGameScreen screen, CancellationToken ct = default, Action<string> log = null)
        {
            _screen = screen;
            _ct = ct;
            _log = log ?? (_ => { });
        }

        public double Speed { get; set; } = 1.0;

        public Dictionary<string, HashSet<string>> SeenRows { get; } = new Dictionary<string, HashSet<string>>();


        private IReadOnlyList<ScreenText> Look()
        {
            _ct.ThrowIfCancellationRequested();
            return _screen.Read() ?? Array.Empty<ScreenText>();
        }

        private void Pause(int ms) { _ct.ThrowIfCancellationRequested(); _screen.Wait(Math.Max(100, (int)Math.Round(ms * Speed))); }

        private void PauseFull(int ms) { _ct.ThrowIfCancellationRequested(); _screen.Wait(Math.Max(ms, (int)Math.Round(ms * Speed))); }

        private double Px => _screen.PixelWidth > 0 && _screen.PixelWidth < 0.01 ? _screen.PixelWidth : 1.0 / 2560;

        public static bool IsLobby(IReadOnlyList<ScreenText> texts) =>
            texts.Any(t => t.Y < 0.1 && InGameFix.SameText(t.Text, "PLAY")) &&
            texts.Any(t => t.Y < 0.1 && (InGameFix.SameText(t.Text, "LOCKER") || InGameFix.SameText(t.Text, "SHOP") || t.Text.ToUpperInvariant().Contains("LOCKER")));

        public static string TabTitle(IReadOnlyList<ScreenText> texts)
        {
            foreach (var t in texts.Where(t => t.Y > 0.07 && t.Y < 0.13).OrderBy(t => t.Y))
            {
                var best = InGameFix.Tabs.Select(tab => new { tab, s = InGameFix.Similarity(Regex.Replace(t.Text.ToUpperInvariant(), "[^A-Z ]", "").Trim(), tab) })
                    .OrderByDescending(x => x.s).First();
                if (best.s >= 0.8) return best.tab;
            }
            return null;
        }

        private static ScreenText FindText(IReadOnlyList<ScreenText> texts, string wanted, double minY = 0, double maxY = 1) =>
            texts.Where(t => t.Y >= minY && t.Y <= maxY && Regex.Replace(t.Text.ToUpperInvariant(), "[^A-Z' ]", "").Trim() == wanted).FirstOrDefault();

        public static ScreenText FindApply(IReadOnlyList<ScreenText> texts) =>
            texts.Where(t => t.Y >= 0.88 && Regex.IsMatch(Regex.Replace(t.Text.ToUpperInvariant(), "[^A-Z ]", " ").Trim(), @"^([A-Z]{1,2}\s*)?APPLY$"))
                 .OrderByDescending(t => t.Text.Length).FirstOrDefault();

        private static bool Has(IReadOnlyList<ScreenText> texts, string words) =>
            texts.Any(t => t.Text.IndexOf(words, StringComparison.OrdinalIgnoreCase) >= 0);

        private static void CheckSafe(IReadOnlyList<ScreenText> texts)
        {
            var bad = texts.FirstOrDefault(t => InGameFix.IsDenied(t.Text));
            if (bad != null) throw new UnexpectedScreenException("Unexpected screen (shows \"" + bad.Text + "\"); stopped without clicking.");
        }

        public static bool IsSettingsScreen(IReadOnlyList<ScreenText> texts) =>
            texts.Any(t => t.Y >= 0.88 && Regex.IsMatch(Regex.Replace(t.Text.ToUpperInvariant(), "[^A-Z ]", " ").Trim(), @"(^|\s)BACK$")) && Rows(texts).Count > 0;

        private IReadOnlyList<ScreenText> EnsureTab(IReadOnlyList<ScreenText> texts, string tab, string changedMessage)
        {
            var now = TabTitle(texts);
            if (now == tab) return texts;
            if (now != null) throw new UnexpectedScreenException(changedMessage);
            PauseFull(700);
            texts = Look();
            CheckSafe(texts);
            now = TabTitle(texts);
            if (now == tab) return texts;
            if (now != null) throw new UnexpectedScreenException(changedMessage);
            if (!IsSettingsScreen(texts)) throw new UnexpectedScreenException("Not on the settings screen any more.");
            return texts;
        }

        private void ClickText(ScreenText t)
        {
            if (InGameFix.IsDenied(t.Text)) throw new UnexpectedScreenException("Refused to click \"" + t.Text + "\".");
            _log("click '" + t.Text + "'");
            _screen.Click(t.X, t.Y);
        }

        public static List<ScreenRow> Rows(IReadOnlyList<ScreenText> texts)
        {
            var labels = texts.Where(t => t.X - t.W / 2 > 0.08 && t.X < 0.47 && t.Y > 0.14 && t.Y < 0.93 && t.Text.Length >= 3
                                          && t.Text.Any(char.IsLower) && t.Text.Count(char.IsLetter) >= 3
                                          && t.Text.IndexOf("FPS", StringComparison.Ordinal) < 0).ToList();
            var rows = new List<ScreenRow>();
            foreach (var l in labels)
            {
                if (rows.Any(r => r.Value == l)) continue;
                var value = texts.Where(v => v != l && Math.Abs(v.Y - l.Y) < 0.013 && v.X > l.X + l.W / 2 && v.X < 0.56
                                             && v.Text.Any(char.IsLetterOrDigit) && !IsArrow(v, texts))
                                 .OrderBy(v => v.X).FirstOrDefault();
                if (value != null && labels.Contains(value) && value.X - value.W / 2 < l.X + l.W / 2 + 0.01) value = null;
                rows.Add(new ScreenRow { Label = l, Value = value });
            }
            var values = new HashSet<ScreenText>(rows.Where(r => r.Value != null).Select(r => r.Value));
            return rows.Where(r => !values.Contains(r.Label)).OrderBy(r => r.Label.Y).ToList();
        }

        private static bool IsArrow(ScreenText v, IReadOnlyList<ScreenText> texts)
        {
            if (v.Text.Trim().Length > 1) return false;
            return texts.Any(o => o != v && Math.Abs(o.Y - v.Y) < 0.013 && o.Text.Trim().Length > 1 && o.Text.Any(char.IsLetterOrDigit)
                                  && (Math.Abs(v.X - (o.X + ArrowRight)) < 0.012 || Math.Abs(v.X - (o.X + ArrowLeft)) < 0.012));
        }


        public void WaitForLobby(TimeSpan timeout)
        {
            var end = DateTime.UtcNow + timeout;
            var nextNote = DateTime.UtcNow;
            while (DateTime.UtcNow < end)
            {
                var texts = Look();
                if (DateTime.UtcNow >= nextNote)
                {
                    _log("waiting for the lobby; screen shows: " + string.Join(" | ", texts.OrderBy(t => t.Y).Take(14).Select(t => t.Text)));
                    nextNote = DateTime.UtcNow.AddSeconds(30);
                }
                var popup = PopupButtons.Select(b => FindText(texts, b, 0.15, 0.98)).FirstOrDefault(b => b != null);
                if (popup != null) { ClickText(popup); Pause(2000); continue; }
                var goToLobby = texts.FirstOrDefault(t => t.Y > 0.9 && t.Text.ToUpperInvariant().Contains("GO TO LOBBY"));
                if (IsLobby(texts) && goToLobby != null && _discoverTries++ < 3)
                {
                    ClickText(goToLobby);
                    Pause(3000);
                    continue;
                }
                if (IsLobby(texts) || TabTitle(texts) != null) return;
                Pause(3000);
            }
            throw new UnexpectedScreenException("The game's lobby did not show up.");
        }

        public void OpenSettings()
        {
            for (int attempt = 0; attempt < 3; attempt++)
            {
                var texts = Look();
                if (TabTitle(texts) != null) return;
                if (!IsLobby(texts))
                {
                    _screen.Press("Escape");
                    Pause(1200);
                    continue;
                }
                _log("open menu");
                _screen.Click(AvatarX, AvatarY);
                Pause(1500);
                var panel = Look();
                CheckSafeOutsideLobby(panel);
                if (!IsSideMenu(panel)) { _log("side menu did not open"); Pause(1500); continue; }
                var gear = _screen.FindIcon("gear");
                if (gear == null) throw new UnexpectedScreenException("The settings (gear) icon was not found in the side menu.");
                _log("gear at " + gear.Value.X.ToString("0.###") + "," + gear.Value.Y.ToString("0.###"));
                _screen.Click(gear.Value.X, gear.Value.Y);
                Pause(2500);
                if (TabTitle(Look()) != null) return;
            }
            throw new UnexpectedScreenException("Could not open the game's settings (the game did not react to the clicks).");
        }

        public static bool IsSideMenu(IReadOnlyList<ScreenText> texts) =>
            texts.Count(t => t.X > 0.68 && Regex.IsMatch(t.Text, @"Just you|Not in a game|Invite only|Open mic|^Party$|^Social$|^YOU$", RegexOptions.IgnoreCase)) >= 2;

        private static void CheckSafeOutsideLobby(IReadOnlyList<ScreenText> texts)
        {
            var bad = texts.FirstOrDefault(t => Regex.IsMatch(t.Text, @"\b(PURCHASE|REFUND|SIGN ?OUT|LOG ?OUT|CONFIRM)\b", RegexOptions.IgnoreCase));
            if (bad != null) throw new UnexpectedScreenException("Unexpected screen (shows \"" + bad.Text + "\"); stopped without clicking.");
        }

        public void SelectTab(string title)
        {
            if (title == InGameFix.NeverOpenTab) throw new UnexpectedScreenException("That tab is never opened.");
            var texts = Look();
            var now = TabTitle(texts) ?? throw new UnexpectedScreenException("Not on the settings screen.");
            if (now == title) return;
            var want = Array.IndexOf(InGameFix.Tabs, title);
            if (want < 0) throw new UnexpectedScreenException("Unknown settings tab " + title + ".");
            var order = new[] { 0, -1, 1, -2, 2 }.Select(d => want + d).Where(i => i >= 0 && i < InGameFix.Tabs.Length - 1).ToList();
            foreach (var i in order)
            {
                _log("tab " + i + " for " + title);
                _screen.Click(FirstTabX + TabStep * i, TabY);
                Pause(1500);
                texts = Look();
                now = TabTitle(texts);
                if (now == title) return;
                if (now == null) throw new UnexpectedScreenException("Left the settings screen while choosing a tab.");
            }
            throw new UnexpectedScreenException("Could not find the " + title + " tab.");
        }

        public void LeaveSettings()
        {
            for (int i = 0; i < 5; i++)
            {
                var texts = Look();
                if (IsLobby(texts)) return;
                var dontSave = texts.FirstOrDefault(t => Regex.Replace(t.Text.ToUpperInvariant(), "[^A-Z]", "") == "DONTSAVE");
                if (dontSave != null) { ClickText(dontSave); Pause(1500); continue; }
                _screen.Press("Escape");
                Pause(1200);
            }
        }

        public void DiscardPending()
        {
            if (FindApply(Look()) == null) return;
            _log("discard changes");
            LeaveSettings();
            OpenSettings();
        }


        private double _rowsX = 0.25;
        private int _discoverTries;

        private void ScrollRows(int notches, IReadOnlyList<ScreenText> texts)
        {
            var rows = Rows(texts);
            if (rows.Count > 0) _rowsX = rows.OrderBy(r => Math.Abs(r.Label.Y - 0.5)).First().Label.X;
            _screen.Scroll(_rowsX, 0.5, notches);
            Pause(500);
        }

        private void ScrollToTop()
        {
            var texts = Look();
            for (int i = 0; i < 40; i++)
            {
                ScrollRows(15, texts);
                var next = Look();
                if (Signature(next) == Signature(texts))
                {
                    PauseFull(800);
                    next = Look();
                    if (Signature(next) == Signature(texts)) return;
                }
                texts = next;
            }
        }

        private static string Signature(IReadOnlyList<ScreenText> texts) => string.Join("|", Rows(texts).Select(r => r.Label.Text));

        public ScreenRow FindRow(Func<string, double> score, double minScore, string tab)
        {
            ScrollToTop();
            string last = null;
            for (int page = 0; page < 150; page++)
            {
                var texts = Look();
                CheckSafe(texts);
                texts = EnsureTab(texts, tab, "The settings tab changed by itself.");
                var rows = Rows(texts);
                Remember(tab, rows);
                var best = rows.Select(r => new { r, s = score(r.Label.Text) }).Where(x => x.s >= minScore).OrderByDescending(x => x.s).FirstOrDefault();
                if (best != null && best.r.Label.Y < 0.86) return best.r;
                var sig = Signature(texts);
                if (sig == last)
                {
                    PauseFull(800);
                    texts = Look();
                    CheckSafe(texts);
                    texts = EnsureTab(texts, tab, "The settings tab changed by itself.");
                    if (Signature(texts) == last) return best?.r;
                    continue;
                }
                last = sig;
                ScrollRows(-5, texts);
            }
            return null;
        }

        public List<string> AllRows(string tab)
        {
            FindRow(_ => 0, 2, tab);
            return SeenRows.TryGetValue(tab, out var set) ? set.ToList() : new List<string>();
        }

        private void Remember(string tab, List<ScreenRow> rows)
        {
            if (!SeenRows.TryGetValue(tab, out var set)) SeenRows[tab] = set = new HashSet<string>();
            foreach (var r in rows) set.Add(r.Label.Text);
        }

        public ScreenRow Focus(ScreenRow row, string rowLabel, string tab)
        {
            ClickText(row.Label);
            Pause(700);
            ScreenRow again = null;
            for (int look = 0; look < 2; look++)
            {
                if (look > 0) PauseFull(700);
                var texts = Look();
                CheckSafe(texts);
                texts = EnsureTab(texts, tab, "The settings tab changed after clicking a row.");
                again = Rows(texts).Where(r => Math.Abs(r.Label.Y - row.Label.Y) < 0.03)
                    .OrderByDescending(r => InGameFix.LabelScore(r.Label.Text, rowLabel)).FirstOrDefault();
                if (again != null && InGameFix.LabelScore(again.Label.Text, rowLabel) >= 0.75) break;
            }
            if (again == null || InGameFix.LabelScore(again.Label.Text, rowLabel) < 0.75)
                throw new UnexpectedScreenException("Lost the row \"" + rowLabel + "\" after clicking it.");
            return again;
        }

        private static bool Same(string a, string b) => a == b || (a != null && b != null && InGameFix.SameText(a, b) && InGameFix.Similarity(a, b) >= 0.9);

        private ScreenText ValueAt(double y)
        {
            var row = Rows(Look()).Where(r => Math.Abs(r.Label.Y - y) < 0.015).FirstOrDefault();
            return row?.Value;
        }


        public List<string> LastSeenOptions { get; private set; } = new List<string>();
        public bool LastSeenAllOptions { get; private set; }

        public bool SetByArrows(ScreenRow row, Func<string, bool> matches, Func<string, int> direction = null)
        {
            var value = row.Value ?? throw new UnexpectedScreenException("The row has no value to change.");
            var original = value.Text;
            LastSeenOptions = new List<string> { original };
            LastSeenAllOptions = false;
            if (matches(original)) return true;
            var y = row.Label.Y;
            var vx = value.X;
            var dir = direction?.Invoke(original) ?? 1;
            var clicks = 0;
            var wrapped = false;
            for (int pass = 0; pass < 2 && !wrapped; pass++)
            {
                string prev = original;
                for (int i = 0; i < 40; i++)
                {
                    _screen.Click(vx + (dir > 0 ? ArrowRight : ArrowLeft), y);
                    clicks += dir;
                    Pause(350);
                    var now = ValueAt(y)?.Text;
                    if (now == null) throw new UnexpectedScreenException("Lost the value while changing it.");
                    if (pass == 0 && !LastSeenOptions.Any(o => Same(o, now))) LastSeenOptions.Add(now);
                    if (matches(now)) return true;
                    if (now == prev)
                    {
                        PauseFull(500);
                        now = ValueAt(y)?.Text;
                        if (now == null) throw new UnexpectedScreenException("Lost the value while changing it.");
                        if (matches(now)) return true;
                        if (now == prev) break;
                    }
                    if (Same(now, original)) { wrapped = true; LastSeenAllOptions = pass == 0; break; }
                    if (direction != null && Math.Sign(direction(now)) != dir) break;
                    prev = now;
                }
                dir = -dir;
            }
            for (int i = 0; i < 80 && !Same(ValueAt(y)?.Text, original); i++)
            {
                _screen.Click(vx + (clicks > 0 ? ArrowLeft : ArrowRight), y);
                clicks += clicks > 0 ? -1 : 1;
                Pause(350);
            }
            return false;
        }

        public bool SetSlider(ScreenRow row, double target, double tolerance) => SetSlider(row, target, tolerance, out _);

        public bool SetSlider(ScreenRow row, double target, double tolerance, out double reached)
        {
            var value = row.Value ?? throw new UnexpectedScreenException("The row has no value to change.");
            var y = row.Label.Y;
            var lo = value.X + BarLeft + 0.001;
            var hi = value.X + BarRight - 0.001;
            var shown = InGameFix.ShownNumber(value.Text);
            reached = shown ?? double.NaN;
            if (shown.HasValue && Math.Abs(shown.Value - target) <= tolerance) return true;
            double? best = null;
            double bestX = 0;
            bool below = false, above = false;
            double loVal = double.NegativeInfinity, hiVal = double.PositiveInfinity;
            double minSeen = double.PositiveInfinity, maxSeen = double.NegativeInfinity;
            bool OutOfOrder(double v)
            {
                var slack = tolerance + (maxSeen > minSeen ? 0.02 * (maxSeen - minSeen) : 0);
                return v < loVal - slack || v > hiVal + slack;
            }
            var px = Px;
            for (int i = 0; i < 24 && hi - lo > 0.6 * px; i++)
            {
                var mid = (lo + hi) / 2;
                var now = ClickSlider(mid, y);
                if (now.HasValue && OutOfOrder(now.Value)) { PauseFull(300); now = ReadSlider(y); }
                if (now.HasValue && OutOfOrder(now.Value)) { mid += px; now = ClickSlider(mid, y); }
                if (now == null) { PauseFull(300); now = ReadSlider(y); }
                if (now == null) throw new UnexpectedScreenException("Could not read the slider.");
                if (OutOfOrder(now.Value)) throw new UnexpectedScreenException("The slider reads out of order: " + now.Value.ToString(CultureInfo.InvariantCulture));
                minSeen = Math.Min(minSeen, now.Value); maxSeen = Math.Max(maxSeen, now.Value);
                reached = now.Value;
                if (Math.Abs(now.Value - target) <= tolerance) return true;
                if (best == null || Math.Abs(now.Value - target) < Math.Abs(best.Value - target)) { best = now; bestX = mid; }
                if (now.Value < target) { lo = mid; loVal = now.Value; below = true; } else { hi = mid; hiVal = now.Value; above = true; }
            }
            if (best == null || !below || !above || hi - lo > 1.5 * px || bestX < lo - 3 * px || bestX > hi + 3 * px)
            {
                _log("slider stopped: best " + (best?.ToString(CultureInfo.InvariantCulture) ?? "none") + ", seen below " + below + ", above " + above + ", gap " + (hi - lo).ToString("0.0000", CultureInfo.InvariantCulture));
                return false;
            }
            foreach (var x in new[] { bestX - px, bestX + px, bestX - 2 * px, bestX + 2 * px })
            {
                var now = ClickSlider(x, y);
                if (now == null) continue;
                reached = now.Value;
                if (Math.Abs(now.Value - target) <= tolerance) return true;
                if (Math.Abs(now.Value - target) < Math.Abs(best.Value - target)) { best = now; bestX = x; }
            }
            var goal = Math.Abs(best.Value - target) + tolerance;
            foreach (var x in new[] { bestX, bestX - px, bestX + px, bestX - 2 * px, bestX + 2 * px, bestX })
            {
                var now = ClickSlider(x, y);
                if (now == null) continue;
                reached = now.Value;
                if (Math.Abs(now.Value - target) <= goal)
                {
                    _log("slider settled on " + now.Value.ToString(CultureInfo.InvariantCulture) + " (wanted " + target.ToString(CultureInfo.InvariantCulture) + ")");
                    return true;
                }
            }
            _log("slider could not settle: closest seen " + best.Value.ToString(CultureInfo.InvariantCulture) + ", wanted " + target.ToString(CultureInfo.InvariantCulture));
            return false;
        }

        private double? ClickSlider(double x, double y)
        {
            _screen.Click(x, y);
            Pause(300);
            var now = InGameFix.ShownNumber(ValueAt(y)?.Text);
            _log("slider " + x.ToString("0.0000", CultureInfo.InvariantCulture) + " -> " + (now?.ToString(CultureInfo.InvariantCulture) ?? "unreadable"));
            return now;
        }

        private double? ReadSlider(double y)
        {
            var now = InGameFix.ShownNumber(ValueAt(y)?.Text);
            _log("slider read again -> " + (now?.ToString(CultureInfo.InvariantCulture) ?? "unreadable"));
            return now;
        }

        public bool SetKey(ScreenRow row, int slot, string key)
        {
            _screen.Click(slot == 0 ? KeySlot1X : KeySlot2X, row.Label.Y);
            Pause(700);
            var texts = Look();
            if (!Has(texts, "Press Any Key")) { PauseFull(700); texts = Look(); }
            if (!Has(texts, "Press Any Key")) throw new UnexpectedScreenException("The key box did not open.");
            if (!_screen.Press(key)) { _screen.Press("Escape"); Pause(500); return false; }
            Pause(800);
            texts = Look();
            if (Has(texts, "Press Any Key")) { PauseFull(800); texts = Look(); }
            if (Has(texts, "Press Any Key")) { _screen.Press("Escape"); Pause(500); return false; }
            if (TabTitle(texts) == null) throw new UnexpectedScreenException("The game asked something after the key press: " + string.Join(" ", texts.Take(6).Select(t => t.Text)));
            return true;
        }

        public void ClearKeys(ScreenRow row)
        {
            _log("clear keys of '" + row.Label.Text + "'");
            _screen.Click(KeyClearX, row.Label.Y);
            Pause(700);
            var texts = Look();
            if (TabTitle(texts) == null) { PauseFull(700); texts = Look(); }
            CheckSafe(texts);
            if (TabTitle(texts) == null) throw new UnexpectedScreenException("The game asked something after clearing keys: " + string.Join(" ", texts.Take(6).Select(t => t.Text)));
            if (Has(texts, "Press Any Key")) { _screen.Press("Escape"); Pause(500); throw new UnexpectedScreenException("A key box opened instead of clearing the keys."); }
        }

        public bool Apply()
        {
            var texts = Look();
            var apply = FindApply(texts);
            if (apply == null) return false;
            ClickText(apply);
            Pause(1500);
            if (FindApply(Look()) != null) { PauseFull(1500); if (FindApply(Look()) != null) throw new UnexpectedScreenException("APPLY did not take."); }
            return true;
        }
    }
}
