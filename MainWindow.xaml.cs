using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;

namespace FM4Launcher;

public sealed partial class MainWindow : Window
{
    // Fixed layout of this install.
    private const string Root = @"C:\FM4";
    private static readonly string Repo = Path.Combine(Root, "fm4-static-recomp");
    private static readonly string GameRoot = Path.Combine(Root, "disc1");
    private static readonly string Exe = Path.Combine(Repo, @"out\build\win-amd64-release\fm4_static_recomp.exe");
    private static readonly string StateRoot = Path.Combine(Repo, @".local\state");
    private static readonly string UserRoot = Path.Combine(StateRoot, "user");
    private static readonly string LogFile = Path.Combine(StateRoot, @"logs\runtime.log");
    private static readonly string BackupRoot = Path.Combine(Root, "save-backups");
    private static readonly string SettingsFile = Path.Combine(Root, "launcher-settings.json");
    private const string ContentProfile = "0000000000000000";
    private const string TitleId = "4D530910";
    private const string ProcessName = "fm4_static_recomp";

    private readonly DispatcherQueueTimer _timer;
    private bool _loading = true;
    private bool _updating;
    private bool _gameRunning;

    public MainWindow()
    {
        InitializeComponent();
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(TitleBar);
        AppWindow.Resize(new SizeInt32(1000, 660));
        AppWindow.Title = "FM4 Launcher";

        LoadSettings();
        _loading = false;

        _timer = DispatcherQueue.CreateTimer();
        _timer.Interval = TimeSpan.FromSeconds(2);
        _timer.Tick += (_, _) => RefreshStatus();
        _timer.Start();
        RefreshStatus();
        _ = RefreshBuildInfoAsync();
    }

    // ---------- Status ----------

    private void RefreshStatus()
    {
        _gameRunning = Process.GetProcessesByName(ProcessName).Length > 0;
        bool built = File.Exists(Exe);

        PlayButton.IsEnabled = built && !_gameRunning && !_updating;
        BackupButton.IsEnabled = !_gameRunning;
        UpdateButton.IsEnabled = !_gameRunning && !_updating;

        if (_updating)
        {
            SetStatus("Updating…", Colors.Orange);
            PlayText.Text = "PLAY";
            PlayIcon.Glyph = "\uE768";
        }
        else if (_gameRunning)
        {
            SetStatus("Game is running", Color(0x4C, 0xC2, 0x6A));
            PlayText.Text = "RUNNING";
            PlayIcon.Glyph = "\uE7FC";
        }
        else if (!built)
        {
            SetStatus("Game not built yet: use Update & rebuild", Colors.IndianRed);
            PlayText.Text = "PLAY";
            PlayIcon.Glyph = "\uE768";
        }
        else
        {
            SetStatus("Ready", Color(0x8A, 0x8A, 0x8A));
            PlayText.Text = "PLAY";
            PlayIcon.Glyph = "\uE768";
        }

        var lastSave = FindLastSave();
        LastSaveText.Text = lastSave is { } t
            ? $"Last saved {Relative(t)} ({t:MMM d, h:mm tt})"
            : "No career save yet";

        var packages = Path.Combine(UserRoot, ContentProfile, TitleId, "00000002");
        int count = Directory.Exists(packages) ? Directory.GetDirectories(packages).Length : 0;
        ContentText.Text = count >= 4 ? "Disc 2 content installed (4 packages)"
            : count > 0 ? $"Disc 2 content partly installed ({count} of 4)"
            : "Disc 2 content not installed";
    }

    private void SetStatus(string text, Windows.UI.Color color)
    {
        StatusText.Text = text;
        StatusDot.Fill = new SolidColorBrush(color);
    }

    private static Windows.UI.Color Color(byte r, byte g, byte b) => Windows.UI.Color.FromArgb(255, r, g, b);

    private static IEnumerable<string> ProfileDirs() =>
        Directory.Exists(UserRoot)
            ? Directory.GetDirectories(UserRoot).Where(d =>
                !string.Equals(Path.GetFileName(d), ContentProfile, StringComparison.OrdinalIgnoreCase))
            : [];

