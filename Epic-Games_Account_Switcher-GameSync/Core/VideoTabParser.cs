using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace Epic_Games_Account_Switcher_GameSync
{
    public sealed class OcrBox
    {
        public OcrBox(string text, double centerX, double centerY, double width, double height, float score)
        {
            Text = text ?? ""; CenterX = centerX; CenterY = centerY; Width = width; Height = height; Score = score;
        }
        public string Text { get; }
        public double CenterX { get; }
        public double CenterY { get; }
        public double Width { get; }
        public double Height { get; }
        public float Score { get; }
        public double Left => CenterX - Width / 2;
        public double Right => CenterX + Width / 2;
        public double Top => CenterY - Height / 2;
        public double Bottom => CenterY + Height / 2;
    }

    public sealed class SettingRow
    {
        public string Section { get; set; }
        public string Label { get; set; }
        public string Value { get; set; }
        public double ValueLeft { get; set; }
        public double ValueTop { get; set; }
        public double ValueRight { get; set; }
        public double ValueBottom { get; set; }
        public string Key => SettingKey.Of(Section, Label);
    }

    public static class SettingKey
    {
        public static string Of(string section, string label) => (section ?? "").Trim().ToUpperInvariant() + " | " + (label ?? "").Trim().ToUpperInvariant();
    }

    public static class VideoTabParser
    {
        public const string Menu = "Video";

        public static readonly string[] KnownSections = { "DISPLAY", "GRAPHICS", "GRAPHICS QUALITY", "ADVANCED GRAPHICS", "PERFORMANCE" };

        public static readonly string[] KnownLabels =
        {
            "WINDOW MODE", "RESOLUTION", "VSYNC", "FRAME RATE LIMIT", "RENDERING MODE", "BRIGHTNESS", "USER INTERFACE CONTRAST",
            "COLOR BLIND MODE", "COLOR BLIND STRENGTH", "MOTION BLUR", "QUALITY PRESETS", "3D RESOLUTION", "VIEW DISTANCE",
            "SHADOWS", "ANTI-ALIASING & SUPER RESOLUTION", "TEXTURES", "EFFECTS", "POST PROCESSING", "SHOW FPS",
            "NVIDIA REFLEX LOW LATENCY", "TEMPORAL SUPER RESOLUTION", "NANITE VIRTUALIZED GEOMETRY", "MESHES", "GLOBAL ILLUMINATION", "REFLECTIONS"
        };

        public const int MinKnownLabels = 3;
        public const float MinScore = 0.5f;

        private static readonly Regex Arrows = new Regex(@"[<>‹›«»]", RegexOptions.Compiled);
        private static readonly Regex Spaces = new Regex(@"\s+", RegexOptions.Compiled);

        public static string Clean(string text)
        {
            var t = Arrows.Replace(text ?? "", " ");
            t = Spaces.Replace(t, " ").Trim().Trim(':', '|', '.', '-', '_').Trim();
            return t;
        }

        public static bool IsVideoTab(IEnumerable<OcrBox> boxes)
        {
            if (boxes == null) return false;
            var texts = new HashSet<string>(boxes.Where(b => b.Score >= MinScore).Select(b => Clean(b.Text).ToUpperInvariant()));
            return KnownLabels.Count(texts.Contains) >= MinKnownLabels;
        }

        public static List<SettingRow> Parse(IEnumerable<OcrBox> boxes)
        {
            var result = new List<SettingRow>();
            var list = (boxes ?? Enumerable.Empty<OcrBox>())
                .Where(b => b.Score >= MinScore && !float.IsNaN(b.Score))
                .Select(b => new { Box = b, Text = Clean(b.Text) })
                .Where(x => x.Text.Length > 0)
                .ToList();
            if (!IsVideoTab(list.Select(x => x.Box))) return result;

            string section = "";
            foreach (var line in GroupLines(list.Select(x => x.Box)))
            {
                var cells = line.Select(b => new { Box = b, Text = Clean(b.Text) }).Where(c => c.Text.Length > 0).OrderBy(c => c.Box.Left).ToList();
                if (cells.Count == 0) continue;

                var first = cells[0].Text.ToUpperInvariant();
                if (cells.Count == 1)
                {
                    if (KnownSections.Contains(first)) section = first;
                    continue;
                }
                if (!IsLabel(cells[0].Text)) continue;

                var label = cells[0].Box;
                var valueCells = cells.Skip(1).Where(c => c.Box.Left > label.Right).ToList();
                if (valueCells.Count == 0) continue;

                var value = TrimArrowLookalikes(string.Join(" ", valueCells.Select(c => c.Text)));
                if (value.Length == 0) continue;
                result.Add(new SettingRow
                {
                    Section = section,
                    Label = first,
                    Value = value,
                    ValueLeft = valueCells.Min(c => c.Box.Left),
                    ValueTop = valueCells.Min(c => c.Box.Top),
                    ValueRight = valueCells.Max(c => c.Box.Right),
                    ValueBottom = valueCells.Max(c => c.Box.Bottom)
                });
            }
            return result.GroupBy(r => r.Key).Select(g => g.First()).ToList();
        }

        private static readonly HashSet<string> ArrowLookalikes = new HashSet<string> { "V", "v", "^", "/", "\\", "|", "(", ")", "K", "k" };

        public static string TrimArrowLookalikes(string value)
        {
            var words = (value ?? "").Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).ToList();
            while (words.Count > 1 && ArrowLookalikes.Contains(words[words.Count - 1])) words.RemoveAt(words.Count - 1);
            while (words.Count > 1 && ArrowLookalikes.Contains(words[0])) words.RemoveAt(0);
            return string.Join(" ", words);
        }

        private static bool IsLabel(string text)
        {
            var letters = text.Where(char.IsLetter).ToList();
            return letters.Count >= 2 && letters.All(char.IsUpper);
        }

        private static IEnumerable<List<OcrBox>> GroupLines(IEnumerable<OcrBox> boxes)
        {
            var lines = new List<List<OcrBox>>();
            foreach (var b in boxes.OrderBy(b => b.CenterY))
            {
                var line = lines.LastOrDefault();
                if (line != null)
                {
                    var h = Math.Max(line.Max(x => x.Height), b.Height);
                    var y = line.Average(x => x.CenterY);
                    if (Math.Abs(b.CenterY - y) <= h * 0.6) { line.Add(b); continue; }
                }
                lines.Add(new List<OcrBox> { b });
            }
            return lines;
        }
    }
}
