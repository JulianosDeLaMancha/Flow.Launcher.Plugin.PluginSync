using System.IO;

namespace Flow.Launcher.Plugin.PluginSync;

/// <summary>Reads and replaces the settings files of the plugins.</summary>
internal class PluginFilesStore(string settingsRoot, string backupRoot)
{
    public PluginFiles? Read(string directory)
    {
        var path = Path.Combine(settingsRoot, directory);
        if (!Directory.Exists(path)) return null;

        // Flow Launcher keeps a .bak next to each settings file.
        var files = Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories)
            .Where(f => !f.EndsWith(".bak", StringComparison.OrdinalIgnoreCase))
            .ToDictionary(f => Path.GetRelativePath(path, f).Replace('\\', '/'), File.ReadAllBytes);
        return files.Count == 0 ? null : new PluginFiles(directory, files);
    }

    public bool HasChanges(PluginFiles wanted) => wanted.Files.Any(file =>
    {
        var path = GetSafePath(wanted.Directory, file.Key);
        return !File.Exists(path) || !File.ReadAllBytes(path).AsSpan().SequenceEqual(file.Value);
    });

    /// <summary>Backs up the current files, then overwrites them. Files absent from <paramref name="wanted"/> stay.</summary>
    public void Write(PluginFiles wanted)
    {
        var targets = wanted.Files.ToDictionary(f => GetSafePath(wanted.Directory, f.Key), f => f.Value);

        if (Read(wanted.Directory) is { } current)
        {
            var backup = Path.Combine(backupRoot, $"{DateTime.Now:yyyyMMdd-HHmmss}", wanted.Directory);
            WriteFiles(current.Files.ToDictionary(f => Path.Combine(backup, f.Key), f => f.Value));
        }
        WriteFiles(targets);
    }

    private static void WriteFiles(Dictionary<string, byte[]> contentByPath)
    {
        foreach (var (path, content) in contentByPath)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, content);
        }
    }

    /// <summary>Rejects names that would escape the plugin's own settings folder.</summary>
    private string GetSafePath(string directory, string file)
    {
        var pluginRoot = Path.GetFullPath(Path.Combine(settingsRoot, directory));
        var path = Path.GetFullPath(Path.Combine(pluginRoot, file));
        if (directory is "" or "." or ".."
            || Path.GetFileName(directory) != directory
            || !path.StartsWith(pluginRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"Unsafe settings path in the gist: {directory}/{file}");
        return path;
    }
}
