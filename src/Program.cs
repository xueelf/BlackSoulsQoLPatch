using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using Microsoft.Win32;

namespace OptionsPatch;

[SupportedOSPlatform("windows")]
internal static class Program
{
    internal const string ProductName = "BLACK SOULS QoL Patch";
    private const string GameTitle = "BLACK SOULS";
    private const string ScriptsPath = "Data/Scripts.rvdata2";
    internal const string BackupSuffix = ".bsopts.bak";
    private const string DpiLayer = "HIGHDPIAWARE";
    private const string CompatLayersKey = @"Software\Microsoft\Windows NT\CurrentVersion\AppCompatFlags\Layers";
    internal static readonly string Version = GetVersion();
    private const string DpiOwnershipKey = @"Software\BlackSoulsQoLPatch\HighDpi";
    private static Dictionary<string, string> installerText = new();

    private static string GetVersion()
    {
        return Assembly.GetExecutingAssembly()
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()!
            .InformationalVersion;
    }

    internal static string T(string key)
    {
        return installerText[key];
    }

    internal static string TF(string key, params object[] args)
    {
        return string.Format(T(key), args);
    }

    internal static Stream OpenResource(string name)
    {
        var assembly = Assembly.GetExecutingAssembly();

        return assembly.GetManifestResourceStream(name)
            ?? throw new InvalidOperationException($"Missing embedded resource: {name}");
    }

    private static Dictionary<string, string> LoadJsonResource(string name)
    {
        using Stream stream = OpenResource(name);

        return JsonSerializer.Deserialize<Dictionary<string, string>>(stream)
            ?? throw new InvalidDataException($"Missing translations in {name}.");
    }

    private static void LoadInstallerLocale()
    {
        string language = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;

        if (language != "zh" && language != "ja")
        {
            language = "en";
        }
        installerText = LoadJsonResource($"locale.installer.{language}.json");
    }

