using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;

namespace Epic_Games_Account_Switcher_GameSync
{
    /// <summary>A piece of text on the game's screen. X / Y are the centre and W / H the size, as fractions (0..1) of the game window.</summary>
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

    /// <summary>The game as the navigator sees it: text read from the screen, and the only actions it may take.</summary>
    public interface IGameScreen
    {
        /// <summary>Captures the game window and reads its text.</summary>
        IReadOnlyList<ScreenText> Read();
        void Click(double x, double y);
        /// <summary>Presses a key by its Unreal name. False when the key cannot be sent.</summary>
        bool Press(string key);
        void Scroll(double x, double y, int notches);
        void Wait(int ms);
        /// <summary>Where a known icon ("gear") is on screen now, found by its picture. Null when it is not there.</summary>
        (double X, double Y)? FindIcon(string name);
        /// <summary>One screen pixel as a fraction of the game window's width (the window size differs from PC to PC).</summary>
        double PixelWidth => 1.0 / 2560;
    }

    /// <summary>Thrown when the screen is not what the navigator expected: it stops instead of clicking blind.</summary>
    public sealed class UnexpectedScreenException : Exception
    {
        public UnexpectedScreenException(string message) : base(message) { }
        /// <param name="forUser">True when <paramref name="message"/> is a localized sentence written for the user; other
        /// messages are technical and only go to the log (the user sees a plain summary).</param>
        public UnexpectedScreenException(string message, bool forUser) : base(message) { ForUser = forUser; }
        public bool ForUser { get; }
    }

    /// <summary>A settings row found on screen: its label, and its value box when the value is text.</summary>
    public sealed class ScreenRow
    {
        public ScreenText Label { get; set; }
        public ScreenText Value { get; set; }
    }

    /// <summary>
    /// Moves through Fortnite's settings screens the way a person does: open the menu, pick the tab, scroll to the row,
    /// change it, APPLY. Reads the screen before every click and only clicks what it has just recognised; stops on
    /// anything unexpected (store, refund, sign-out and similar screens are never clicked: <see cref="InGameFix.Denylist"/>).
    /// Fixed timings, no randomization. Positions are fractions of the game window, measured on the 2026 menus;
    /// unit-tested against a simulated screen.
    /// </summary>
    public sealed class SettingsNavigator
    {
        // Lobby: the avatar (top right) opens the side menu; its gear icon opens Settings.
        public const double AvatarX = 0.943, AvatarY = 0.063, GearX = 0.8117, GearY = 0.066;
        // Settings tab icons: one row at the top, evenly spaced.
        public const double TabY = 0.045, FirstTabX = 0.25, TabStep = 0.05;
        // Around a focused row's value box: the < > arrows, and the slider bar's ends (offsets from the value box centre).
        public const double ArrowLeft = -0.0967, ArrowRight = 0.0963, BarLeft = -0.1073, BarRight = 0.1088;
        // Keyboard Controls, focused row: key slot 1 and 2.
        public const double KeySlot1X = 0.369, KeySlot2X = 0.4313, KeyClearX = 0.490;

        // "KEEP PLAYING" leaves the game's idle "sleep mode" screen (seen 2026-12-07); its other button closes the game and is never clicked.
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

        /// <summary>
        /// Multiplies every wait (Safer 1.6, Normal 1, Faster 0.6: <see cref="FixSpeeds"/>). The screen is still read before
        /// every click, and a reading that may come from a screen not ready yet is read again after a longer wait.
        /// </summary>
        public double Speed { get; set; } = 1.0;

        /// <summary>Labels of every row seen on each tab (the catalogue that keeps the fixer up to date when menus change).</summary>
        public Dictionary<string, HashSet<string>> SeenRows { get; } = new Dictionary<string, HashSet<string>>();

        // ---------- reading the screen ----------

        private IReadOnlyList<ScreenText> Look()
        {
            _ct.ThrowIfCancellationRequested();
            return _screen.Read() ?? Array.Empty<ScreenText>();
        }

