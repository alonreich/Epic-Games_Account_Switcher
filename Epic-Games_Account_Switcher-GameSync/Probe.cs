using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using Epic_Games_Account_Switcher_Globals;
using Newtonsoft.Json;
using OpenCvSharp;

namespace Epic_Games_Account_Switcher_GameSync
{
    /// <summary>
    /// Developer tool (Debug add-on only): --probe &lt;out folder&gt; &lt;steps…&gt; runs steps against the running game and exits.
    /// Used to learn the game's menus when a season changes them. Steps:
    ///   focus | wait &lt;ms&gt; | key &lt;UnrealKey&gt; | click &lt;fx&gt; &lt;fy&gt; | scroll &lt;fx&gt; &lt;fy&gt; &lt;notches&gt; |
    ///   shot &lt;name&gt; (PNG + OCR boxes JSON) | clicktext &lt;text&gt;
    /// fx / fy are fractions (0..1) of the game window. Exit code 0 = all steps ran.
    /// </summary>
    public static class Probe
    {
        /// <summary>
        /// --fix-here &lt;out folder&gt; &lt;key&gt; &lt;from&gt; &lt;to&gt;: runs the real fixer (navigate, APPLY, check in the file, put back)
        /// for one setting on the game that is open now, for the account signed in to the launcher. Exit code 0 = fixed.
        /// </summary>
        /// <summary>
        /// --fix-account &lt;out folder&gt; &lt;account id&gt; &lt;key&gt; &lt;to&gt;: the whole FIX IN GAME run for one setting of one saved
        /// account (switch, start Fortnite, fix, check in the file, close, switch back). Fortnite must be closed. Exit 0 = fixed.
        /// </summary>
        public static int FixAccount(string outDir, string accountId, string key, string to)
        {
            Directory.CreateDirectory(outDir);
            var log = Path.Combine(outDir, "fix-account.log");
            void Log(string s) { lock (log) File.AppendAllText(log, DateTime.Now.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture) + " " + s + Environment.NewLine); }
            try
            {
                var acc = AccountService.GetAccounts().FirstOrDefault(a => string.Equals(a.Id, accountId, StringComparison.OrdinalIgnoreCase));
                if (acc == null) { Log("No saved account with that id."); return 2; }
                var work = new List<FortniteFixer.AccountWork>
                {
                    new FortniteFixer.AccountWork
                    {
                        Account = acc,
                        Todo = r =>
                        {
                            var from = r != null && r.Settings.TryGetValue(key, out var v) ? v.Value : ClientSettingsFile.GameDefault;
                            return SettingsCompare.Normalize(from) == SettingsCompare.Normalize(to) ? new List<TodoItem>()
                                : new List<TodoItem> { new TodoItem { Key = key, Label = key, From = from, To = to } };
                        }
                    }
                };
                var results = System.Threading.Tasks.Task.Run(() => new FortniteFixer(false).RunAsync(work, Log, CancellationToken.None)).GetAwaiter().GetResult();
                foreach (var r in results) Log("RESULT " + r.Key + ": " + r.Outcome + (string.IsNullOrEmpty(r.Detail) ? "" : " (" + r.Detail + ")"));
                // No result = the setting already had that value: nothing to do is success.
                return results.All(r => r.Outcome == FixOutcome.Fixed || r.Outcome == FixOutcome.AlreadyRight) ? 0 : 1;
            }
            catch (Exception ex) { Log("error " + ex); return 1; }
        }

