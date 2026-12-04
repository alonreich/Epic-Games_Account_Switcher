using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Epic_Games_Account_Switcher_Globals;

namespace Epic_Games_Account_Switcher_GameSync
{
    public enum WatchState
    {
        Paused,
        StartingOcr,
        OcrFailed,
        NoGame,
        GameNotInFront,
        CantSee,
        NotVideoTab,
        UnknownAccount,
        Reading,
        Read
    }

    public sealed class WatchUpdate
    {
        public WatchState State { get; set; }
        public string AccountId { get; set; }
        public string AccountName { get; set; }
        /// <summary>Rows on screen now (Reading / Read), with screen positions for the arrow.</summary>
        public IReadOnlyList<SettingRow> Rows { get; set; } = Array.Empty<SettingRow>();
        /// <summary>All saved readings after a Read.</summary>
        public IReadOnlyList<AccountReading> Readings { get; set; }
        public GameCapture.GameWindow Game { get; set; }
    }

    /// <summary>
    /// Auto-detects Fortnite's Settings > Video tab and saves what it shows for the account signed in now.
    /// Every 2 s, only while Fortnite is in front: copy the game's pixels, read the text, and when the same rows are read
    /// twice in a row, save them. Pauses itself after 10 minutes without seeing the Video tab. Never sends input to the game.
    /// </summary>
    public sealed class WatchService : IDisposable
    {
        public static readonly TimeSpan Interval = TimeSpan.FromSeconds(2);
        public static readonly TimeSpan IdlePause = TimeSpan.FromMinutes(10);

        private readonly ReadingStore _store;
        private readonly CancellationTokenSource _cts = new CancellationTokenSource();
        private readonly ManualResetEventSlim _running = new ManualResetEventSlim(false);
        private Thread _thread;
        private OcrReader _ocr;
        private List<SettingRow> _previousRows;
        private long _lastFingerprint;
        private WatchState _lastState;
        private DateTime _lastVideoTabUtc;
        private List<Account> _accounts;
        private DateTime _accountsReadUtc;

        public event Action<WatchUpdate> Updated;

        public WatchService(ReadingStore store) { _store = store; }

        public bool IsWatching => _running.IsSet;

        public void Start()
        {
            _lastVideoTabUtc = DateTime.UtcNow;
            _running.Set();
            if (_thread != null) return;
            _thread = new Thread(Loop) { IsBackground = true, Name = "GameSyncWatch", Priority = ThreadPriority.BelowNormal };
            _thread.Start();
        }

        public void Pause()
        {
            _running.Reset();
            Raise(new WatchUpdate { State = WatchState.Paused });
        }

        private void Loop()
        {
            try
            {
                Raise(new WatchUpdate { State = WatchState.StartingOcr });
                _ocr = new OcrReader();
            }
            catch (Exception ex)
            {
                Globals.WriteToLog("[GAMESYNC] OCR could not start", ex);
                _running.Reset();
                Raise(new WatchUpdate { State = WatchState.OcrFailed });
                return;
            }

            while (!_cts.IsCancellationRequested)
            {
                try { _running.Wait(_cts.Token); } catch (OperationCanceledException) { return; }
                try { Tick(); }
                catch (Exception ex) { Globals.WriteToLog("[GAMESYNC] Watch step failed", ex); }
                if (_cts.Token.WaitHandle.WaitOne(Interval)) return;
            }
        }

        private void Tick()
        {
            if (DateTime.UtcNow - _lastVideoTabUtc > IdlePause) { Pause(); return; }

            var game = GameCapture.FindGame();
            if (game == null) { Report(WatchState.NoGame, game); return; }
            if (game.IsMinimized || !game.IsForeground) { Report(WatchState.GameNotInFront, game); return; }

            var frame = GameCapture.Capture(game);
            if (frame == null || frame.LooksBlack()) { Report(WatchState.CantSee, game); return; }

            // A still menu that was already read: nothing new to read.
            var fingerprint = frame.Fingerprint();
            if (fingerprint == _lastFingerprint && (_lastState == WatchState.Read || _lastState == WatchState.NotVideoTab))
            {
                if (_lastState == WatchState.Read) _lastVideoTabUtc = DateTime.UtcNow;
                return;
            }
            _lastFingerprint = fingerprint;

            var rows = VideoTabParser.Parse(_ocr.Read(frame));
            if (rows.Count == 0) { _previousRows = null; Report(WatchState.NotVideoTab, game); return; }
            _lastVideoTabUtc = DateTime.UtcNow;

            var accounts = SavedAccounts();
            var liveId = AccountService.GetLiveIdentity(accounts.Select(a => a.Id)).AccountId;
            var account = accounts.FirstOrDefault(a => string.Equals(a.Id, liveId, StringComparison.OrdinalIgnoreCase));
            if (account == null) { Report(WatchState.UnknownAccount, game, rows); return; }

            var stable = _previousRows != null && SameRows(rows, _previousRows);
            _previousRows = rows;
            if (!stable) { Report(WatchState.Reading, game, rows, account); return; }

            var readings = _store.Record(account.Id, account.Name, rows, DateTime.UtcNow);
            Report(WatchState.Read, game, rows, account, readings);
        }

        private List<Account> SavedAccounts()
        {
            if (_accounts == null || DateTime.UtcNow - _accountsReadUtc > TimeSpan.FromSeconds(30))
            {
                _accounts = AccountService.GetAccounts();
                _accountsReadUtc = DateTime.UtcNow;
            }
            return _accounts;
        }

        /// <summary>Two reads agree on every label and value (a half-drawn or animating menu doesn't).</summary>
        public static bool SameRows(IReadOnlyList<SettingRow> a, IReadOnlyList<SettingRow> b)
        {
            if (a == null || b == null || a.Count != b.Count) return false;
            for (int i = 0; i < a.Count; i++)
                if (a[i].Key != b[i].Key || SettingsCompare.Normalize(a[i].Value) != SettingsCompare.Normalize(b[i].Value)) return false;
            return true;
        }

        private void Report(WatchState state, GameCapture.GameWindow game, IReadOnlyList<SettingRow> rows = null, Account account = null, IReadOnlyList<AccountReading> readings = null)
        {
            _lastState = state;
            Raise(new WatchUpdate { State = state, Game = game, Rows = rows ?? Array.Empty<SettingRow>(), AccountId = account?.Id, AccountName = account?.Name, Readings = readings });
        }

        private void Raise(WatchUpdate update)
        {
            try { Updated?.Invoke(update); } catch (Exception ex) { Globals.WriteToLog("[GAMESYNC] Update handler failed", ex); }
        }

        public void Dispose()
        {
            _cts.Cancel();
            _running.Set();
            try { _thread?.Join(3000); } catch { }
            _ocr?.Dispose();
        }
    }
}
