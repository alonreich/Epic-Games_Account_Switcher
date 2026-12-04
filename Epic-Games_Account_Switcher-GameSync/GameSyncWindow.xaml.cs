using System;
using System.ComponentModel;
using System.Windows;

namespace Epic_Games_Account_Switcher_GameSync
{
    public partial class GameSyncWindow : Window
    {
        private readonly WatchService _watch;
        private readonly GameSyncViewModel _vm;
        private readonly ArrowOverlay _arrow = new ArrowOverlay();

        public GameSyncWindow()
        {
            InitializeComponent();
            var store = new ReadingStore();
            _watch = new WatchService(store);
            _vm = new GameSyncViewModel(store, _watch);
            DataContext = _vm;
            _watch.Updated += u => Dispatcher.BeginInvoke(new Action(() => _vm.OnUpdate(u)));
            _vm.ArrowChanged += UpdateArrow;
        }

        private void UpdateArrow()
        {
            var target = _vm.ShowArrow && _vm.IsGuiding ? _vm.ArrowTarget : null;
            var game = _vm.Game;
            if (target == null || game == null || !game.IsForeground) { _arrow.Hide(); return; }
            _arrow.PointAt(game, target);
        }

        protected override void OnClosing(CancelEventArgs e)
        {
            base.OnClosing(e);
            try { _arrow.Close(); } catch { }
            _watch.Dispose();
        }
    }
}