        private void Pause(int ms) { _ct.ThrowIfCancellationRequested(); _screen.Wait(Math.Max(100, (int)Math.Round(ms * Speed))); }

        /// <summary>A wait that is never shortened (used before deciding something from a reading that may be early).</summary>
        private void PauseFull(int ms) { _ct.ThrowIfCancellationRequested(); _screen.Wait(Math.Max(ms, (int)Math.Round(ms * Speed))); }

        /// <summary>One screen pixel across the window (slider steps are whole pixels at any window size).</summary>
        private double Px => _screen.PixelWidth > 0 && _screen.PixelWidth < 0.01 ? _screen.PixelWidth : 1.0 / 2560;

        public static bool IsLobby(IReadOnlyList<ScreenText> texts) =>
            texts.Any(t => t.Y < 0.1 && InGameFix.SameText(t.Text, "PLAY")) &&
            texts.Any(t => t.Y < 0.1 && (InGameFix.SameText(t.Text, "LOCKER") || InGameFix.SameText(t.Text, "SHOP") || t.Text.ToUpperInvariant().Contains("LOCKER")));

        /// <summary>The settings tab shown now (its title under the tab icons), or null when this is not the settings screen.</summary>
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

        /// <summary>The APPLY button of the bottom bar. OCR reads its key hint with it ("A APPLY", "AAPPLY") or apart ("APPLY").</summary>
        public static ScreenText FindApply(IReadOnlyList<ScreenText> texts) =>
            // The key icon in front of it is read as one or two stray letters: "A APPLY", "IAPPLY" (2026-12-07).
            texts.Where(t => t.Y >= 0.88 && Regex.IsMatch(Regex.Replace(t.Text.ToUpperInvariant(), "[^A-Z ]", " ").Trim(), @"^([A-Z]{1,2}\s*)?APPLY$"))
                 .OrderByDescending(t => t.Text.Length).FirstOrDefault();

        private static bool Has(IReadOnlyList<ScreenText> texts, string words) =>
            texts.Any(t => t.Text.IndexOf(words, StringComparison.OrdinalIgnoreCase) >= 0);

        /// <summary>Stops when a settings screen shows store / refund / account text: the menus are not where they should be.</summary>
        private static void CheckSafe(IReadOnlyList<ScreenText> texts)
        {
            var bad = texts.FirstOrDefault(t => InGameFix.Denylist.IsMatch(t.Text));
            if (bad != null) throw new UnexpectedScreenException("Unexpected screen (shows \"" + bad.Text + "\"); stopped without clicking.");
        }

        private void ClickText(ScreenText t)
        {
            if (InGameFix.Denylist.IsMatch(t.Text)) throw new UnexpectedScreenException("Refused to click \"" + t.Text + "\".");
            _log("click '" + t.Text + "'");
            _screen.Click(t.X, t.Y);
        }

        /// <summary>
        /// Rows on the settings screen: labels in the rows column (sentence case, so section headings in capitals and the
        /// tab list are left out), each with the text value on the same line, if any.
        /// </summary>
        public static List<ScreenRow> Rows(IReadOnlyList<ScreenText> texts)
        {
            // Left edge, not centre: short labels of a focused row ("Jump") start at ~0.10 while the section list on the left
            // (Release-44.00 Keyboard Controls) ends before 0.08.
            var labels = texts.Where(t => t.X - t.W / 2 > 0.08 && t.X < 0.47 && t.Y > 0.14 && t.Y < 0.93 && t.Text.Length >= 3
                                          && t.Text.Any(char.IsLower) && t.Text.Count(char.IsLetter) >= 3
                                          && t.Text.IndexOf("FPS", StringComparison.Ordinal) < 0).ToList();
            var rows = new List<ScreenRow>();
            foreach (var l in labels)
            {
                // The value box: right of the label's text, on the same line. A short value ("Off") is not a label.
                if (rows.Any(r => r.Value == l)) continue;
                // The < > arrows of a focused row are read as text too ("<", ">" or a stray "1"): a value has a letter or
                // digit and is not where an arrow is.
                var value = texts.Where(v => v != l && Math.Abs(v.Y - l.Y) < 0.013 && v.X > l.X + l.W / 2 && v.X < 0.56
                                             && v.Text.Any(char.IsLetterOrDigit) && !IsArrow(v, texts))
                                 .OrderBy(v => v.X).FirstOrDefault();
                if (value != null && labels.Contains(value) && value.X - value.W / 2 < l.X + l.W / 2 + 0.01) value = null;
                rows.Add(new ScreenRow { Label = l, Value = value });
            }
            // A text that is some other row's value is not a row of its own.
            var values = new HashSet<ScreenText>(rows.Where(r => r.Value != null).Select(r => r.Value));
            return rows.Where(r => !values.Contains(r.Label)).OrderBy(r => r.Label.Y).ToList();
        }

