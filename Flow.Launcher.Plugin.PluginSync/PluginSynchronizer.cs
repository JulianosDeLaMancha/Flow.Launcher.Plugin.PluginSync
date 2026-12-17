using System.IO;
using System.Security.Cryptography;
using System.Windows;

namespace Flow.Launcher.Plugin.PluginSync;

/// <param name="runAtExit">Runs an action after Flow Launcher has saved its settings for the last time.</param>
internal class PluginSynchronizer(
    IPublicAPI api, Settings settings, GitHubClient gitHub, PluginFilesStore store, string ownId, Action<Action> runAtExit)
{
    private const string Title = "Plugin Sync";
    private const int MinPassphraseLength = 12;

    public async Task PushAsync()
    {
        if (settings.Token == "")
            throw new InvalidOperationException("Pushing requires a GitHub token. Enter it in the settings.");
        if (settings.Passphrase != "" && settings.Passphrase.Length < MinPassphraseLength)
            throw new InvalidOperationException($"The passphrase must have at least {MinPassphraseLength} characters.");

        var local = GetLocalPlugins();
        var remote = await gitHub.ReadGistAsync();
        if (remote is not null)
        {
            var dropped = Snapshot.FromJson(remote.Value.Plugins).Plugins.Where(r => !Contains(local, r.Id)).ToList();
            if (dropped.Count > 0 && !Confirm(
                    $"These plugins are in the gist but not on this computer, and will be removed from the gist:\n\n{Names(dropped)}\n\nContinue?"))
                return;
        }

        string? encryptedSettings = null;
        var settingsCount = 0;
        if (settings.Passphrase != "")
        {
            if (!TryGetKeptSettings(remote?.EncryptedSettings, local, out var pushed)) return;

            api.SaveAppAllSettings();
            foreach (var plugin in local.Where(p => !IsExcluded(p.Id)))
            {
                if (store.Read(GetSettingsDirectory(plugin.Id)) is not { } files) continue;
                pushed[plugin.Id] = files;
                settingsCount++;
            }
            encryptedSettings = SettingsVault.Encrypt(pushed, settings.Passphrase);
        }

        await gitHub.WriteGistAsync(new Snapshot(local).ToJson(), encryptedSettings);
        api.SaveSettingJsonStorage<Settings>();
        api.ShowMsg(Title, $"Saved to the gist: {local.Count} plugins, {settingsCount} with their settings.");
    }

    /// <summary>Settings this computer does not push stay in the gist for the other computers.</summary>
    /// <returns>False when the user keeps a gist encrypted with another passphrase.</returns>
    private bool TryGetKeptSettings(string? encrypted, List<SyncedPlugin> local, out Dictionary<string, PluginFiles> kept)
    {
        kept = [];
        if (encrypted is null) return true;
        try
        {
            kept = SettingsVault.Decrypt(encrypted, settings.Passphrase)
                .Where(s => Contains(local, s.Key))
                .ToDictionary(StringComparer.OrdinalIgnoreCase);
            return true;
        }
        catch (CryptographicException)
        {
            return Confirm("The settings in the gist are encrypted with another passphrase.\n\nReplace them with this computer's settings?");
        }
    }

    /// <param name="mirror">Also uninstall the plugins missing from the gist.</param>
    public async Task PullAsync(bool mirror)
    {
        var gist = await gitHub.ReadGistAsync();
        if (gist is null)
        {
            api.ShowMsgError(Title, "No gist found. Check the gist URL in the settings, or push from your reference computer first.");
            return;
        }

        var remote = Snapshot.FromJson(gist.Value.Plugins).Plugins.Where(p => !IsSameId(p.Id, ownId)).ToList();
        var local = GetLocalPlugins();
        var missing = remote.Where(r => !Contains(local, r.Id) && !api.PluginModified(r.Id)).ToList();
        var extra = mirror ? local.Where(l => !Contains(remote, l.Id)).ToList() : [];
        var rekeyed = remote.Where(r => local.Any(l => IsSameId(l.Id, r.Id) && !HasSameKeywords(l, r))).ToList();

        var changedSettings = GetChangedSettings(gist.Value.EncryptedSettings);
        var reconfigured = remote
            .Where(r => changedSettings.ContainsKey(r.Id) && (Contains(local, r.Id) || Contains(missing, r.Id))).ToList();

        if (missing.Count + extra.Count + rekeyed.Count + reconfigured.Count == 0)
        {
            api.ShowMsg(Title, gist.Value.EncryptedSettings is not null && settings.Passphrase == ""
                ? "Plugins are in sync. Enter the passphrase to sync their settings too."
                : "This computer is already in sync.");
            return;
        }

        var (installable, unavailable) = await ResolveDownloadsAsync(missing);
        reconfigured.RemoveAll(r => Contains(unavailable, r.Id));
        var description = DescribePull(installable, unavailable, extra, rekeyed, reconfigured);
        if (installable.Count + extra.Count + rekeyed.Count + reconfigured.Count == 0)
        {
            api.ShowMsgBox(description, Title);
            return;
        }
        if (!Confirm($"{description}\n\nContinue?")) return;

        var changed = false;
        var failures = new List<string>();
        foreach (var plugin in installable)
            await TryAsync(plugin.Name, () => InstallAsync(plugin));
        foreach (var plugin in extra)
        {
            var metadata = api.GetAllPlugins().First(p => p.Metadata.ID == plugin.Id).Metadata;
            await TryAsync(plugin.Name, () => api.UninstallPluginAsync(metadata));
        }

        settings.PendingKeywords = missing.Concat(rekeyed).ToDictionary(p => p.Id, p => p.ActionKeywords);
        api.SaveSettingJsonStorage<Settings>();

        if (failures.Count > 0)
            api.ShowMsgBox($"These plugins could not be processed:\n\n{string.Join("\n", failures)}", Title,
                MessageBoxButton.OK, MessageBoxImage.Warning);

        if (changed || reconfigured.Count > 0)
        {
            // Plugins hold their settings in memory and save them on exit, so files written earlier would be lost.
            if (reconfigured.Count > 0)
                runAtExit(() => WriteSettings(reconfigured.Select(r => changedSettings[r.Id])));
            api.RestartApp();
            return;
        }
        ApplyPendingKeywords();
        if (failures.Count == 0) api.ShowMsg(Title, "Sync complete.");

        async Task TryAsync(string name, Func<Task<bool>> action)
        {
            try
            {
                if (await action()) changed = true;
                else failures.Add(name);
            }
            catch (Exception e)
            {
                api.LogException(nameof(PluginSynchronizer), $"Failed to process {name}", e);
                failures.Add($"{name}: {e.Message}");
            }
        }
    }

    private Dictionary<string, PluginFiles> GetChangedSettings(string? encrypted)
    {
        if (encrypted is null || settings.Passphrase == "") return [];

        Dictionary<string, PluginFiles> remote;
        try
        {
            remote = SettingsVault.Decrypt(encrypted, settings.Passphrase);
        }
        catch (CryptographicException)
        {
            throw new InvalidOperationException("The passphrase does not match the one used to push the settings.");
        }

        api.SaveAppAllSettings();
        return remote
            .Where(s => !IsExcluded(s.Key) && store.HasChanges(s.Value))
            .ToDictionary(StringComparer.OrdinalIgnoreCase);
    }

    private void WriteSettings(IEnumerable<PluginFiles> pulled)
    {
        foreach (var files in pulled)
        {
            try
            {
                store.Write(files);
            }
            catch (Exception e)
            {
                api.LogException(nameof(PluginSynchronizer), $"Failed to write the settings of {files.Directory}", e);
            }
        }
    }

    private string GetSettingsDirectory(string id) =>
        Path.GetFileName(api.GetAllPlugins().First(p => p.Metadata.ID == id).Metadata.PluginSettingsDirectoryPath);

    private bool IsExcluded(string id) => settings.ExcludedSettings.Any(e => IsSameId(e, id));

    /// <summary>Plugins initialize in parallel, so this waits until those with pending keywords are ready.</summary>
    public async Task ApplyPendingKeywordsAfterStartupAsync()
    {
        if (settings.PendingKeywords.Count == 0) return;

        for (var i = 0; i < 60 && api.GetAllInitializedPlugins(true).Count < api.GetAllPlugins().Count; i++)
            await Task.Delay(TimeSpan.FromSeconds(1));
        ApplyPendingKeywords();
    }

    private void ApplyPendingKeywords()
    {
        foreach (var metadata in api.GetAllInitializedPlugins(true).Select(p => p.Metadata))
        {
            var wanted = settings.PendingKeywords.FirstOrDefault(k => IsSameId(k.Key, metadata.ID)).Value;
            if (wanted is null) continue;

            var current = metadata.ActionKeywords.ToList();
            foreach (var keyword in wanted.Except(current)) api.AddActionKeyword(metadata.ID, keyword);
            foreach (var keyword in current.Except(wanted)) api.RemoveActionKeyword(metadata.ID, keyword);
        }
        settings.PendingKeywords = [];
        api.SaveSettingJsonStorage<Settings>();
    }

    /// <summary>Plugins bundled with Flow Launcher live outside the data directory and are left out.</summary>
    public List<SyncedPlugin> GetLocalPlugins()
    {
        var pluginsDirectory = Path.Combine(api.GetDataDirectory(), "Plugins") + Path.DirectorySeparatorChar;
        return api.GetAllPlugins()
            .Select(p => p.Metadata)
            .Where(m => !IsSameId(m.ID, ownId)
                        && m.PluginDirectory.StartsWith(pluginsDirectory, StringComparison.OrdinalIgnoreCase))
            .OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase)
            .Select(m => new SyncedPlugin(m.ID, m.Name, m.Version, m.Website, m.ActionKeywords.Distinct().ToList()))
            .ToList();
    }

    private async Task<(List<UserPlugin> Installable, List<SyncedPlugin> Unavailable)> ResolveDownloadsAsync(
        List<SyncedPlugin> missing)
    {
        var installable = new List<UserPlugin>();
        var unavailable = new List<SyncedPlugin>();
        if (missing.Count == 0) return (installable, unavailable);

        await api.UpdatePluginManifestAsync();
        var manifest = api.GetPluginManifest();
        if (manifest.Count == 0) throw new InvalidOperationException("The Flow Launcher plugin store is unreachable.");

        foreach (var plugin in missing)
        {
            if (manifest.FirstOrDefault(s => IsSameId(s.ID, plugin.Id)) is { } storePlugin)
                installable.Add(storePlugin);
            else if (await gitHub.GetLatestReleaseZipAsync(plugin.Website) is { } release)
                installable.Add(new UserPlugin
                {
                    ID = plugin.Id,
                    Name = plugin.Name,
                    Version = release.Version,
                    Website = plugin.Website,
                    UrlDownload = release.Url,
                });
            else
                unavailable.Add(plugin);
        }
        return (installable, unavailable);
    }

    private async Task<bool> InstallAsync(UserPlugin plugin)
    {
        var zipPath = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid()}.zip");
        try
        {
            await api.HttpDownloadAsync(plugin.UrlDownload, zipPath);
            return api.InstallPlugin(plugin, zipPath);
        }
        finally
        {
            File.Delete(zipPath);
        }
    }

    private static string DescribePull(List<UserPlugin> installable, List<SyncedPlugin> unavailable,
        List<SyncedPlugin> extra, List<SyncedPlugin> rekeyed, List<SyncedPlugin> reconfigured)
    {
        var sections = new List<string>();
        if (installable.Count > 0)
            sections.Add("Install:\n" + string.Join("\n", installable.Select(p => $"- {p.Name} {p.Version} ({p.UrlDownload})")));
        if (extra.Count > 0) sections.Add("Uninstall (their settings are kept):\n" + Names(extra));
        if (rekeyed.Count > 0) sections.Add("Change action keywords:\n" + Names(rekeyed));
        if (reconfigured.Count > 0)
            sections.Add("Replace settings (the current ones are backed up):\n" + Names(reconfigured));
        if (unavailable.Count > 0)
            sections.Add("No download found, install manually:\n"
                         + string.Join("\n", unavailable.Select(p => $"- {p.Name} ({p.Website})")));
        if (installable.Count + extra.Count + reconfigured.Count > 0) sections.Add("Flow Launcher will restart.");
        return string.Join("\n\n", sections);
    }

    private bool Confirm(string message) =>
        api.ShowMsgBox(message, Title, MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;

    private static string Names(IEnumerable<SyncedPlugin> plugins) =>
        string.Join("\n", plugins.Select(p => $"- {p.Name}"));

    private static bool Contains(IEnumerable<SyncedPlugin> plugins, string id) => plugins.Any(p => IsSameId(p.Id, id));

    private static bool IsSameId(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private static bool HasSameKeywords(SyncedPlugin a, SyncedPlugin b) =>
        a.ActionKeywords.ToHashSet().SetEquals(b.ActionKeywords);
}