        public static int FixHere(string outDir, string key, string from, string to)
        {
            Directory.CreateDirectory(outDir);
            var log = Path.Combine(outDir, "fix-here.log");
            void Log(string s) => File.AppendAllText(log, DateTime.Now.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture) + " " + s + Environment.NewLine);
            try
            {
                // The account the game itself signed in to (the launcher may have moved on to another one since).
                var id = FortniteLog.Parse(FortniteLog.ReadText()).AccountId;
                var acc = AccountService.GetAccounts().FirstOrDefault(a => string.Equals(a.Id, id, StringComparison.OrdinalIgnoreCase));
                if (acc == null) { Log("The game is not signed in to a saved account."); return 2; }
                var todo = new List<TodoItem> { new TodoItem { Key = key, Label = key, From = from, To = to } };
                var results = new FortniteFixer(false).FixRunningGame(acc, todo, Log, CancellationToken.None);
                foreach (var r in results) Log("RESULT " + r.Key + ": " + r.Outcome + (string.IsNullOrEmpty(r.Detail) ? "" : " (" + r.Detail + ")"));
                return results.All(r => r.Outcome == FixOutcome.Fixed || r.Outcome == FixOutcome.AlreadyRight) ? 0 : 1;
            }
            catch (Exception ex) { Log("error " + ex); return 1; }
        }

        public static int Run(string outDir, string[] steps)
        {
            Directory.CreateDirectory(outDir);
            var log = Path.Combine(outDir, "probe.log");
            void Log(string s) => File.AppendAllText(log, DateTime.Now.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture) + " " + s + Environment.NewLine);
            OcrReader ocr = null;
            try
            {
                var game = GameCapture.FindGame();
                if (game == null) { Log("Fortnite window not found."); return 2; }
                Log($"Game window {game.Width}x{game.Height} at {game.Left},{game.Top}; foreground={game.IsForeground}");
                double F(string s) => double.Parse(s, CultureInfo.InvariantCulture);
                int X(double f) => game.Left + (int)Math.Round(f * game.Width);
                int Y(double f) => game.Top + (int)Math.Round(f * game.Height);

                for (int i = 0; i < steps.Length; i++)
                {
                    var cmd = steps[i].ToLowerInvariant();
                    switch (cmd)
                    {
                        case "focus": Log("focus -> " + GameInput.Focus(game)); break;
                        case "wait": Thread.Sleep(int.Parse(steps[++i], CultureInfo.InvariantCulture)); break;
                        case "key": { var k = steps[++i]; Log("key " + k + " -> " + GameInput.Press(k)); break; }
                        case "click": { var fx = F(steps[++i]); var fy = F(steps[++i]); GameInput.Click(X(fx), Y(fy)); Log($"click {fx} {fy}"); break; }
                        case "scroll": { var fx = F(steps[++i]); var fy = F(steps[++i]); var n = int.Parse(steps[++i], CultureInfo.InvariantCulture); GameInput.Scroll(X(fx), Y(fy), n); Log($"scroll {fx} {fy} {n}"); break; }
                        case "shot":
                            {
                                var name = steps[++i];
                                game = GameCapture.FindGame() ?? game;
                                var frame = GameCapture.Capture(game);
                                if (frame == null) { Log("shot " + name + ": capture failed"); break; }
                                using (var m = Mat.FromPixelData(frame.Height, frame.Width, MatType.CV_8UC4, frame.Bgra)) Cv2.ImWrite(Path.Combine(outDir, name + ".png"), m);
                                ocr = ocr ?? new OcrReader();
                                var boxes = ocr.Read(frame);
                                var rows = boxes.Select(b => new { b.Text, fx = Math.Round((b.CenterX - game.Left) / game.Width, 4), fy = Math.Round((b.CenterY - game.Top) / game.Height, 4), w = (int)b.Width, h = (int)b.Height, s = Math.Round(b.Score, 2) })
                                    .OrderBy(b => b.fy).ThenBy(b => b.fx).ToList();
                                File.WriteAllText(Path.Combine(outDir, name + ".json"), JsonConvert.SerializeObject(rows, Formatting.Indented));
                                Log($"shot {name}: {rows.Count} texts; black={frame.LooksBlack()}");
                                break;
                            }
                        case "clicktext":
                            {
                                var text = steps[++i];
                                var frame = GameCapture.Capture(game);
                                ocr = ocr ?? new OcrReader();
                                var hit = ocr.Read(frame).Where(b => b.Text.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0).OrderByDescending(b => b.Score).FirstOrDefault();
                                if (hit == null) { Log("clicktext " + text + ": not found"); break; }
                                GameInput.Click((int)hit.CenterX, (int)hit.CenterY);
                                Log($"clicktext {text}: clicked '{hit.Text}'");
                                break;
                            }
                        default: Log("unknown step " + steps[i]); return 3;
                    }
                }
                return 0;
            }
            catch (Exception ex)
            {
                Log("error " + ex);
                Globals.WriteToLog("[GAMESYNC] Probe failed", ex);
                return 1;
            }
            finally { ocr?.Dispose(); }
        }
    }
}
