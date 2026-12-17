using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Threading;
using NSubstitute;
using Xunit;

namespace Flow.Launcher.Plugin.PluginSync.Tests;

public sealed class SyncTests : IDisposable
{
    private const string OwnId = "SELF";
    private const string Passphrase = "correct horse battery";
    private readonly string _root = Directory.CreateTempSubdirectory("plugin-sync-").FullName;
    private Action? _atExit;
    private readonly FakeGitHub _gitHub = new();
    private readonly IPublicAPI _api = Substitute.For<IPublicAPI>();
    private readonly Settings _settings = new() { Token = "secret" };
    private readonly List<PluginPair> _plugins = [];
    private readonly PluginSynchronizer _synchronizer;

    public SyncTests()
    {
        _api.GetDataDirectory().Returns(@"C:\Flow");
        _api.GetAllPlugins().Returns(_ => _plugins.ToList());
        _api.GetAllInitializedPlugins(true).Returns(_ => _plugins.ToList());
        _api.InstallPlugin(default!, default!).ReturnsForAnyArgs(true);
        _api.UninstallPluginAsync(default!).ReturnsForAnyArgs(true);
        _api.GetPluginManifest().Returns([new UserPlugin { ID = "store", Name = "Store", Version = "2.0", UrlDownload = "https://x/store.zip" }]);
        Answer(MessageBoxResult.Yes);
        _api.When(a => a.AddActionKeyword(Arg.Any<string>(), Arg.Any<string>()))
            .Do(c => Find(c.ArgAt<string>(0)).ActionKeywords.Add(c.ArgAt<string>(1)));
        _api.When(a => a.RemoveActionKeyword(Arg.Any<string>(), Arg.Any<string>()))
            .Do(c => Find(c.ArgAt<string>(0)).ActionKeywords.Remove(c.ArgAt<string>(1)));
        AddLocal(OwnId, "sync");
        AddLocal("bundled", "b", @"C:\Program Files\Flow\Plugins\bundled");
        _synchronizer = new PluginSynchronizer(_api, _settings, new GitHubClient(new HttpClient(_gitHub), _settings),
            new PluginFilesStore(SettingsRoot, BackupRoot), OwnId, action => _atExit += action);
    }

    private string SettingsRoot => Path.Combine(_root, "Settings");

    private string BackupRoot => Path.Combine(_root, "Backups");

    public void Dispose() => Directory.Delete(_root, true);

    [Fact]
    public async Task Settings_round_trip_encrypted_and_are_written_only_at_exit()
    {
        _settings.Passphrase = Passphrase;
        AddLocal("a", "k");
        WriteSettings("a", "from-pc-1");
        File.WriteAllText(Path.Combine(SettingsRoot, "a", "Settings.json.bak"), "old");
        await _synchronizer.PushAsync();
        var pushed = SettingsVault.Decrypt(_gitHub.Settings!, Passphrase)["a"];
        Assert.Equal(["Settings.json"], pushed.Files.Keys);
        Assert.DoesNotContain("from-pc-1", _gitHub.Content);

        WriteSettings("a", "from-pc-2");
        await _synchronizer.PullAsync(mirror: false);
        _api.Received(1).RestartApp();
        Assert.Equal("from-pc-2", ReadSettings("a"));

        _atExit!();
        Assert.Equal("from-pc-1", ReadSettings("a"));
        var backup = Assert.Single(Directory.GetFiles(BackupRoot, "*", SearchOption.AllDirectories));
        Assert.Equal("from-pc-2", File.ReadAllText(backup));
    }

    [Fact]
    public async Task Settings_of_a_newly_installed_plugin_are_written()
    {
        _settings.Passphrase = Passphrase;
        SetRemote(Remote("store"));
        SetRemoteSettings("store", "synced");
        await _synchronizer.PullAsync(mirror: false);
        _atExit!();
        Assert.Equal("synced", ReadSettings("store"));
    }

