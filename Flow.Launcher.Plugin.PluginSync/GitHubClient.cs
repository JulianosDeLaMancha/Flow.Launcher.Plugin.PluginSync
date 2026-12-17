using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Serialization;

namespace Flow.Launcher.Plugin.PluginSync;

internal class GitHubClient(HttpClient http, Settings settings)
{
    internal const string FileName = "flow-launcher-plugins.json";
    internal const string SettingsFileName = "flow-launcher-settings.enc";
    private const int PageSize = 100;

    /// <summary>Returns null when there is no gist yet. EncryptedSettings is null when none were pushed.</summary>
    public async Task<(string Plugins, string? EncryptedSettings)?> ReadGistAsync()
    {
        if (await FindGistAsync() is not { } gist || await ReadFileAsync(gist, FileName) is not { } plugins) return null;
        return (plugins, await ReadFileAsync(gist, SettingsFileName));
    }

    /// <param name="plugins">JSON plugin list.</param>
    /// <param name="encryptedSettings">Null leaves the settings already in the gist untouched.</param>
    public async Task WriteGistAsync(string plugins, string? encryptedSettings)
    {
        var existing = await FindGistAsync();
        var files = new Dictionary<string, object> { [FileName] = new { content = plugins } };
        if (encryptedSettings is not null) files[SettingsFileName] = new { content = encryptedSettings };
        var body = new Dictionary<string, object>
        {
            ["description"] = "Flow Launcher plugins (Plugin Sync)",
            ["files"] = files,
        };
        if (existing is null) body["public"] = false;

        using var response = existing is null
            ? await SendAsync(HttpMethod.Post, "gists", body)
            : await SendAsync(HttpMethod.Patch, $"gists/{existing.Id}", body);
        EnsureSuccess(response);
        if (existing is null) settings.GistId = (await response.Content.ReadFromJsonAsync<Gist>())!.Id;
    }

    /// <summary>Returns the only zip of the latest release, or null when there is no obvious one to install.</summary>
    public async Task<(string Version, string Url)?> GetLatestReleaseZipAsync(string website)
    {
        if (!Uri.TryCreate(website, UriKind.Absolute, out var uri) || uri.Host != "github.com") return null;
        var path = uri.AbsolutePath.Trim('/').Split('/');
        if (path.Length < 2) return null;

        using var response = await SendAsync(HttpMethod.Get, $"repos/{path[0]}/{path[1]}/releases/latest");
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        EnsureSuccess(response);

        var release = (await response.Content.ReadFromJsonAsync<Release>())!;
        var zips = release.Assets.Where(a => a.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)).ToList();
        return zips.Count == 1 ? (release.TagName.TrimStart('v'), zips[0].Url) : null;
    }

    private async Task<string?> ReadFileAsync(Gist gist, string name)
    {
        if (gist.Files.GetValueOrDefault(name) is not { } file) return null;
        // The API cuts file contents above 1 MB.
        return file.Truncated ? await http.GetStringAsync(file.RawUrl) : file.Content;
    }

    private async Task<Gist?> FindGistAsync()
    {
        if (settings.GistUrl.Trim() != "" && settings.GistId == "")
            throw new InvalidOperationException("The gist URL in the settings is not valid. Expected: https://gist.github.com/...");
        if (settings.GistId != "" && await GetGistAsync(settings.GistId) is { } known) return known;
        // Without a token, the list endpoint returns everyone's public gists.
        if (settings.Token == "") return null;

        for (var page = 1; ; page++)
        {
            using var response = await SendAsync(HttpMethod.Get, $"gists?per_page={PageSize}&page={page}");
            EnsureSuccess(response);
            var gists = (await response.Content.ReadFromJsonAsync<List<Gist>>())!;

            if (gists.Find(g => g.Files.ContainsKey(FileName)) is { } match)
            {
                settings.GistId = match.Id;
                // The list endpoint omits file contents.
                return await GetGistAsync(match.Id);
            }
            if (gists.Count < PageSize) return null;
        }
    }

    private async Task<Gist?> GetGistAsync(string id)
    {
        using var response = await SendAsync(HttpMethod.Get, $"gists/{id}");
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        EnsureSuccess(response);
        return await response.Content.ReadFromJsonAsync<Gist>();
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, object? body = null)
    {
        using var request = new HttpRequestMessage(method, $"https://api.github.com/{path}");
        if (settings.Token is not "" and var token)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.UserAgent.ParseAdd("Flow.Launcher.Plugin.PluginSync");
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        if (body is not null) request.Content = JsonContent.Create(body);
        return await http.SendAsync(request);
    }

    private static void EnsureSuccess(HttpResponseMessage response)
    {
        if (response.StatusCode == HttpStatusCode.Unauthorized)
            throw new HttpRequestException("GitHub rejected the token: it is invalid or expired.");
        if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound)
            throw new HttpRequestException(
                "GitHub denied access: the rate limit is exceeded, or the token lacks the \"gist\" scope or does not own this gist.");
        response.EnsureSuccessStatusCode();
    }

    private record Gist(
        [property: JsonPropertyName("id")] string Id,
        [property: JsonPropertyName("files")] Dictionary<string, GistFile> Files);

    private record GistFile(
        [property: JsonPropertyName("content")] string? Content,
        [property: JsonPropertyName("truncated")] bool Truncated,
        [property: JsonPropertyName("raw_url")] string? RawUrl);

    private record Release(
        [property: JsonPropertyName("tag_name")] string TagName,
        [property: JsonPropertyName("assets")] List<Asset> Assets);

    private record Asset(
        [property: JsonPropertyName("name")] string Name,
        [property: JsonPropertyName("browser_download_url")] string Url);
}
