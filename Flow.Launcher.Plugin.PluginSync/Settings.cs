using System.ComponentModel;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Flow.Launcher.Plugin.PluginSync;

public partial class Settings : INotifyPropertyChanged
{
    private string _gistUrl = "";

    public event PropertyChangedEventHandler? PropertyChanged;

    public string EncryptedToken { get; set; } = "";

    public string EncryptedPassphrase { get; set; } = "";

    /// <summary>As typed by the user, or set when the gist is found or created.</summary>
    public string GistUrl
    {
        get => _gistUrl;
        set
        {
            _gistUrl = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(GistUrl)));
        }
    }

    /// <summary>Empty when GistUrl is empty or is not a gist URL.</summary>
    [JsonIgnore]
    public string GistId
    {
        get => GistUrlRegex().Match(GistUrl.Trim()).Groups["id"].Value;
        set => GistUrl = $"https://gist.github.com/{value}";
    }

    /// <summary>IDs of the plugins whose settings are neither pushed nor pulled on this computer.</summary>
    public HashSet<string> ExcludedSettings { get; set; } = [];

    /// <summary>Keywords by plugin ID, applied once Flow Launcher has restarted and loaded the new plugins.</summary>
    public Dictionary<string, List<string>> PendingKeywords { get; set; } = [];

    [JsonIgnore]
    public string Token
    {
        get => Unprotect(EncryptedToken);
        set => EncryptedToken = Protect(value);
    }

    /// <summary>Empty when plugin settings are not synced.</summary>
    [JsonIgnore]
    public string Passphrase
    {
        get => Unprotect(EncryptedPassphrase);
        set => EncryptedPassphrase = Protect(value);
    }

    [GeneratedRegex(@"^https://gist\.github\.com/([^/]+/)?(?<id>[0-9a-f]+)([/?#]|$)", RegexOptions.IgnoreCase)]
    private static partial Regex GistUrlRegex();

    private static string Protect(string value) => value == ""
        ? ""
        : Convert.ToBase64String(ProtectedData.Protect(
            Encoding.UTF8.GetBytes(value), null, DataProtectionScope.CurrentUser));

    private static string Unprotect(string value)
    {
        if (value == "") return "";
        try
        {
            return Encoding.UTF8.GetString(ProtectedData.Unprotect(
                Convert.FromBase64String(value), null, DataProtectionScope.CurrentUser));
        }
        catch (CryptographicException)
        {
            // Settings copied from another Windows account: the secret must be entered again.
            return "";
        }
    }
}
