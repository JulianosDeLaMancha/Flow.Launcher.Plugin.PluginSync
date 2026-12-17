# Plugin Sync for Flow Launcher

Syncs your installed plugins, their action keywords and their encrypted settings between computers through a secret GitHub Gist.

> **Note:** this plugin was generated with the help of AI. Review the code before using it, and report any issue you find.

## Usage

1. On the reference computer, run `sync token` to create a GitHub token, then paste it in settings, under Plugins > Plugin Sync.
2. To sync plugin settings too, enter a passphrase of at least 12 characters, the same on every computer, and untick the plugins to leave out.
3. Run `sync push`. It creates the gist and fills in its URL in settings.
4. On the other computers, install this plugin, enter the gist URL and passphrase, and run `sync pull`.
   A token is only required on the computers that push.

| Command       | Effect                                                                          |
| ------------- | ------------------------------------------------------------------------------- |
| `sync push`   | Replaces the list in the gist with this computer's plugins and settings         |
| `sync pull`   | Installs the missing plugins, applies keywords and settings, uninstalls nothing |
| `sync mirror` | Same as pull, and also uninstalls the plugins that are not in the gist          |
| `sync open`   | Opens the gist and its history                                                  |
| `sync token`  | Opens the GitHub page that creates a token, with the `gist` scope preselected   |

Nothing is installed or uninstalled before you confirm the list.

Plugins come from the Flow Launcher store, in its current version.
A plugin missing from the store is installed from its latest GitHub release when that release has a single zip.

## Plugin settings

- They are encrypted with AES-256-GCM before leaving the computer, with a key derived from the passphrase (PBKDF2-SHA512).
  Anyone with the URL of a secret gist can read it, so use a strong passphrase. It cannot be recovered.
- The gist keeps its history: after a passphrase change, older versions stay readable with the old passphrase.
- The plugin list itself (names, versions, keywords) is not encrypted.
- `pull` writes the settings while Flow Launcher restarts, and first copies the replaced ones to
  `Settings\Plugins\Flow.Launcher.Plugin.PluginSync\Backups` in the Flow Launcher data folder.

## Not synced

- Settings that a plugin stores outside `Settings\Plugins`.
  Local paths, and secrets a plugin encrypted for one Windows account, are copied but may not work on another computer.
- The enabled or disabled state and the priority: Flow Launcher has no plugin API to save them.
- The plugins bundled with Flow Launcher.

## Build

Requires the .NET 10 SDK.

```powershell
./build.ps1   # runs the tests and creates dist/Flow.Launcher.Plugin.PluginSync.zip
```

Then, in Flow Launcher: `pm install <full path to the zip>`.

## License

[MIT](LICENSE)
