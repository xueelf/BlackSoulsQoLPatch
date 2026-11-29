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
    private const string TempSuffix = ".bsopts.tmp";
    private const string DpiLayer = "HIGHDPIAWARE";
    private const string CompatLayersKey = @"Software\Microsoft\Windows NT\CurrentVersion\AppCompatFlags\Layers";
    internal static readonly string Version = GetVersion();
    private static int _gameGeneration;
    private static bool _isSteam;
    private static string _gameLanguage = "";
    private static string _gameName = "";
    private static string _detectionError = "";
    private static string _scriptTitle = "";
    private static string _legacyScriptTitle = "";
    private static readonly Dictionary<string, string> _installerText = new();
    private static readonly Dictionary<string, string> _gameText = new();

    internal static Action<string>? StatusSink;
    internal static Action<string>? ErrorSink;
    internal static string? LastError { get; set; }

    private static string GetVersion()
    {
        return Assembly.GetExecutingAssembly()
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()!
            .InformationalVersion;
    }

    internal static string T(string key)
    {
        return _installerText[key];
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

    private static void LoadJsonResource(string name, Dictionary<string, string> target)
    {
        using Stream stream = OpenResource(name);
        using var document = JsonDocument.Parse(stream);

        target.Clear();
        foreach (JsonProperty property in document.RootElement.EnumerateObject())
        {
            target[property.Name] = property.Value.GetString()!;
        }
    }

    private static void LoadInstallerLocale()
    {
        string language = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
        if (language != "zh" && language != "ja")
        {
            language = "en";
        }

        LoadJsonResource($"locale.installer.{language}.json", _installerText);
    }

    private static void LoadGameLocale(string language)
    {
        LoadJsonResource($"locale.game.{language}.json", _gameText);

        string version = _gameGeneration == 1 ? "i" : "ii";
        string store = _isSteam ? "steam" : "dlsite";
        _gameText["game.options.label.title"] =
            _gameText[$"game.options.label.title.{version}.{store}"];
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

    internal sealed record GameInspection(
        bool Detected,
        string Name,
        string Platform,
        string Language,
        string? Error);

    internal static GameInspection InspectGame(string gameDir, string archivePath)
    {
        if (!File.Exists(Path.Combine(gameDir, "Game.exe")) || !File.Exists(archivePath))
        {
            return new GameInspection(
                false, "", "", "",
                T("installer.gui.no_game") + "\n" + T("installer.gui.no_game_hint"));
        }

        if (!DetectGame(gameDir))
        {
            return new GameInspection(false, "", "", "", _detectionError);
        }

        try
        {
            _gameLanguage = DetectGameLanguageFromArchive(archivePath);
            LoadGameLocale(_gameLanguage);
        }
        catch (Exception ex)
        {
            return new GameInspection(
                false, _gameName, _isSteam ? "Steam" : "DLsite", "",
                TF("installer.gui.error", ex.Message));
        }

        return new GameInspection(
            true,
            _gameName,
            _isSteam ? "Steam" : "DLsite",
            LanguageLabel(_gameLanguage),
            null);
    }

    private static string DetectGameLanguageFromArchive(string archivePath)
    {
        var archive = RgssArchive.Read(archivePath);
        var scriptsEntry = archive.FindEntry(ScriptsPath)
            ?? throw new InvalidDataException(T("installer.check.archive"));

        var scripts = ScriptsFile.Read(archive.Extract(archivePath, scriptsEntry));
        return DetectGameLanguage(scripts);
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

    internal static bool Install(string archivePath, string backupPath)
    {
        LastError = null;
        Info(T("installer.install.reading"));

        var archive = RgssArchive.Read(archivePath);
        var scriptsEntry = archive.FindEntry(ScriptsPath);
        if (scriptsEntry == null)
        {
            Error(T("installer.check.archive"));
            return false;
        }

        var scripts = ScriptsFile.Read(archive.Extract(archivePath, scriptsEntry));
        int existingIndex = scripts.FindIndexContainingTitle(_scriptTitle, _legacyScriptTitle);
        int mainIndex = scripts.FindIndexByExactTitle("Main");
        if (mainIndex < 0)
        {
            Error(T("installer.check.main"));
            return false;
        }

        bool isUpdate = existingIndex >= 0;
        int newId = isUpdate ? scripts.Entries[existingIndex].Id : scripts.CreateNewId();
        Info(T(isUpdate ? "installer.install.update" : "installer.install.add"));

        byte[] scriptCode = LoadScript();
        byte[] newScripts = isUpdate
            ? scripts.Replace(existingIndex, newId, _scriptTitle, scriptCode)
            : scripts.Insert(mainIndex, newId, _scriptTitle, scriptCode);

        // Verify the modified Marshal stream before touching the archive.
        var verifyScripts = ScriptsFile.Read(newScripts);
        int expectedCount = scripts.Entries.Count + (isUpdate ? 0 : 1);
        if (verifyScripts.Entries.Count != expectedCount)
        {
            throw new InvalidDataException("Modified Scripts.rvdata2 has an unexpected entry count.");
        }
        if (!verifyScripts.ContainsTitle(_scriptTitle))
        {
            throw new InvalidDataException("Patch script missing from modified Scripts.rvdata2.");
        }
        if (verifyScripts.FindByExactTitle("Main") == null)
        {
            throw new InvalidDataException("Main missing from modified Scripts.rvdata2.");
        }

        string tempPath = archivePath + TempSuffix;
        File.Delete(tempPath);

        long archiveSizeMb = (new FileInfo(archivePath).Length + 1024 * 1024 - 1) / (1024 * 1024);
        Info(TF("installer.install.repack", archiveSizeMb));

        RgssArchive.Replace(archivePath, tempPath, archive, scriptsEntry, newScripts);

        // Verify the new archive itself.
        var checkArchive = RgssArchive.Read(tempPath);
        var checkScriptsEntry = checkArchive.FindEntry(ScriptsPath)
            ?? throw new InvalidDataException("Data/Scripts.rvdata2 missing from new archive.");
        var checkScripts = ScriptsFile.Read(checkArchive.Extract(tempPath, checkScriptsEntry));
        if (!checkScripts.ContainsTitle(_scriptTitle))
        {
            throw new InvalidDataException("New archive verification failed.");
        }

        if (!File.Exists(backupPath))
        {
            Info(T("installer.install.backup.start"));
            File.Copy(archivePath, backupPath, overwrite: false);
            Info(TF("installer.install.backup.saved", backupPath));
        }
        else
        {
            Info(TF("installer.install.backup.exists", backupPath));
        }

        File.Move(tempPath, archivePath, overwrite: true);
        AddHighDpiAware(Path.GetDirectoryName(archivePath)!);

        Success(T("installer.install.done"));
        return true;
    }

    internal static bool Uninstall(string archivePath, string backupPath)
    {
        LastError = null;
        if (!File.Exists(backupPath))
        {
            Error(TF("installer.uninstall.backup.missing", backupPath));
            return false;
        }

        File.Copy(backupPath, archivePath, overwrite: true);
        File.Delete(backupPath);

        string optionsPath = Path.Combine(Path.GetDirectoryName(archivePath)!, "Options.ini");
        File.Delete(optionsPath);
        RemoveHighDpiAware(Path.GetDirectoryName(archivePath)!);

        Success(T("installer.uninstall.done"));
        return true;
    }

    private static void AddHighDpiAware(string gameDir)
    {
        try
        {
            string exePath = Path.GetFullPath(Path.Combine(gameDir, "Game.exe"));
            using RegistryKey key = Registry.CurrentUser.CreateSubKey(CompatLayersKey)!;
            string? value = key.GetValue(exePath) as string;
            string[] layers = (value ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);

            if (layers.Any(layer => string.Equals(layer, DpiLayer, StringComparison.OrdinalIgnoreCase)))
            {
                return;
            }

            string updated = layers.Length == 0
                ? $"~ {DpiLayer}"
                : $"{string.Join(' ', layers)} {DpiLayer}";
            key.SetValue(exePath, updated, RegistryValueKind.String);
        }
        catch
        {
        }
    }

    private static void RemoveHighDpiAware(string gameDir)
    {
        try
        {
            string exePath = Path.GetFullPath(Path.Combine(gameDir, "Game.exe"));
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(CompatLayersKey, writable: true);
            if (key?.GetValue(exePath) is not string value)
            {
                return;
            }

            string[] layers = value.Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Where(layer => !string.Equals(layer, DpiLayer, StringComparison.OrdinalIgnoreCase))
                .ToArray();

            if (layers is [] or ["~"])
            {
                key.DeleteValue(exePath, throwOnMissingValue: false);
            }
            else
            {
                key.SetValue(exePath, string.Join(' ', layers), RegistryValueKind.String);
            }
        }
        catch
        {
        }
    }

    private static byte[] LoadScript()
    {
        using var reader = new StreamReader(OpenResource("options.rb"), Encoding.UTF8);
        string code = reader.ReadToEnd();
        var builder = new StringBuilder();

        builder.AppendLine("module BSOPTS");
        builder.AppendLine("  TEXT = {");
        foreach (var pair in _gameText.Where(pair =>
                     pair.Key.StartsWith("game.", StringComparison.Ordinal) &&
                     !pair.Key.StartsWith("game.options.label.title.", StringComparison.Ordinal)))
        {
            builder.Append("    \"")
                .Append(pair.Key["game.".Length..])
                .Append("\" => '")
                .Append(EscapeRuby(pair.Value))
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

    private static bool DetectGame(string gameDir)
    {
        _isSteam = File.Exists(Path.Combine(gameDir, "steam_api.dll"));

        const string titlePrefix = "Title=";
        string ini = Path.Combine(gameDir, "Game.ini");
        string? titleLine = File.Exists(ini)
            ? File.ReadLines(ini, Encoding.Latin1)
                .FirstOrDefault(line => line.StartsWith(titlePrefix, StringComparison.OrdinalIgnoreCase))
            : null;

        if (titleLine != null)
        {
            string title = titleLine[titlePrefix.Length..].Trim();
            if (title.StartsWith(GameTitle, StringComparison.OrdinalIgnoreCase))
            {
                string suffix = title[GameTitle.Length..].TrimStart();

                // Steam uses ASCII II; the DLsite Chinese build uses GBK full-width II.
                if (suffix.StartsWith("II", StringComparison.Ordinal) ||
                    suffix.StartsWith("\u00A2\u00F2", StringComparison.Ordinal))
                {
                    SetGame(2);
                    return true;
                }

                SetGame(1);
                return true;
            }
        }

        _gameLanguage = "";
        _detectionError = T("installer.gui.no_game") + "\n" + T("installer.gui.no_game_hint");
        return false;
    }

    private static void SetGame(int generation)
    {
        _gameGeneration = generation;
        _gameName = generation == 1 ? GameTitle : GameTitle + " II";
        _scriptTitle = _gameName + " QoL";
        _legacyScriptTitle = _gameName + " options";
    }

    private static string DetectGameLanguage(ScriptsFile scripts)
    {
        var vocab = scripts.FindByExactTitle("Vocab")
            ?? throw new InvalidDataException("Vocab script missing.");

        string code = Regex.Replace(ScriptsFile.DecompressCode(vocab), "#.*$", "", RegexOptions.Multiline);

        int kana = Regex.Matches(code, "[\u3040-\u30FF]").Count;
        int cjk = Regex.Matches(code, "[\u4E00-\u9FFF]").Count;
        // Chinese patches may leave a few untranslated Japanese lines.
        if (Regex.IsMatch(code, "[买卖弃档经验伤败胜闪击护复]"))
        {
            return "zh";
        }
        if (kana > 0 && kana * 2 > cjk)
        {
            return "ja";
        }
        if (cjk > 0)
        {
            return "zh";
        }
        return "en";
    }

    internal static bool IsGameRunning(string gameDir)
    {
        string fullDir = Path.GetFullPath(gameDir)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + Path.DirectorySeparatorChar;

        foreach (var process in Process.GetProcessesByName("Game"))
        {
            try
            {
                string? path = process.MainModule?.FileName;
                if (path != null && Path.GetFullPath(path).StartsWith(fullDir, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            catch
            {
                // Access denied or process exited; ignore.
            }
        }

        return false;
    }

    private static void Info(string message) => StatusSink?.Invoke(message);

    private static void Success(string message)
    {
        LastError = null;
        StatusSink?.Invoke(message);
    }

    private static void Error(string message)
    {
        LastError = message;
        ErrorSink?.Invoke(message);
    }
}
