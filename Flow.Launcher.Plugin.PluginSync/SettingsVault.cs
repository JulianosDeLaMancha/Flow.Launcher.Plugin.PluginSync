using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;

namespace Flow.Launcher.Plugin.PluginSync;

/// <param name="Directory">Folder name under Settings\Plugins.</param>
/// <param name="Files">Contents by path relative to that folder.</param>
public record PluginFiles(string Directory, Dictionary<string, byte[]> Files);

/// <summary>Encrypts plugin settings as base64(salt | nonce | tag | AES-256-GCM(gzip(json))).</summary>
internal static class SettingsVault
{
    private const int SaltSize = 16;
    private const int NonceSize = 12;
    private const int TagSize = 16;
    private const int Iterations = 600_000;

    public static string Encrypt(Dictionary<string, PluginFiles> settings, string passphrase)
    {
        using var compressed = new MemoryStream();
        using (var gzip = new GZipStream(compressed, CompressionLevel.Optimal))
            JsonSerializer.Serialize(gzip, settings);
        var plain = compressed.ToArray();

        var salt = RandomNumberGenerator.GetBytes(SaltSize);
        var nonce = RandomNumberGenerator.GetBytes(NonceSize);
        var tag = new byte[TagSize];
        var cipher = new byte[plain.Length];
        using var aes = new AesGcm(DeriveKey(passphrase, salt), TagSize);
        aes.Encrypt(nonce, plain, cipher, tag);
        return Convert.ToBase64String([.. salt, .. nonce, .. tag, .. cipher]);
    }

    /// <exception cref="CryptographicException">The passphrase is wrong or the data was altered.</exception>
    public static Dictionary<string, PluginFiles> Decrypt(string encrypted, string passphrase)
    {
        var input = Convert.FromBase64String(encrypted);
        if (input.Length < SaltSize + NonceSize + TagSize) throw new CryptographicException("Truncated data.");

        var salt = input[..SaltSize];
        var nonce = input[SaltSize..(SaltSize + NonceSize)];
        var tag = input[(SaltSize + NonceSize)..(SaltSize + NonceSize + TagSize)];
        var cipher = input[(SaltSize + NonceSize + TagSize)..];
        var plain = new byte[cipher.Length];
        using var aes = new AesGcm(DeriveKey(passphrase, salt), TagSize);
        aes.Decrypt(nonce, cipher, tag, plain);

        using var gzip = new GZipStream(new MemoryStream(plain), CompressionMode.Decompress);
        return JsonSerializer.Deserialize<Dictionary<string, PluginFiles>>(gzip)!;
    }

    private static byte[] DeriveKey(string passphrase, byte[] salt) =>
        Rfc2898DeriveBytes.Pbkdf2(passphrase, salt, Iterations, HashAlgorithmName.SHA512, 32);
}