    private static DateTime? FindLastSave()
    {
        DateTime? newest = null;
        foreach (var profile in ProfileDirs())
        {
            var dir = Path.Combine(profile, TitleId, "00000001", "ForzaProfile");
            if (!Directory.Exists(dir)) continue;
            foreach (var f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
            {
                var t = File.GetLastWriteTime(f);
                if (newest is null || t > newest) newest = t;
            }
        }
        return newest;
    }

    private static string Relative(DateTime t)
    {
        var d = DateTime.Now - t;
        if (d.TotalMinutes < 1) return "just now";
        if (d.TotalHours < 1) return $"{(int)d.TotalMinutes} min ago";
        if (d.TotalDays < 1) return $"{(int)d.TotalHours} h ago";
        return $"{(int)d.TotalDays} d ago";
    }

    private async Task RefreshBuildInfoAsync()
    {
        string built = File.Exists(Exe) ? $"Built {File.GetLastWriteTime(Exe):MMM d, yyyy h:mm tt}" : "Not built";
        string commit = "";
        try
        {
            var (code, output) = await RunCaptureAsync("git", ["-C", Repo, "log", "-1", "--format=%h %s"]);
            if (code == 0) commit = output.Trim();
        }
        catch { /* git missing: leave it out */ }
        BuildText.Text = string.IsNullOrEmpty(commit) ? built : $"{built}\nSource: {commit}";
    }

    // ---------- Play ----------

    private void Play_Click(object sender, RoutedEventArgs e)
    {
        if (Process.GetProcessesByName(ProcessName).Length > 0) { RefreshStatus(); return; }
        try
        {
            foreach (var d in new[] { "user", "update", "cache", "logs" })
                Directory.CreateDirectory(Path.Combine(StateRoot, d));
            if (File.Exists(LogFile)) File.Delete(LogFile);

            var psi = new ProcessStartInfo(Exe)
            {
                UseShellExecute = false,
                WorkingDirectory = Path.GetDirectoryName(Exe)!,
            };
            psi.ArgumentList.Add($"--game_data_root={GameRoot}");
            psi.ArgumentList.Add($"--user_data_root={UserRoot}");
            psi.ArgumentList.Add($"--update_data_root={Path.Combine(StateRoot, "update")}");
            psi.ArgumentList.Add($"--cache_root={Path.Combine(StateRoot, "cache")}");
            psi.ArgumentList.Add($"--log_file={LogFile}");
            psi.ArgumentList.Add("--gpu_backend=vulkan");
            if (ScaleBox.SelectedItem is ComboBoxItem { Tag: string scale } && scale.Length > 0)
                psi.ArgumentList.Add($"--resolution_scale={scale}");
            foreach (var arg in SplitArgs(ExtraArgsBox.Text))
                psi.ArgumentList.Add(arg);

            Process.Start(psi);
            SetStatus("Starting…", Color(0x4C, 0xC2, 0x6A));
            PlayButton.IsEnabled = false;
        }
        catch (Exception ex)
        {
            ShowNotice(InfoBarSeverity.Error, "Could not start the game", ex.Message);
        }
    }

    // Splits on whitespace, keeping "quoted parts" together.
    private static IEnumerable<string> SplitArgs(string text)
    {
        var current = new StringBuilder();
        bool quoted = false;
        foreach (char c in text)
        {
            if (c == '"') { quoted = !quoted; continue; }
            if (char.IsWhiteSpace(c) && !quoted)
            {
                if (current.Length > 0) { yield return current.ToString(); current.Clear(); }
                continue;
            }
            current.Append(c);
        }
        if (current.Length > 0) yield return current.ToString();
    }

    // ---------- Saves ----------

    private void OpenSaves_Click(object sender, RoutedEventArgs e)
    {
        var target = ProfileDirs().Select(p => Path.Combine(p, TitleId, "00000001")).FirstOrDefault(Directory.Exists)
                     ?? UserRoot;
        OpenPath(target);
    }

    private async void Backup_Click(object sender, RoutedEventArgs e)
    {
        var profiles = ProfileDirs().ToList();
        if (profiles.Count == 0)
        {
            ShowNotice(InfoBarSeverity.Warning, "Nothing to back up", "No career save was found yet.");
            return;
        }
        BackupButton.IsEnabled = false;
        try
        {
            Directory.CreateDirectory(BackupRoot);
            var zip = Path.Combine(BackupRoot, $"FM4-saves-{DateTime.Now:yyyyMMdd-HHmmss}.zip");
            await Task.Run(() =>
            {
                using var archive = ZipFile.Open(zip, ZipArchiveMode.Create);
                foreach (var profile in profiles)
                {
                    var name = Path.GetFileName(profile);
                    foreach (var file in Directory.EnumerateFiles(profile, "*", SearchOption.AllDirectories))
                    {
                        var entry = Path.Combine(name, Path.GetRelativePath(profile, file)).Replace('\\', '/');
                        archive.CreateEntryFromFile(file, entry, CompressionLevel.Optimal);
                    }
                }
            });
            ShowNotice(InfoBarSeverity.Success, "Saves backed up", zip);
        }
        catch (Exception ex)
        {
            ShowNotice(InfoBarSeverity.Error, "Backup failed", ex.Message);
        }
        finally
        {
            RefreshStatus();
        }
    }

    private void OpenLog_Click(object sender, RoutedEventArgs e)
    {
        if (File.Exists(LogFile))
            Process.Start(new ProcessStartInfo("notepad.exe") { ArgumentList = { LogFile } });
        else
            ShowNotice(InfoBarSeverity.Informational, "No log yet", "The game writes its log when it runs.");
    }

    private static void OpenPath(string path) =>
        Process.Start(new ProcessStartInfo("explorer.exe") { ArgumentList = { path } });

    // ---------- Update ----------

    private async void Update_Click(object sender, RoutedEventArgs e)
    {
        if (Process.GetProcessesByName(ProcessName).Length > 0) return;
        _updating = true;
        RefreshStatus();
        UpdateOutput.Text = "";
        UpdateOutput.Visibility = Visibility.Visible;
        UpdateProgress.Visibility = Visibility.Visible;
        try
        {
            int code = await RunStreamingAsync("git", ["-C", Repo, "pull"]);
            if (code != 0) throw new Exception($"git pull failed (exit {code}).");
            code = await RunStreamingAsync("powershell.exe",
                ["-NoProfile", "-ExecutionPolicy", "Bypass", "-File", Path.Combine(Repo, @"tools\setup.ps1"),
                 "-GameRoot", GameRoot]);
            if (code != 0) throw new Exception($"Setup failed (exit {code}). See {Path.Combine(Repo, @".local\logs")}.");
            ShowNotice(InfoBarSeverity.Success, "Up to date", "The game was updated and rebuilt.");
        }
        catch (Exception ex)
        {
            ShowNotice(InfoBarSeverity.Error, "Update failed", ex.Message);
        }
        finally
        {
            _updating = false;
            UpdateProgress.Visibility = Visibility.Collapsed;
            RefreshStatus();
            _ = RefreshBuildInfoAsync();
        }
    }

    private Task<int> RunStreamingAsync(string file, string[] args)
    {
        var psi = NewHiddenProcess(file, args);
        var process = new Process { StartInfo = psi, EnableRaisingEvents = true };
        var done = new TaskCompletionSource<int>();
        DataReceivedEventHandler append = (_, e) =>
        {
            if (e.Data is null) return;
            DispatcherQueue.TryEnqueue(() =>
            {
                UpdateOutput.Text += e.Data + "\n";
                UpdateOutput.SelectionStart = UpdateOutput.Text.Length;
            });
        };
        process.OutputDataReceived += append;
        process.ErrorDataReceived += append;
        process.Exited += (_, _) =>
        {
            process.WaitForExit();
            done.TrySetResult(process.ExitCode);
            process.Dispose();
        };
        DispatcherQueue.TryEnqueue(() => UpdateOutput.Text += $"> {file} {string.Join(' ', args)}\n");
        process.Start();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        return done.Task;
    }

    private static async Task<(int, string)> RunCaptureAsync(string file, string[] args)
    {
        using var process = Process.Start(NewHiddenProcess(file, args))!;
        string output = await process.StandardOutput.ReadToEndAsync();
        await process.WaitForExitAsync();
        return (process.ExitCode, output);
    }

    private static ProcessStartInfo NewHiddenProcess(string file, string[] args)
    {
        var psi = new ProcessStartInfo(file)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = Repo,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        return psi;
    }

    // ---------- Settings ----------

    private sealed record Settings(string Scale, string ExtraArgs);

    private void LoadSettings()
    {
        Settings settings = new("", "");
        try
        {
            if (File.Exists(SettingsFile))
                settings = JsonSerializer.Deserialize<Settings>(File.ReadAllText(SettingsFile)) ?? settings;
        }
        catch { /* bad file: use defaults */ }

        ScaleBox.SelectedIndex = 0;
        for (int i = 0; i < ScaleBox.Items.Count; i++)
            if (ScaleBox.Items[i] is ComboBoxItem { Tag: string tag } && tag == settings.Scale)
                ScaleBox.SelectedIndex = i;
        ExtraArgsBox.Text = settings.ExtraArgs ?? "";
    }

    private void Option_Changed(object sender, object e)
    {
        if (_loading) return;
        try
        {
            var scale = ScaleBox.SelectedItem is ComboBoxItem { Tag: string tag } ? tag : "";
            var json = JsonSerializer.Serialize(new Settings(scale, ExtraArgsBox.Text),
                new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(SettingsFile, json);
        }
        catch (Exception ex)
        {
            ShowNotice(InfoBarSeverity.Warning, "Settings not saved", ex.Message);
        }
    }

    private void ShowNotice(InfoBarSeverity severity, string title, string message)
    {
        Notice.Severity = severity;
        Notice.Title = title;
        Notice.Message = message;
        Notice.IsOpen = true;
    }
}
