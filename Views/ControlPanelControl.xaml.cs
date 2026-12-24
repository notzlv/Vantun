using System;
using Windows.System;
using XrayUI.Helpers;

namespace XrayUI.Views
{
    public sealed partial class ControlPanelControl
    {
        public static double StatusOpacity(bool running) => running ? 1.0 : 0.62;

        private LogWindow? _logWindow;
        private CustomRulesWindow? _customRulesWindow;
        private ConfigProfileWindow? _configProfileWindow;

        public ControlPanelViewModel ViewModel { get; set; } = null!;

        public ControlPanelControl()
        {
            this.InitializeComponent();
            ToolTipService.SetToolTip(LockedModeLabel,Loc.GetString("PreviewConnection_ModeLocked"));
            ToolTipService.SetToolTip(CountryMetric,Loc.GetString("Dash_CountryHint"));
            ToolTipService.SetToolTip(QualityMetric,Loc.GetString("Dash_QualityHint"));
            ToolTipService.SetToolTip(TimeMetric,Loc.GetString("Dash_TimeHint"));
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(PersonalizeButton,Loc.GetString("Settings_Name"));
            ToolTipService.SetToolTip(PersonalizeButton, Loc.GetString("Settings_Name"));
        }

        // Called by MainWindow after ViewModel is assigned (via x:Bind the property is set before Loaded)
        // We wire the event in the Loaded handler to be safe.
        private void UserControl_Loaded(object sender, RoutedEventArgs e)
        {
            ConnectSessionUi();
            ViewModel.ShowLogsRequested         += OnShowLogsRequested;
            ViewModel.ShowCustomRulesRequested  += OnShowCustomRulesRequested;
            ViewModel.ShowConfigProfilesRequested += OnShowConfigProfilesRequested;
        }

        private void UserControl_Unloaded(object sender, RoutedEventArgs e)
        {
            DisconnectSessionUi();
            ViewModel.ShowLogsRequested         -= OnShowLogsRequested;
            ViewModel.ShowCustomRulesRequested  -= OnShowCustomRulesRequested;
            ViewModel.ShowConfigProfilesRequested -= OnShowConfigProfilesRequested;
        }

        private async void GitHubButton_Click(object sender, RoutedEventArgs e)
        {
            await Launcher.LaunchUriAsync(new Uri("https://github.com/notzlv/Vantun"));
        }

        // A mode change is a deliberate click only. Never write a preference from
        // flyout initialization or an IsChecked/selection binding. Keep the existing UAC guard.
        private void SelectConnectionMode(object sender, RoutedEventArgs args)
        {
            if (ViewModel is null || !ViewModel.IsTunToggleEnabled || sender is not MenuFlyoutItem { Tag: string value }) return;
            if (value is not ("tun" or "proxy")) return;
            bool tun = value == "tun";
            if (ViewModel.IsTunMode != tun) ViewModel.IsTunMode = tun;
        }
        public void CloseLogWindow()
        {
            var logWindow = _logWindow;
            if (logWindow is null)
            {
                return;
            }

            _logWindow = null;
            logWindow.Close();
        }

        public void CloseCustomRulesWindow()
        {
            var w = _customRulesWindow;
            if (w is null)
            {
                return;
            }

            _customRulesWindow = null;
            w.Close();
        }

        private void OnShowLogsRequested(object? sender, EventArgs e)
        {
            if (_logWindow is null)
            {
                _logWindow = new LogWindow(
                    ViewModel.XrayService,
                    ViewModel.SettingsService,
                    ViewModel.ReapplyRoutingAsync);
                _logWindow.Closed += (_, _) => _logWindow = null;
            }
            _logWindow.Activate();
        }

        public void CloseConfigProfileWindow()
        {
            var w = _configProfileWindow;
            if (w is null)
            {
                return;
            }

            _configProfileWindow = null;
            w.ForceClose();
        }

        private void OnShowConfigProfilesRequested(
            object? sender, ControlPanelViewModel.ConfigProfileRequest request)
        {
            // Single instance: a second window would hold a stale copy of the profile text and
            // let the two saves overwrite each other.
            if (_configProfileWindow is not null)
            {
                _configProfileWindow.Activate();
                return;
            }

            if ((Application.Current as App)?.Window is not { } mainWindow)
                return;

            _configProfileWindow = new ConfigProfileWindow(mainWindow, request.ViewModel, request.TunSlot);
            _configProfileWindow.Closed += (_, _) => _configProfileWindow = null;
            _configProfileWindow.Activate();
        }

        private void OnShowCustomRulesRequested(object? sender, CustomRulesViewModel vm)
        {
            if (_customRulesWindow is null)
            {
                if ((Application.Current as App)?.Window is not { } mainWindow)
                    return;

                _customRulesWindow = new CustomRulesWindow(mainWindow, vm);
                _customRulesWindow.Closed += (_, _) => _customRulesWindow = null;
            }
            _customRulesWindow.Activate();
        }
    }
}