    [Fact]
    public async Task Excluded_settings_are_not_pulled_and_stay_in_the_gist_on_push()
    {
        _settings.Passphrase = Passphrase;
        _settings.ExcludedSettings = ["A"];
        AddLocal("a", "k");
        WriteSettings("a", "local");
        SetRemote(Remote("a"));
        SetRemoteSettings("a", "remote");

        await _synchronizer.PullAsync(mirror: false);
        Assert.Null(_atExit);
        await _synchronizer.PushAsync();
        var kept = SettingsVault.Decrypt(_gitHub.Settings!, Passphrase)["a"].Files["Settings.json"];
        Assert.Equal("remote", Encoding.UTF8.GetString(kept));
    }

    [Fact]
    public async Task Without_passphrase_settings_are_neither_pushed_nor_erased()
    {
        AddLocal("a", "k");
        WriteSettings("a", "local");
        await _synchronizer.PushAsync();
        Assert.Null(_gitHub.Settings);

        SetRemoteSettings("a", "remote");
        var before = _gitHub.Settings;
        await _synchronizer.PushAsync();
        Assert.Equal(before, _gitHub.Settings);
    }

    [Fact]
    public async Task Wrong_passphrase_stops_the_pull_and_push_asks_before_replacing()
    {
        _settings.Passphrase = "another passphrase";
        AddLocal("a", "k");
        SetRemote(Remote("a"));
        SetRemoteSettings("a", "remote");
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => _synchronizer.PullAsync(mirror: false));
        Assert.Contains("passphrase", error.Message);

