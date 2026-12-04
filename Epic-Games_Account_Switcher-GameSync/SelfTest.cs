using System;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Epic_Games_Account_Switcher_Globals;
using Newtonsoft.Json;

namespace Epic_Games_Account_Switcher_GameSync
{
    /// <summary>
    /// --selftest &lt;image.png&gt; &lt;rows.json&gt;: runs the real OCR and Video-tab parser on a picture and writes the rows.
    /// Lets the tests check the whole reading path (native OCR libraries included) without the game.
    /// Exit code 0 = rows written, 1 = failure.
    /// </summary>
    public static class SelfTest
    {
        public static int Run(string imagePath, string outPath)
        {
            try
            {
                BitmapSource src;
                using (var fs = File.OpenRead(imagePath))
                    src = BitmapFrame.Create(fs, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                var bgra = new FormatConvertedBitmap(src, PixelFormats.Bgra32, null, 0);
                var pixels = new byte[bgra.PixelWidth * bgra.PixelHeight * 4];
                bgra.CopyPixels(pixels, bgra.PixelWidth * 4, 0);

                using (var ocr = new OcrReader())
                {
                    var boxes = ocr.Read(new GameFrame(pixels, bgra.PixelWidth, bgra.PixelHeight, 0, 0));
                    var rows = VideoTabParser.Parse(boxes);
                    File.WriteAllText(outPath, JsonConvert.SerializeObject(new { IsVideoTab = VideoTabParser.IsVideoTab(boxes), Rows = rows }, Formatting.Indented));
                }
                return 0;
            }
            catch (Exception ex)
            {
                Globals.WriteToLog("[GAMESYNC] Self-test failed", ex);
                try { File.WriteAllText(outPath, JsonConvert.SerializeObject(new { Error = ex.ToString() })); } catch { }
                return 1;
            }
        }
    }
}
