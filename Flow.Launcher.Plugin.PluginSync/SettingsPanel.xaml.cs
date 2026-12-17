using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;

namespace Flow.Launcher.Plugin.PluginSync;

public partial class SettingsPanel : UserControl
{
    private readonly IPublicAPI _api;
    private readonly Settings _settings;

    public SettingsPanel(IPublicAPI api, Settings settings, List<SyncedPlugin> plugins)
    {
        _api = api;
        _settings = settings;
        InitializeComponent();
        GistUrlBox.DataContext = settings;
        TokenBox.Password = settings.Token;
        PassphraseBox.Password = settings.Passphrase;
        foreach (var plugin in plugins) PluginList.Children.Add(CreateCheckBox(plugin));
    }

    private CheckBox CreateCheckBox(SyncedPlugin plugin)
    {
        var checkBox = new CheckBox { Content = plugin.Name, IsChecked = !_settings.ExcludedSettings.Contains(plugin.Id) };
        checkBox.Click += (_, _) =>
        {
            if (checkBox.IsChecked == true) _settings.ExcludedSettings.Remove(plugin.Id);
            else _settings.ExcludedSettings.Add(plugin.Id);
            _api.SaveSettingJsonStorage<Settings>();
        };
        return checkBox;
    }

    private void OnGistUrlChanged(object? sender, DataTransferEventArgs e) => _api.SaveSettingJsonStorage<Settings>();

    private void OnTokenChanged(object sender, RoutedEventArgs e)
    {
        _settings.Token = TokenBox.Password.Trim();
        _api.SaveSettingJsonStorage<Settings>();
    }

    private void OnPassphraseChanged(object sender, RoutedEventArgs e)
    {
        _settings.Passphrase = PassphraseBox.Password;
        _api.SaveSettingJsonStorage<Settings>();
    }

    private void OnCreateToken(object sender, RoutedEventArgs e) => _api.OpenUrl(Main.NewTokenUrl);
}
