using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;

namespace Flow.Launcher.Plugin.PluginSync;

public class Settings
{
    public string EncryptedToken { get; set; } = "";

    public string EncryptedPassphrase { get; set; } = "";

    public string GistId { get; set; } = "";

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
