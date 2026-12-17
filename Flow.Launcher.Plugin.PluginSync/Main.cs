using System.IO;
using System.Net.Http;
using System.Windows.Controls;

namespace Flow.Launcher.Plugin.PluginSync;

public class Main : IPlugin, ISettingProvider
{
    internal const string NewTokenUrl =
        "https://github.com/settings/tokens/new?scopes=gist&description=Flow%20Launcher%20Plugin%20Sync";

    private const string Icon = "Images\\icon.png";

    private IPublicAPI _api = null!;
    private Settings _settings = null!;
    private PluginSynchronizer _synchronizer = null!;
    private bool _running;

    public void Init(PluginInitContext context)
    {
        _api = context.API;
        _settings = _api.LoadSettingJsonStorage<Settings>();
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        var metadata = context.CurrentPluginMetadata;
        var store = new PluginFilesStore(
            Path.GetDirectoryName(metadata.PluginSettingsDirectoryPath)!,
            Path.Combine(metadata.PluginSettingsDirectoryPath, "Backups"));
        // Flow Launcher registered its own exit handler first, so this one runs after it.
        _synchronizer = new PluginSynchronizer(_api, _settings, new GitHubClient(http, _settings), store, metadata.ID,
            action => AppDomain.CurrentDomain.ProcessExit += (_, _) => action());
        Run(_synchronizer.ApplyPendingKeywordsAfterStartupAsync);
    }

    public List<Result> Query(Query query)
    {
        var createToken = CreateResult("Token", "Create a GitHub token with the \"gist\" scope in the browser",
            () => _api.OpenUrl(NewTokenUrl));
        var hasToken = _settings.EncryptedToken != "";
        if (!hasToken && _settings.GistUrl == "")
        {
            createToken.Score = 10;
            return
            [
                createToken,
                CreateResult("Enter a gist URL to pull, or a GitHub token to push", "Open settings, then Plugins > Plugin Sync",
                    _api.OpenSettingDialog),
            ];
        }

        List<Result> results = [];
        if (hasToken)
            results.Add(CreateResult("Push", "Save this computer's plugins and settings to the gist", () => Run(_synchronizer.PushAsync)));
        results.AddRange(
        [
            CreateResult("Pull", "Install the missing plugins and apply the synced settings",
                () => Run(() => _synchronizer.PullAsync(mirror: false))),
            CreateResult("Mirror", "Pull, and uninstall the plugins that are not in the gist",
                () => Run(() => _synchronizer.PullAsync(mirror: true))),
        ]);
        if (_settings.GistId != "")
            results.Add(CreateResult("Open gist", "View the synced list and its history on GitHub",
                () => _api.OpenUrl($"https://gist.github.com/{_settings.GistId}")));

        results.Add(createToken);

        for (var i = 0; i < results.Count; i++) results[i].Score = (results.Count - i) * 10;
        return query.Search == ""
            ? results
            : results.Where(r => _api.FuzzySearch(query.Search, r.Title).IsSearchPrecisionScoreMet()).ToList();
    }

    public Control CreateSettingPanel() => new SettingsPanel(_api, _settings, _synchronizer.GetLocalPlugins());

    private static Result CreateResult(string title, string subTitle, Action action) => new()
    {
        Title = title,
        SubTitle = subTitle,
        IcoPath = Icon,
        Action = _ =>
        {
            action();
            return true;
        },
    };

    private async void Run(Func<Task> operation)
    {
        if (_running)
        {
            _api.ShowMsg("Plugin Sync", "A sync is already running.");
            return;
        }

        _running = true;
        try
        {
            await operation();
        }
        catch (Exception e)
        {
            _api.LogException(nameof(Main), "Sync failed", e);
            _api.ShowMsgError("Plugin Sync", e.Message);
        }
        finally
        {
            _running = false;
        }
    }
}
