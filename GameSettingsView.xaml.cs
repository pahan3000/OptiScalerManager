using System;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;

namespace OptiScalerInjector
{
    public partial class GameSettingsView : UserControl
    {
        public GameSettingsView()
        {
            InitializeComponent();
            Loaded += (_, __) =>
            {
                if (TogglesExpander != null) TogglesExpander.IsExpanded = false;
                if (OptionalExpander != null) OptionalExpander.IsExpanded = false;
                if (FrameGenExpander != null) FrameGenExpander.IsExpanded = false;
                if (PresetExpander != null) PresetExpander.IsExpanded = false;
                if (LatencyExpander != null) LatencyExpander.IsExpanded = false;
            };
        }

        private GameSettingsViewModel Vm => DataContext as GameSettingsViewModel;

        private void GlobalSettings_Click(object sender, RoutedEventArgs e)
        {
            var vm = Vm;
            if (vm == null) return;

            var pluginField = typeof(GameSettingsViewModel).GetField("plugin",
                BindingFlags.Instance | BindingFlags.NonPublic);
            var plugin = pluginField?.GetValue(vm) as OptiScalerInjectorPlugin;
            if (plugin == null) return;

            // Close the per-game dialog first, then open the same centered global
            // settings window the hotkey uses (not Playnite's embedded add-on page).
            Window.GetWindow(this)?.Close();
            Application.Current?.Dispatcher.BeginInvoke(new Action(() =>
            {
                try
                {
                    plugin.OpenGlobalSettingsWindow();
                }
                catch (Exception ex)
                {
                    plugin.ShowPopupErrorMessage(
                        "Could not open global settings:\n" + ex.Message,
                        "OptiScaler Injector");
                }
            }));
        }
    }
}