        /// <summary>A short text at an arrow's place next to a wider value on the same line.</summary>
        private static bool IsArrow(ScreenText v, IReadOnlyList<ScreenText> texts)
        {
            if (v.Text.Trim().Length > 1) return false;
            return texts.Any(o => o != v && Math.Abs(o.Y - v.Y) < 0.013 && o.Text.Trim().Length > 1 && o.Text.Any(char.IsLetterOrDigit)
                                  && (Math.Abs(v.X - (o.X + ArrowRight)) < 0.012 || Math.Abs(v.X - (o.X + ArrowLeft)) < 0.012));
        }

        // ---------- lobby and settings ----------

        /// <summary>Waits for the lobby, dismissing the news / promo pop-ups that cover it after sign-in.</summary>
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
                    // The Discover page (game list): its button leads to the lobby, where the avatar menu works.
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
                    // Something covers the lobby (a pop-up or a menu): Escape closes menus; the lobby itself ignores it.
                    _screen.Press("Escape");
                    Pause(1200);
                    continue;
                }
                _log("open menu");
                _screen.Click(AvatarX, AvatarY);
                Pause(1500);
                var panel = Look();
                CheckSafeOutsideLobby(panel);
                // Click the gear only when the side menu is really open and the gear is found by its picture: other
                // icons in that row open menus with Exit in them.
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

        /// <summary>The side menu the avatar opens: party / social text on the right.</summary>
        public static bool IsSideMenu(IReadOnlyList<ScreenText> texts) =>
            texts.Count(t => t.X > 0.68 && Regex.IsMatch(t.Text, @"Just you|Not in a game|Invite only|Open mic|^Party$|^Social$|^YOU$", RegexOptions.IgnoreCase)) >= 2;

