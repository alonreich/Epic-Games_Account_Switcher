using System.ComponentModel;
using System.Windows;

namespace Epic_Games_Account_Switcher_GameSync
{
    public partial class GameSyncWindow : Window
    {
        private readonly GameSyncViewModel _vm;

        public GameSyncWindow()
        {
            InitializeComponent();
            _vm = new GameSyncViewModel(App.IsDevMode);
            DataContext = _vm;
            Loaded += async (s, e) => await _vm.StartAsync();
        }

        protected override void OnClosing(CancelEventArgs e)
        {
            base.OnClosing(e);
            _vm.Stop();
        }
    }
}
