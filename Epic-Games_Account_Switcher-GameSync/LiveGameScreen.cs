using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using OpenCvSharp;

namespace Epic_Games_Account_Switcher_GameSync
{
    /// <summary>
    /// The running game for <see cref="SettingsNavigator"/>: screen capture + local OCR to read, <see cref="GameInput"/> to act.
    /// Brings the game to the front before every action and stops when it cannot.
    /// </summary>
    public sealed class LiveGameScreen : IGameScreen, IDisposable
    {
        private readonly OcrReader _ocr = new OcrReader();
        private readonly CancellationToken _ct;
        private GameCapture.GameWindow _game;
        private GameFrame _lastFrame;

        public LiveGameScreen(CancellationToken ct) { _ct = ct; }

        private GameCapture.GameWindow Game()
        {
            if (GameCapture.IsScreenLocked()) throw new UnexpectedScreenException(Epic_Games_Account_Switcher_Globals.L.T("Windows is locked. Fixing needs the PC unlocked (turn off the lock / screen saver while it runs)."), true);
            var g = GameCapture.FindGame();
            if (g == null || g.Width < 200 || g.Height < 200) throw new UnexpectedScreenException("The Fortnite window is gone.");
            return _game = g;
        }

        public IReadOnlyList<ScreenText> Read()
        {
            var game = Game();
            if (game.IsMinimized || !game.IsForeground) GameInput.Focus(game);
            var frame = GameCapture.Capture(game);
            if (frame == null || frame.LooksBlack()) throw new UnexpectedScreenException("Could not see the game window (it may be minimized or covered).");
            _lastFrame = frame;
            return _ocr.Read(frame).Select(b => new ScreenText(b.Text,
                (b.CenterX - game.Left) / game.Width, (b.CenterY - game.Top) / game.Height,
                b.Width / game.Width, b.Height / game.Height)).ToList();
        }

        private void EnsureFront()
        {
            _ct.ThrowIfCancellationRequested();
            var game = Game();
            if (!GameInput.Focus(game)) throw new UnexpectedScreenException("Windows did not bring Fortnite to the front.");
        }

        public void Click(double x, double y)
        {
            EnsureFront();
            GameInput.Click(_game.Left + (int)Math.Round(x * _game.Width), _game.Top + (int)Math.Round(y * _game.Height));
        }

        public bool Press(string key)
        {
            EnsureFront();
            return GameInput.Press(key);
        }

        public void Scroll(double x, double y, int notches)
        {
            EnsureFront();
            GameInput.Scroll(_game.Left + (int)Math.Round(x * _game.Width), _game.Top + (int)Math.Round(y * _game.Height), notches);
        }

        /// <summary>Finds an icon from Models/ui/(name).png (cut from a 2560x1440 screen) in the last captured frame.</summary>
        public (double X, double Y)? FindIcon(string name)
        {
            var path = Path.Combine(AppContext.BaseDirectory, "Models", "ui", name + ".png");
            if (_lastFrame == null || !File.Exists(path)) return null;
            using (var bgra = Mat.FromPixelData(_lastFrame.Height, _lastFrame.Width, MatType.CV_8UC4, _lastFrame.Bgra))
            using (var frame = bgra.CvtColor(ColorConversionCodes.BGRA2BGR))
            using (var raw = Cv2.ImRead(path, ImreadModes.Color))
            using (var icon = raw.Resize(new Size(0, 0), _lastFrame.Height / 1440.0, _lastFrame.Height / 1440.0, InterpolationFlags.Area))
            using (var result = new Mat())
            {
                Cv2.MatchTemplate(frame, icon, result, TemplateMatchModes.CCoeffNormed);
                Cv2.MinMaxLoc(result, out _, out double best, out _, out Point at);
                if (best < 0.8) return null;
                return ((at.X + icon.Width / 2.0) / _lastFrame.Width, (at.Y + icon.Height / 2.0) / _lastFrame.Height);
            }
        }

        public void Wait(int ms)
        {
            if (_ct.WaitHandle.WaitOne(ms)) _ct.ThrowIfCancellationRequested();
        }

        /// <summary>Saves the last captured frame (for the log when something unexpected showed up). Never throws.</summary>
        public void SaveLastFrame(string path)
        {
            try
            {
                if (_lastFrame == null) return;
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                using (var m = Mat.FromPixelData(_lastFrame.Height, _lastFrame.Width, MatType.CV_8UC4, _lastFrame.Bgra)) Cv2.ImWrite(path, m);
            }
            catch { }
        }

        public void Dispose() => _ocr.Dispose();
    }
}