        Answer(MessageBoxResult.No);
        await _synchronizer.PushAsync();
        Assert.Empty(_gitHub.Writes);
    }

    [Fact]
    public async Task Short_passphrase_is_refused()
    {
        _settings.Passphrase = "short";
        await Assert.ThrowsAsync<InvalidOperationException>(_synchronizer.PushAsync);
        Assert.Empty(_gitHub.Writes);
    }

    [Fact]
    public void Altered_data_is_rejected()
    {
        var data = Convert.FromBase64String(SettingsVault.Encrypt([], Passphrase));
        data[^1] ^= 1;
        Assert.ThrowsAny<CryptographicException>(() => SettingsVault.Decrypt(Convert.ToBase64String(data), Passphrase));
    }

    [Theory]
    [InlineData("..", "x")]
    [InlineData(".", "x")]
    [InlineData("", "x")]
    [InlineData("a/../..", "x")]
    [InlineData("a", "../b/x")]
    [InlineData("a", "C:/x")]
    public void Paths_outside_the_plugin_folder_are_rejected(string directory, string file)
    {
        var store = new PluginFilesStore(SettingsRoot, BackupRoot);
        var files = new PluginFiles(directory, new() { [file] = [] });
        Assert.Throws<InvalidDataException>(() => store.HasChanges(files));
        Assert.Throws<InvalidDataException>(() => store.Write(files));
    }

    private void WriteSettings(string id, string content)
    {
        Directory.CreateDirectory(Path.Combine(SettingsRoot, id));
        File.WriteAllText(Path.Combine(SettingsRoot, id, "Settings.json"), content);
    }

    private string ReadSettings(string id) => File.ReadAllText(Path.Combine(SettingsRoot, id, "Settings.json"));

    private void SetRemoteSettings(string id, string content) => _gitHub.Settings = SettingsVault.Encrypt(
        new() { [id] = new PluginFiles(id, new() { ["Settings.json"] = Encoding.UTF8.GetBytes(content) }) }, Passphrase);

    [Fact]
    public void Token_is_encrypted_in_the_saved_settings()
    {
        Assert.DoesNotContain("secret", JsonSerializer.Serialize(_settings));
        Assert.Equal("secret", JsonSerializer.Deserialize<Settings>(JsonSerializer.Serialize(_settings))!.Token);
    }

    [Fact]
    public async Task Push_creates_a_private_gist_then_updates_it()
    {
        AddLocal("a", "ka");
        await _synchronizer.PushAsync();
        await _synchronizer.PushAsync();

        Assert.Equal(["POST", "PATCH"], _gitHub.Writes);
        Assert.False(_gitHub.LastCreatedPublic);
        Assert.Equal("https://gist.github.com/a1", _settings.GistUrl);
        var plugin = Assert.Single(Snapshot.FromJson(_gitHub.Content!).Plugins);
        Assert.Equal("a", plugin.Id);
        Assert.Equal(["ka"], plugin.ActionKeywords);
    }

    [Fact]
    public async Task Push_asks_before_dropping_plugins_from_the_gist()
    {
        SetRemote(Remote("other"));
        Answer(MessageBoxResult.No);
        await _synchronizer.PushAsync();
        Assert.Empty(_gitHub.Writes);
    }

    [Fact]
    public async Task Pull_installs_missing_plugins_and_restarts()
    {
        SetRemote(Remote("STORE", keyword: "custom"), Remote("gh", "https://github.com/me/repo"), Remote("lost"));
        AddLocal("extra", "e");
        await _synchronizer.PullAsync(mirror: false);

        _api.Received(1).InstallPlugin(Arg.Is<UserPlugin>(p => p.ID == "store"), Arg.Any<string>());
        _api.Received(1).InstallPlugin(Arg.Is<UserPlugin>(p => p.ID == "gh" && p.Version == "1.2"), Arg.Any<string>());
        _api.ReceivedWithAnyArgs(2).InstallPlugin(default!, default!);
        await _api.DidNotReceiveWithAnyArgs().UninstallPluginAsync(default!);
        _api.Received(1).RestartApp();
        Assert.Equal(["custom"], _settings.PendingKeywords["STORE"]);
        Assert.Equal("https://gist.github.com/a1", _settings.GistUrl);
    }

    [Fact]
    public async Task Keywords_are_applied_after_the_restart()
    {
        AddLocal("store", "default");
        _settings.PendingKeywords = new() { ["STORE"] = ["custom"] };
        await _synchronizer.ApplyPendingKeywordsAfterStartupAsync();

        Assert.Equal(["custom"], Find("store").ActionKeywords);
        Assert.Empty(_settings.PendingKeywords);
    }

    [Fact]
    public async Task Pull_changes_keywords_without_restarting()
    {
        AddLocal("a", "old");
        SetRemote(Remote("a", keyword: "new"));
        await _synchronizer.PullAsync(mirror: false);

        Assert.Equal(["new"], Find("a").ActionKeywords);
        _api.DidNotReceive().RestartApp();
    }

    [Fact]
    public async Task Mirror_uninstalls_only_extra_external_plugins()
    {
        AddLocal("a", "k");
        AddLocal("extra", "e");
        SetRemote(Remote("a"));
        await _synchronizer.PullAsync(mirror: true);

        await _api.Received(1).UninstallPluginAsync(Arg.Is<PluginMetadata>(m => m.ID == "extra"), false);
        await _api.ReceivedWithAnyArgs(1).UninstallPluginAsync(default!);
    }

    [Fact]
    public async Task Declining_a_mirror_changes_nothing()
    {
        AddLocal("extra", "e");
        SetRemote(Remote("store"));
        Answer(MessageBoxResult.No);
        await _synchronizer.PullAsync(mirror: true);

        _api.DidNotReceiveWithAnyArgs().InstallPlugin(default!, default!);
        await _api.DidNotReceiveWithAnyArgs().UninstallPluginAsync(default!);
        Assert.Empty(_settings.PendingKeywords);
    }

    [Fact]
    public async Task Failed_install_is_reported_and_does_not_restart()
    {
        SetRemote(Remote("store"));
        _api.InstallPlugin(default!, default!).ReturnsForAnyArgs(false);
        await _synchronizer.PullAsync(mirror: false);

        _api.DidNotReceive().RestartApp();
        _api.Received(1).ShowMsgBox(Arg.Is<string>(m => m.Contains("could not be processed")), Arg.Any<string>(),
            MessageBoxButton.OK, MessageBoxImage.Warning, Arg.Any<MessageBoxResult>());
    }

    [Fact]
    public async Task Pull_needs_only_the_gist_url()
    {
        RemoveToken();
        _settings.GistUrl = "https://gist.github.com/me/a1";
        SetRemote(Remote("store"), Remote("gh", "https://github.com/me/repo"));
        await _synchronizer.PullAsync(mirror: false);
        _api.ReceivedWithAnyArgs(2).InstallPlugin(default!, default!);
    }

    [Fact]
    public async Task Push_without_token_is_refused()
    {
        RemoveToken();
        _settings.GistUrl = "https://gist.github.com/a1";
        var error = await Assert.ThrowsAsync<InvalidOperationException>(_synchronizer.PushAsync);
        Assert.Contains("token", error.Message);
        Assert.Empty(_gitHub.Writes);
    }

    [Fact]
    public async Task Pull_without_token_nor_url_finds_no_gist()
    {
        RemoveToken();
        SetRemote(Remote("store"));
        await _synchronizer.PullAsync(mirror: false);
        _api.Received(1).ShowMsgError(Arg.Any<string>(), Arg.Is<string>(m => m.Contains("No gist found")));
    }

    [Fact]
    public async Task Invalid_gist_url_is_refused()
    {
        _settings.GistUrl = "https://example.com/a1";
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => _synchronizer.PullAsync(mirror: false));
        Assert.Contains("URL", error.Message);
    }

    [Theory]
    [InlineData("https://gist.github.com/a1", "a1")]
    [InlineData(" https://gist.github.com/me/a1/ ", "a1")]
    [InlineData("https://gist.github.com/abc/a1#file-x-json", "a1")]
    [InlineData("https://gist.github.com/a1/revisions", "a1")]
    [InlineData("https://gist.github.com/me", "")]
    [InlineData("", "")]
    public void Gist_id_is_read_from_the_url(string url, string id) => Assert.Equal(id, new Settings { GistUrl = url }.GistId);

    [Theory]
    [InlineData("", "", false, false)]
    [InlineData("", "https://gist.github.com/a1", false, true)]
    [InlineData("secret", "", true, true)]
    public void Push_is_offered_only_with_a_token(string token, string gistUrl, bool push, bool pull)
    {
        _settings.Token = token;
        _settings.GistUrl = gistUrl;
        var titles = QueryAll().Select(r => r.Title).ToList();
        Assert.Equal(push, titles.Contains("Push"));
        Assert.Equal(pull, titles.Contains("Pull"));
    }

    [Fact]
    public async Task Rejected_token_gives_a_clear_error()
    {
        _gitHub.Unauthorized = true;
        var error = await Assert.ThrowsAsync<HttpRequestException>(_synchronizer.PushAsync);
        Assert.Contains("invalid or expired", error.Message);
    }

    [Theory]
    [InlineData("")]
    [InlineData("secret")]
    public void Token_command_opens_the_creation_page(string token)
    {
        _settings.Token = token;
        QueryAll().Single(r => r.Title == "Token").Action(new ActionContext());
        _api.Received(1).OpenUrl(Main.NewTokenUrl);
    }

    private List<Result> QueryAll()
    {
        _api.LoadSettingJsonStorage<Settings>().Returns(_settings);
        var main = new Main();
        main.Init(new PluginInitContext(Find(OwnId), _api));

        var query = new Query();
        SetInternal(query, nameof(query.Search), "");
        return main.Query(query);
    }

    private void RemoveToken()
    {
        _settings.Token = "";
        _gitHub.Token = null;
    }

    [Fact]
    public void Settings_panel_shows_and_saves_the_gist_url()
    {
        Exception? error = null;
        var thread = new Thread(() => error = Record.Exception(() =>
        {
            var panel = new SettingsPanel(_api, _settings, _synchronizer.GetLocalPlugins());
            // Bindings attach once the dispatcher has run.
            panel.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);

            _settings.GistId = "a1";
            Assert.Equal("https://gist.github.com/a1", panel.GistUrlBox.Text);

            _api.ClearReceivedCalls();
            panel.GistUrlBox.Text = "https://gist.github.com/b2";
            Assert.Equal("b2", _settings.GistId);
            _api.Received(1).SaveSettingJsonStorage<Settings>();
        }));
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        Assert.Null(error);
    }

    private void Answer(MessageBoxResult answer) =>
        _api.ShowMsgBox(default!, default!, default, default, default).ReturnsForAnyArgs(answer);

    private PluginMetadata Find(string id) => _plugins.First(p => p.Metadata.ID == id).Metadata;

    private void AddLocal(string id, string keyword, string? directory = null)
    {
        var metadata = new PluginMetadata
        {
            ID = id, Name = id, Version = "1.0", Website = "", ExecuteFileName = "x.dll", IcoPath = "i.png", ActionKeywords = [keyword],
        };
        SetInternal(metadata, nameof(metadata.PluginDirectory), directory ?? $@"C:\Flow\Plugins\{id}");
        SetInternal(metadata, nameof(metadata.PluginSettingsDirectoryPath), Path.Combine(SettingsRoot, id));
        var pair = new PluginPair();
        SetInternal(pair, nameof(pair.Metadata), metadata);
        _plugins.Add(pair);
    }

    private static void SetInternal(object target, string property, object value) =>
        target.GetType().GetProperty(property)!.GetSetMethod(nonPublic: true)!.Invoke(target, [value]);

    private void SetRemote(params SyncedPlugin[] plugins) => _gitHub.Content = new Snapshot([.. plugins]).ToJson();

    private static SyncedPlugin Remote(string id, string website = "", string keyword = "k") =>
        new(id, id, "1.0", website, [keyword]);

    private class FakeGitHub : HttpMessageHandler
    {
        public const string GistId = "a1";
        public string? Token = "secret";
        public string? Content;
        public string? Settings;
        public bool Unauthorized;
        public bool LastCreatedPublic = true;
        public readonly List<string> Writes = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (Unauthorized) return new(HttpStatusCode.Unauthorized);
            Assert.Equal(Token, request.Headers.Authorization?.Parameter);

            var path = request.RequestUri!.AbsolutePath;
            if (path == "/repos/me/repo/releases/latest")
                return Json("""{"tag_name":"v1.2","assets":[{"name":"a.zip","browser_download_url":"https://x/a.zip"}]}""");
            if (request.Method != HttpMethod.Get)
            {
                Writes.Add(request.Method.Method);
                var body = JsonNode.Parse(await request.Content!.ReadAsStringAsync(token))!;
                if (request.Method == HttpMethod.Post) LastCreatedPublic = (bool)body["public"]!;
                Content = (string)body["files"]![GitHubClient.FileName]!["content"]!;
                if (body["files"]![GitHubClient.SettingsFileName] is { } file) Settings = (string)file["content"]!;
                return Json(GistJson(true));
            }
            if (path == "/gists") Assert.NotNull(Token);
            if (path == "/gists") return Json(Content is null ? "[]" : $"[{GistJson(false)}]");
            return Content is null ? new(HttpStatusCode.NotFound) : Json(GistJson(true));
        }

        private string GistJson(bool withContent)
        {
            var files = new Dictionary<string, object>
            {
                [GitHubClient.FileName] = withContent ? new { content = Content } : new { size = 1 },
            };
            if (Settings is not null) files[GitHubClient.SettingsFileName] = new { content = Settings };
            return JsonSerializer.Serialize(new { id = GistId, files });
        }

        private static HttpResponseMessage Json(string json) => new(HttpStatusCode.OK) { Content = new StringContent(json) };
    }
}