        private static void CheckSafeOutsideLobby(IReadOnlyList<ScreenText> texts)
        {
            // The side menu lists the account and party; only refuse screens that show buying, refunds or signing out.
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
            // Expected place first, then its neighbours (tabs move when a season adds or removes one). Never the last tab.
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

        /// <summary>Leaves the settings for the lobby. Changes not applied yet are dropped (DON'T SAVE).</summary>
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

        /// <summary>Drops changes not applied yet (leave the settings with DON'T SAVE) and opens the settings again.</summary>
        public void DiscardPending()
        {
            if (FindApply(Look()) == null) return;
            _log("discard changes");
            LeaveSettings();
            OpenSettings();
        }

        // ---------- finding a row ----------

        private double _rowsX = 0.25;
        private int _discoverTries;

        private void ScrollRows(int notches, IReadOnlyList<ScreenText> texts)
        {
            // Scroll over a row label, never over a value: a slider under the pointer must not move.
            var rows = Rows(texts);
            if (rows.Count > 0) _rowsX = rows.OrderBy(r => Math.Abs(r.Label.Y - 0.5)).First().Label.X;
            _screen.Scroll(_rowsX, 0.5, notches);
            Pause(500);
        }

        private void ScrollToTop()
        {
            // Long tabs (Keyboard Controls has 100+ rows and moves about a row per 3 notches, 2026-12-07) need many turns.
            var texts = Look();
            for (int i = 0; i < 40; i++)
            {
                ScrollRows(15, texts);
                var next = Look();
                if (Signature(next) == Signature(texts))
                {
                    // Scrolling is animated: look again after a full wait before calling it the top.
                    PauseFull(800);
                    next = Look();
                    if (Signature(next) == Signature(texts)) return;
                }
                texts = next;
            }
        }

        private static string Signature(IReadOnlyList<ScreenText> texts) => string.Join("|", Rows(texts).Select(r => r.Label.Text));

        /// <summary>Scrolls the current tab from the top until a row matches. Null when the tab has no such row.</summary>
        public ScreenRow FindRow(Func<string, double> score, double minScore, string tab)
        {
            ScrollToTop();
            string last = null;
            for (int page = 0; page < 150; page++)
            {
                var texts = Look();
                CheckSafe(texts);
                if (TabTitle(texts) != tab) throw new UnexpectedScreenException("The settings tab changed by itself.");
                var rows = Rows(texts);
                Remember(tab, rows);
                var best = rows.Select(r => new { r, s = score(r.Label.Text) }).Where(x => x.s >= minScore).OrderByDescending(x => x.s).FirstOrDefault();
                // Rows at the very bottom can be half hidden by the APPLY bar: scroll them up first.
                if (best != null && best.r.Label.Y < 0.86) return best.r;
                var sig = Signature(texts);
                if (sig == last)
                {
                    // Scrolling is animated: the same rows may only mean the list has not moved yet. Look again after a full wait.
                    PauseFull(800);
                    texts = Look();
                    CheckSafe(texts);
                    if (TabTitle(texts) != tab) throw new UnexpectedScreenException("The settings tab changed by itself.");
                    if (Signature(texts) == last) return best?.r;
                    continue;
                }
                last = sig;
                ScrollRows(-5, texts);
            }
            return null;
        }

        /// <summary>Every row label on the current tab (scrolling through it once).</summary>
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

        /// <summary>Clicks a row's label so it gets the focus (its arrows / slider / key boxes become active) and reads it again.</summary>
        public ScreenRow Focus(ScreenRow row, string rowLabel, string tab)
        {
            ClickText(row.Label);
            Pause(700);
            ScreenRow again = null;
            for (int look = 0; look < 2; look++)
            {
                // The row moves when it gets the focus: a reading taken mid-move is read again after a full wait.
                if (look > 0) PauseFull(700);
                var texts = Look();
                CheckSafe(texts);
                if (TabTitle(texts) != tab) throw new UnexpectedScreenException("The settings tab changed after clicking a row.");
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

        // ---------- changing a value ----------

        /// <summary>Clicks the row's arrows until the value box shows <paramref name="matches"/>. Puts the value back when no option fits.</summary>
        public bool SetByArrows(ScreenRow row, Func<string, bool> matches, Func<string, int> direction = null)
        {
            var value = row.Value ?? throw new UnexpectedScreenException("The row has no value to change.");
            var original = value.Text;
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
                    if (matches(now)) return true;
                    if (now == prev)
                    {
                        // Same value: the end of the list, or a screen not redrawn yet. Look again after a full wait.
                        PauseFull(500);
                        now = ValueAt(y)?.Text;
                        if (now == null) throw new UnexpectedScreenException("Lost the value while changing it.");
                        if (matches(now)) return true;
                        if (now == prev) break; // end of the list
                    }
                    if (Same(now, original)) { wrapped = true; break; } // the options go round: all seen
                    if (direction != null && Math.Sign(direction(now)) != dir) break; // went past a number
                    prev = now;
                }
                dir = -dir;
            }
            // No option fits: step back to where it was.
            for (int i = 0; i < 80 && !Same(ValueAt(y)?.Text, original); i++)
            {
                _screen.Click(vx + (clicks > 0 ? ArrowLeft : ArrowRight), y);
                clicks += clicks > 0 ? -1 : 1;
                Pause(350);
            }
            return false;
        }

        public bool SetSlider(ScreenRow row, double target, double tolerance) => SetSlider(row, target, tolerance, out _);

        /// <summary>
        /// Clicks along the slider bar until it shows <paramref name="target"/>. One pixel of the bar can move the value by
        /// more than the screen's digits (Targeting Sensitivity: about 0.2% a pixel at 2560 wide), so when the bar is narrowed
        /// to a pixel it settles on the closest value it saw on either side of the target. <paramref name="reached"/> is the
        /// value the screen shows at the end. False when the target is off the bar or the bar did not react.
        /// </summary>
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
            // A value left of a click can't be higher, nor one right of it lower (a little play allowed).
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
                // OCR can misread a value the bar's marker runs through ("75.6%" read as "1", 2026-12-07): a reading that
                // breaks the bar's order is read again, then tried one pixel over; if it still makes no sense, stop.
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
            // Down to a pixel with values seen on both sides, and the closest value seen right there: it is as near as the bar goes.
            if (best == null || !below || !above || hi - lo > 1.5 * px || bestX < lo - 3 * px || bestX > hi + 3 * px)
            {
                _log("slider stopped: best " + (best?.ToString(CultureInfo.InvariantCulture) ?? "none") + ", seen below " + below + ", above " + above + ", gap " + (hi - lo).ToString("0.0000", CultureInfo.InvariantCulture));
                return false;
            }
            // Bisection only visits some pixels: the ones right next to the best (one and two pixels of this window) may be closer still.
            foreach (var x in new[] { bestX - px, bestX + px, bestX - 2 * px, bestX + 2 * px })
            {
                var now = ClickSlider(x, y);
                if (now == null) continue;
                reached = now.Value;
                if (Math.Abs(now.Value - target) <= tolerance) return true;
                if (Math.Abs(now.Value - target) < Math.Abs(best.Value - target)) { best = now; bestX = x; }
            }
            // The bar has play: the same pixel can show a neighbouring value depending on the side the pointer came from
            // (seen 2026-12-07). So the best spot and its neighbours are tried again, and the first one that shows a value as
            // close as the best seen is where it stays; the value is read after every click, never assumed.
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

        /// <summary>Clicks the slider bar at <paramref name="x"/> and reads the value it shows then. Null when unreadable.</summary>
        private double? ClickSlider(double x, double y)
        {
            _screen.Click(x, y);
            Pause(300);
            var now = InGameFix.ShownNumber(ValueAt(y)?.Text);
            _log("slider " + x.ToString("0.0000", CultureInfo.InvariantCulture) + " -> " + (now?.ToString(CultureInfo.InvariantCulture) ?? "unreadable"));
            return now;
        }

        /// <summary>Reads the slider's value again without clicking.</summary>
        private double? ReadSlider(double y)
        {
            var now = InGameFix.ShownNumber(ValueAt(y)?.Text);
            _log("slider read again -> " + (now?.ToString(CultureInfo.InvariantCulture) ?? "unreadable"));
            return now;
        }

        /// <summary>Puts a key in a binding slot: click the slot, wait for "Press Any Key", press the key.</summary>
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
            // A question (for example: this key is used by another action) is never answered: stop and drop the change.
            if (TabTitle(texts) == null) throw new UnexpectedScreenException("The game asked something after the key press: " + string.Join(" ", texts.Take(6).Select(t => t.Text)));
            return true;
        }

        /// <summary>Empties both key boxes of a focused Keyboard Controls row (its X button), then checks the settings screen is still there.</summary>
        public void ClearKeys(ScreenRow row)
        {
            _log("clear keys of '" + row.Label.Text + "'");
            _screen.Click(KeyClearX, row.Label.Y);
            Pause(700);
            var texts = Look();
            if (TabTitle(texts) == null) { PauseFull(700); texts = Look(); }
            CheckSafe(texts);
            // A question is never answered: stop and drop the change.
            if (TabTitle(texts) == null) throw new UnexpectedScreenException("The game asked something after clearing keys: " + string.Join(" ", texts.Take(6).Select(t => t.Text)));
            if (Has(texts, "Press Any Key")) { _screen.Press("Escape"); Pause(500); throw new UnexpectedScreenException("A key box opened instead of clearing the keys."); }
        }

        /// <summary>Presses APPLY (bottom bar) and checks it went away. False when there was nothing to apply.</summary>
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