    [STAThread]
    private static void Main()
    {
        try
        {
            LoadInstallerLocale();
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, ProductName, MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);

        string gameDir = Path.GetFullPath(AppContext.BaseDirectory)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string mutexName = "Local\\BlackSoulsQoLPatch_" + Convert.ToHexString(
            SHA256.HashData(Encoding.UTF8.GetBytes(gameDir.ToUpperInvariant())));
        using var mutex = new Mutex(false, mutexName);

        bool acquired;

        try
        {
            acquired = mutex.WaitOne(0);
        }
        catch (AbandonedMutexException)
        {
            acquired = true;
        }

        if (!acquired)
        {
            MessageBox.Show(
                T("installer.gui.already_running"),
                ProductName,
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
            return;
        }

        try
        {
            Application.Run(new InstallerForm());
        }
        finally
        {
            mutex.ReleaseMutex();
        }
    }

    internal sealed record GameInfo(bool Sequel, bool Steam)
    {
        public string Name => Sequel ? GameTitle + " II" : GameTitle;
        public string ScriptTitle => Name + " QoL";
    }

    private static int FindPatch(ScriptsFile scripts, string gameName)
    {
        int index = scripts.FindIndexByExactTitle(gameName + " QoL");

        return index >= 0 ? index : scripts.FindIndexByExactTitle(gameName + " options");
    }

    internal sealed record GameInspection(
        GameInfo? Game,
        string? Language,
        bool? Installed,
        string? Error,
        bool CanRecover = false);

    private static bool IsMissingOrDamaged(Exception error) =>
        error is FileNotFoundException or EndOfStreamException or InvalidDataException;

    internal static GameInspection InspectGame(string gameDir, string archivePath)
    {
        GameInfo? game = null;
        bool? installed = null;
        bool archiveTableRead = false;

        try
        {
            game = DetectGame(gameDir);

            if (game == null)
            {
                return new(
                    null,
                    null,
                    null,
                    T("installer.gui.no_game") + "\n" + T("installer.gui.no_game_hint"));
            }
            using var archive = RgssArchive.Read(archivePath);

            archiveTableRead = true;
            var scripts = ReadScripts(archive);

            installed = FindPatch(scripts, game.Name) >= 0;
            string? error = scripts.FindByExactTitle("Main") == null
                ? TF("installer.check.script.missing", "Main")
                : null;

            return new(game, LanguageLabel(DetectGameLanguage(scripts)), installed, error);
        }
        catch (Exception ex)
        {
            if (game != null &&
                !archiveTableRead &&
                IsMissingOrDamaged(ex) &&
                File.Exists(archivePath + BackupSuffix))
            {
                return new(game, null, null, T("installer.uninstall.backup.manual"));
            }
            return new(
                game,
                null,
                installed,
                TF("installer.gui.error", ex.Message),
                CanRecover: archiveTableRead && installed == null && IsMissingOrDamaged(ex));
        }
    }

    private static ScriptsFile ReadScripts(RgssArchive archive)
    {
        var scriptsEntry = archive.FindEntry(ScriptsPath)
            ?? throw new InvalidDataException(T("installer.check.archive"));

        return ScriptsFile.Read(archive.Extract(scriptsEntry));
    }

    private static string LanguageLabel(string language)
    {
        return language switch
        {
            "zh" => "中文",
            "ja" => "日本語",
            "en" => "English",
            _ => "—",
        };
    }

    internal static string? Install(
        string archivePath,
        string backupPath,
        GameInfo game,
        Action<string>? progress = null)
    {
        progress?.Invoke(T("installer.install.reading"));

        using var archive = RgssArchive.Read(archivePath);
        var scriptsEntry = archive.FindEntry(ScriptsPath);

        if (scriptsEntry == null)
        {
            return T("installer.check.archive");
        }
        var scripts = ScriptsFile.Read(archive.Extract(scriptsEntry));
        int existingIndex = FindPatch(scripts, game.Name);
        int mainIndex = scripts.FindIndexByExactTitle("Main");

        if (mainIndex < 0)
        {
            return TF("installer.check.script.missing", "Main");
        }
        bool isUpdate = existingIndex >= 0;

        if (!isUpdate)
        {
            scripts.ValidateCode();
        }
        else if (CheckBackup(backupPath, archive.Entries) is string error)
        {
            return error;
        }
        progress?.Invoke(T(isUpdate ? "installer.install.update" : "installer.install.add"));

        byte[] scriptCode = LoadScript(game, DetectGameLanguage(scripts));
        string scriptTitle = game.ScriptTitle;
        byte[] patchedScriptsData = isUpdate
            ? scripts.Replace(existingIndex, scriptTitle, scriptCode)
            : scripts.Insert(mainIndex, scriptTitle, scriptCode);

        // Verify the modified Marshal stream before touching the archive.
        var patchedScripts = ScriptsFile.Read(patchedScriptsData);
        int expectedCount = scripts.Entries.Count + (isUpdate ? 0 : 1);

        if (patchedScripts.Entries.Count != expectedCount)
        {
            throw new InvalidDataException("Modified Scripts.rvdata2 has an unexpected entry count.");
        }

        if (patchedScripts.FindIndexByExactTitle(scriptTitle) != (isUpdate ? existingIndex : mainIndex))
        {
            throw new InvalidDataException("Patch script missing from modified Scripts.rvdata2.");
        }

        if (patchedScripts.FindByExactTitle("Main") == null)
        {
            throw new InvalidDataException("Main missing from modified Scripts.rvdata2.");
        }
        string tempPath = archivePath + $".{Guid.NewGuid():N}.bsopts.tmp";

        try
        {
            long archiveSizeMb = (new FileInfo(archivePath).Length + 1024 * 1024 - 1) / (1024 * 1024);

            progress?.Invoke(TF("installer.install.repack", archiveSizeMb));

            archive.Replace(tempPath, scriptsEntry, patchedScriptsData);

            // Verify the new archive itself.
            using (var repackedArchive = RgssArchive.Read(tempPath))
            {
                var repackedScriptsEntry = repackedArchive.FindEntry(ScriptsPath)
                    ?? throw new InvalidDataException("Data/Scripts.rvdata2 missing from new archive.");

                if (!repackedArchive.Extract(repackedScriptsEntry)
                    .AsSpan()
                    .SequenceEqual(patchedScriptsData))
                {
                    throw new InvalidDataException("New archive verification failed.");
                }
            }

            if (!isUpdate)
            {
                progress?.Invoke(T("installer.install.backup.start"));
            }
            File.Replace(tempPath, archivePath, isUpdate ? null : backupPath);
        }
        finally
        {
            File.Delete(tempPath);
        }
        SetHighDpiAware(Path.GetDirectoryName(archivePath)!, install: true);

        return null;
    }

    private static IEnumerable<(string Name, uint Size, uint Key)> UnmodifiedAssets(
        IReadOnlyList<ArchiveEntry> entries)
    {
        return entries
            .Where(entry => !entry.Name.Equals(ScriptsPath, StringComparison.OrdinalIgnoreCase))
            .OrderBy(entry => entry.Name, StringComparer.Ordinal)
            .Select(entry => (entry.Name, entry.Size, entry.Key));
    }

    private static string? CheckBackup(string backupPath, IReadOnlyList<ArchiveEntry> currentEntries)
    {
        if (!File.Exists(backupPath))
        {
            return TF("installer.uninstall.backup.missing", backupPath);
        }

        try
        {
            using var backup = RgssArchive.Read(backupPath);

            if (!UnmodifiedAssets(backup.Entries).SequenceEqual(UnmodifiedAssets(currentEntries)))
            {
                return T("installer.check.backup.mismatch");
            }
            var scripts = ReadScripts(backup);

            if (FindPatch(scripts, GameTitle) >= 0 || FindPatch(scripts, GameTitle + " II") >= 0)
            {
                return T("installer.check.backup.patched");
            }

            if (scripts.FindByExactTitle("Main") == null || scripts.FindByExactTitle("Vocab") == null)
            {
                return T("installer.check.backup.invalid");
            }
            scripts.ValidateCode();

            return null;
        }
        catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException or NotSupportedException)
        {
            return T("installer.check.backup.invalid");
        }
    }

    internal static string? Uninstall(string archivePath, string backupPath, GameInfo game)
    {
        IReadOnlyList<ArchiveEntry>? currentEntries = null;

        try
        {
            using var current = RgssArchive.Read(archivePath);

            currentEntries = current.Entries;

            if (FindPatch(ReadScripts(current), game.Name) < 0)
            {
                return T("installer.uninstall.patch.missing");
            }
        }
        catch (Exception ex) when (IsMissingOrDamaged(ex))
        {
            // Damaged scripts can be restored when the remaining assets identify the backup.
            if (currentEntries == null)
            {
                return File.Exists(backupPath)
                    ? T("installer.uninstall.backup.manual")
                    : TF("installer.uninstall.backup.missing", backupPath);
            }
        }

        if (CheckBackup(backupPath, currentEntries) is string error)
        {
            return error;
        }
        File.Move(backupPath, archivePath, overwrite: true);
        string gameDir = Path.GetDirectoryName(archivePath)!;

        SetHighDpiAware(gameDir, install: false);

        try
        {
            File.Delete(Path.Combine(gameDir, "Options.ini"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return TF("installer.uninstall.options.remaining", ex.Message);
        }
        return null;
    }

    private static void SetHighDpiAware(string gameDir, bool install)
    {
        try
        {
            string exePath = Path.GetFullPath(Path.Combine(gameDir, "Game.exe"));

            using RegistryKey? owned = install
                ? Registry.CurrentUser.CreateSubKey(DpiOwnershipKey)
                : Registry.CurrentUser.OpenSubKey(DpiOwnershipKey, writable: true);

            if (owned == null || (!install && owned.GetValue(exePath) == null))
            {
                return;
            }
            using RegistryKey key = Registry.CurrentUser.CreateSubKey(CompatLayersKey);

            var layers = (key.GetValue(exePath) as string ?? "")
                .Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .ToList();

            if (install)
            {
                if (layers.Contains(DpiLayer, StringComparer.OrdinalIgnoreCase))
                {
                    return;
                }

                if (layers.Count == 0)
                {
                    layers.Add("~");
                }
                layers.Add(DpiLayer);

                key.SetValue(exePath, string.Join(' ', layers));
                owned.SetValue(exePath, 1);
            }
            else
            {
                layers.RemoveAll(layer => layer.Equals(DpiLayer, StringComparison.OrdinalIgnoreCase));

                if (layers is [] or ["~"])
                {
                    key.DeleteValue(exePath, throwOnMissingValue: false);
                }
                else
                {
                    key.SetValue(exePath, string.Join(' ', layers));
                }
                owned.DeleteValue(exePath);
            }
        }
        catch (Exception ex) when (
            ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            // Compatibility flags are optional when the user's registry is restricted.
        }
    }

    private static byte[] LoadScript(GameInfo game, string language)
    {
        var gameText = LoadJsonResource($"locale.game.{language}.json");
        string generation = game.Sequel ? "ii" : "i";
        string platform = game.Steam ? "steam" : "dlsite";

        gameText["game.options.label.title"] = gameText[$"game.options.label.title.{generation}.{platform}"];

        using var reader = new StreamReader(OpenResource("options.rb"), Encoding.UTF8);
        string code = reader.ReadToEnd();
        var builder = new StringBuilder();

        builder.AppendLine("module BSOPTS");
        builder.AppendLine("  TEXT = {");

        foreach ((string key, string value) in gameText)
        {
            if (key.StartsWith("game.options.label.title.", StringComparison.Ordinal))
            {
                continue;
            }
            builder.Append("    \"")
                .Append(key["game.".Length..])
                .Append("\" => '")
                .Append(EscapeRuby(value))
                .AppendLine("',");
        }
        builder.AppendLine("  }");
        builder.AppendLine("end");
        builder.AppendLine();
        builder.Append(code);

        return Encoding.UTF8.GetBytes(builder.ToString());
    }

    private static string EscapeRuby(string value)
    {
        return value.Replace("\\", "\\\\").Replace("'", "\\'");
    }

    private static GameInfo? DetectGame(string gameDir)
    {
        string iniPath = Path.Combine(gameDir, "Game.ini");

        if (!File.Exists(iniPath) || !File.Exists(Path.Combine(gameDir, "Game.exe")))
        {
            return null;
        }
        string? title = File.ReadLines(iniPath, Encoding.Latin1)
            .Select(line => line.Split('=', 2, StringSplitOptions.TrimEntries))
            .FirstOrDefault(parts => parts.Length == 2 &&
                parts[0].Equals("Title", StringComparison.OrdinalIgnoreCase))?[1];

        if (title == null || !title.StartsWith(GameTitle, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }
        string suffix = title[GameTitle.Length..].TrimStart();

        // Game.ini can contain the Roman numeral II in GBK, Shift-JIS or UTF-8.
        bool sequel = suffix.StartsWith("II", StringComparison.OrdinalIgnoreCase) ||
            suffix.StartsWith("Ⅱ", StringComparison.Ordinal) ||
            suffix.StartsWith("\u00A2\u00F2", StringComparison.Ordinal) ||
            suffix.StartsWith("\u0087\u0055", StringComparison.Ordinal) ||
            suffix.StartsWith("\u00E2\u0085\u00A1", StringComparison.Ordinal);

        return new(sequel, File.Exists(Path.Combine(gameDir, "steam_api.dll")));
    }

    private static string DetectGameLanguage(ScriptsFile scripts)
    {
        var vocab = scripts.FindByExactTitle("Vocab")
            ?? throw new InvalidDataException(TF("installer.check.script.missing", "Vocab"));

        // The translations keep Japanese comments and two untranslated engine errors.
        string code = Regex.Replace(ScriptsFile.DecompressCode(vocab),
            @"#.*$|^[ \t]*(?:PlayerPosError|EventOverflow)[ \t]*=.*$", "", RegexOptions.Multiline);

        if (code.Any(c => c is
            >= '\u3041' and <= '\u3096' or >= '\u309D' and <= '\u309F' or // Hiragana
            >= '\u30A1' and <= '\u30FA' or >= '\u30FD' and <= '\u30FF' or // Katakana
            >= '\u31F0' and <= '\u31FF' or // Katakana phonetic extensions
            >= '\uFF66' and <= '\uFF6F' or >= '\uFF71' and <= '\uFF9D')) // Halfwidth katakana
        {
            return "ja";
        }
        return code.Any(c => c is >= '\u4E00' and <= '\u9FFF') ? "zh" : "en";
    }

    internal static bool IsGameRunning(string gameDir)
    {
        string exePath = Path.GetFullPath(Path.Combine(gameDir, "Game.exe"));

        foreach (var process in Process.GetProcessesByName("Game"))
        {
            using (process)
            {
                try
                {
                    string? path = process.MainModule?.FileName;

                    if (path != null &&
                        string.Equals(Path.GetFullPath(path), exePath, StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                }
                catch
                {
                    // Access denied or process exited; ignore.
                }
            }
        }
        return false;
    }
}
