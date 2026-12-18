using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows;
using System.Windows.Controls;

partial class BluLauncher
{
    readonly Dictionary<string, Control> psOptions = new Dictionary<string, Control>();
    sealed class LibraryGame
    {
        public string Name;
        public string Path;
        public bool Xbox;
        public Dictionary<string, string> Options;   // PS5 games: ANYPS5_* values and "extra", per game
        public override string ToString() { return Name; }
    }

    readonly List<LibraryGame> library = new List<LibraryGame>();
    ComboBox editionBox;
    TextBox psGame, psExtra;
    CheckBox smoothBox;
    TextBlock smoothNote;
    Mutex gameSlot;
    bool runPs5;
    bool libraryReady;
    LibraryGame shownGame;       // the game whose PS5 options the fields show
    Dictionary<string, string> psDefaults;

    bool IsPs5 { get { return editionBox.SelectedIndex > 0; } }
    string GamePath { get { return (IsPs5 ? psGame : gameBox).Text.Trim(); } }
    string EditionLogs { get { return IsPs5 ? Path.Combine(logsDir, "AnyPS5") : logsDir; } }

    static bool IsPsExecutable(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        string dir;
        try { dir = Path.GetDirectoryName(Path.GetFullPath(path)) ?? ""; } catch (Exception) { return false; }
        return Directory.Exists(Path.Combine(dir, "app0")) && File.Exists(Path.Combine(dir, @"libs\libkernel.prx"));
    }

    void InitEditions()
    {
        editionBox = F<ComboBox>("EditionBox");
        psGame = F<TextBox>("PsGame");
        On("PsBrowse", () => {
            var picker = new Microsoft.Win32.OpenFileDialog { Filter = "Windows executable|*.exe", Title = "Select the staged AnyPS5 game executable" };
            if (File.Exists(psGame.Text)) picker.InitialDirectory = Path.GetDirectoryName(psGame.Text);
            if (picker.ShowDialog(Window) == true) psGame.Text = picker.FileName;
        });
        AddPsField("ANYPS5_UPSCALER", "Upscaler", "Experimental FSR 1 style directional 12-tap scaling. DLSS has its own setting below.", "Bilinear", "FSR 1 (experimental)");
        AddPsField("ANYPS5_DLSS", "DLSS", "NVIDIA DLSS through Streamline. Needs AnyPS5 libs built with DLSS (feat/pssr-dlss).", "Off", "Quality", "Balanced", "Performance", "DLAA");
        AddPsField("ANYPS5_STREAMLINE_DIR", "DLSS files folder", "Folder with sl.interposer.dll, sl.common.dll, sl.dlss.dll and nvngx_dlss.dll. Blank uses streamline beside the executable.");
        AddPsSlider("ANYPS5_SHARPNESS", "Sharpness", "FSR sharpness from 0 (softest) to 1 (maximum). Only applies when upscaling.", 0.0, 1.0, 0.1);
        AddPsField("ANYPS5_FPS_LIMIT", "FPS cap", "0 disables the cap; otherwise use 10 to 1000.");
        AddPsField("ANYPS5_WINDOW_SIZE", "Window size", "Optional WIDTHxHEIGHT, for example 1920x1080.");
        AddPsField("ANYPS5_WINDOW_MODE", "Window mode", "Choose a normal window, borderless full screen or exclusive full screen.", "Default", "windowed", "borderless", "fullscreen");
        smoothBox = new CheckBox { Content = "NVIDIA Smooth Motion frame generation", ToolTip = "Switches Smooth Motion in the NVIDIA driver profile of this game's executable only (never the global profile). Windows asks for administrator rights to save it." };
        smoothNote = new TextBlock { Style = (Style)Window.FindResource("Note"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(2, 0, 0, 8) };
        smoothBox.Click += delegate { SetSmooth(smoothBox.IsChecked == true); };
        F<StackPanel>("PsFields").Children.Add(smoothBox);
        F<StackPanel>("PsFields").Children.Add(smoothNote);
        AddPsField("ANYPS5_GPU", "Vulkan GPU", "Blank uses automatic selection. Enter part of a device name, such as 4070 SUPER.");
        AddPsField("ANYPS5_PRESENT_MODE", "Presentation mode", "Default uses vertical sync.", "Default", "fifo", "fifo_latest_ready", "mailbox", "immediate");
        AddPsField("ANYPS5_OVERLAY", "Performance overlay", "F10 toggles the overlay during play.", "Default", "On", "Off");
        AddPsField("ANYPS5_OVERLAY_POS", "Overlay position", "Top left, top right, bottom left or bottom right.", "Default", "tl", "tr", "bl", "br");
        AddPsField("ANYPS5_LANGUAGE", "Console language", "Languages available in-game depend on the title.", ("Default|Japanese|English (US)|French|Spanish|German|Italian|Dutch|Portuguese (Portugal)|Russian|Korean|Chinese (Traditional)|Chinese (Simplified)|Finnish|Swedish|Danish|Norwegian|Polish|Portuguese (Brazil)|English (UK)|Turkish|Spanish (Latin America)|Arabic|French (Canada)|Czech|Hungarian|Greek|Romanian|Thai|Vietnamese|Indonesian|Ukrainian").Split('|'));
        AddPsField("ANYPS5_INPUT_CONFIG", "Input mapping file", "Optional INI file. Your connected controller uses SDL's built-in mapping by default.");
        AddPsField("ANYPS5_NO_SHADER_CACHE", "Shader cache", "Keep compiled shaders for later runs.", "Default", "Enabled", "Disabled");
        AddPsField("ANYPS5_SHADER_CACHE_DIR", "Shader cache folder", "Blank uses shader_cache beside the executable.");
        AddPsField("ANYPS5_SCREENSHOTS", "F12 screenshot folder", "Blank uses anyps5-screenshots beside the executable.");
        AddPsField("ANYPS5_SYSTEM_FONTS", "System fonts folder", "Blank uses anyps5-fonts beside the executable (console SST fonts, or the open substitutes).");
        var fields = F<StackPanel>("PsFields");
        fields.Children.Add(new TextBlock { Text = "Advanced environment (one NAME=value per line)", Style = (Style)Window.FindResource("RowLabel"),
            ToolTip = "Any other AnyPS5 switch from docs/user/USAGE.md, e.g. APS5_STALL_WATCHDOG_SECS, APS5_GPU_WAIT_TIMEOUT_MS, APS5_TEXTURE_CACHE_MIB, APS5_PAD_INPUT_FILE." });
        psExtra = new TextBox { AcceptsReturn = true, Height = 65, VerticalContentAlignment = VerticalAlignment.Top, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, FontFamily = new System.Windows.Media.FontFamily("Cascadia Mono, Consolas") };
        fields.Children.Add(psExtra);
        editionBox.SelectionChanged += delegate { ShowEdition(); };
        // The path box edits the selected library game at once, so switching games keeps the edit.
        psGame.TextChanged += delegate { var game = editionBox.SelectedItem as LibraryGame; if (libraryReady && IsPs5 && game != null) game.Path = psGame.Text; };
        psDefaults = CurrentPsOptions();
        On("AddGameButton", AddLibraryGame);
        On("RemoveGameButton", RemoveLibraryGame);
    }

    void AddLibraryGame()
    {
        var picker = new Microsoft.Win32.OpenFileDialog { Filter = "AnyPS5 executable|*.exe", Title = "Select a staged AnyPS5 game executable" };
        if (picker.ShowDialog(Window) != true) return;
        var existing = library.FirstOrDefault(g => !g.Xbox && string.Equals(g.Path, picker.FileName, StringComparison.OrdinalIgnoreCase));
        if (existing != null) { editionBox.SelectedItem = existing; return; }
        // A new game starts from the options on screen, so a game added from a tuned profile keeps the tuning.
        var game = new LibraryGame { Name = new DirectoryInfo(Path.GetDirectoryName(picker.FileName)).Name, Path = picker.FileName, Options = CurrentPsOptions() };
        library.Add(game);
        editionBox.Items.Add(game);
        editionBox.SelectedItem = game;
    }

    void RemoveLibraryGame()
    {
        var game = editionBox.SelectedItem as LibraryGame;
        if (game == null || game.Xbox || editionBox.SelectedIndex == 1) return;
        library.Remove(game);
        editionBox.Items.Remove(game);
        editionBox.SelectedIndex = Math.Min(1, editionBox.Items.Count - 1);
    }

    void LoadLibrary(Dictionary<string, string> settings, bool legacyPs)
    {
        shownGame = null;
        library.Clear();
        editionBox.Items.Clear();
        string xboxPath;
        library.Add(new LibraryGame { Name = "Xbox (BLU)", Path = settings.TryGetValue("game", out xboxPath) ? xboxPath : "", Xbox = true });
        string psPath;
        library.Add(new LibraryGame { Name = "PS5 (AnyPS5)", Path = settings.TryGetValue("ps.game", out psPath) ? psPath : legacyPs ? gameBox.Text : "", Options = Profile(psDefaults, settings, "ps.") });
        int count;
        if (settings.TryGetValue("library.count", out psPath) && int.TryParse(psPath, out count))
            for (int i = 0; i < Math.Min(Math.Max(count, 0), 100); i++) {
                string name, path;
                if (settings.TryGetValue("library." + i + ".name", out name) && settings.TryGetValue("library." + i + ".path", out path))
                    library.Add(new LibraryGame { Name = name, Path = path, Options = Profile(library[1].Options, settings, "library." + i + ".ps.") });
            }
        foreach (var game in library) editionBox.Items.Add(game);
        libraryReady = true;
    }

    void AddPsField(string key, string label, string hint, params string[] choices)
    {
        var panel = F<StackPanel>("PsFields");
        panel.Children.Add(new TextBlock { Text = label, Style = (Style)Window.FindResource("RowLabel"), ToolTip = hint });
        Control field;
        if (choices.Length == 0) field = new TextBox();
        else field = Fill(new ComboBox(), choices);
        field.ToolTip = hint;
        psOptions.Add(key, field);
        panel.Children.Add(field);
    }

    void LoadEditionSettings(Dictionary<string, string> settings)
    {
        bool legacyPs = IsPsExecutable(gameBox.Text);
        LoadLibrary(settings, legacyPs);
        if (legacyPs) gameBox.Text = "";
        string selected;
        int index = settings.TryGetValue("library.selected", out selected) && int.TryParse(selected, out index) ? index : (settings.TryGetValue("edition", out selected) ? selected == "ps5" ? 1 : 0 : legacyPs ? 1 : 0);
        editionBox.SelectedIndex = Math.Max(0, Math.Min(index, editionBox.Items.Count - 1));
        psGame.Text = library[editionBox.SelectedIndex].Path;
        libraryReady = true;
    }

    // A game's profile: the options it inherits, with what the settings file saved under prefix over them.
    Dictionary<string, string> Profile(Dictionary<string, string> inherit, Dictionary<string, string> settings, string prefix)
    {
        var d = new Dictionary<string, string>(inherit);
        foreach (var key in psOptions.Keys.Concat(new[] { "extra" })) { string value; if (settings.TryGetValue(prefix + key, out value)) d[key] = value; }
        return d;
    }

    Dictionary<string, string> CurrentPsOptions()
    {
        var d = psOptions.ToDictionary(e => e.Key, e => OptionValue(e.Value));
        d["extra"] = psExtra.Text;
        return d;
    }

    void ShowPsOptions(Dictionary<string, string> d)
    {
        foreach (var entry in psOptions) {
            string value;
            if (!d.TryGetValue(entry.Key, out value)) continue;
            var box = entry.Value as ComboBox;
            var slider = entry.Value as Slider;
            if (box != null) box.SelectedItem = box.Items.Contains(value) ? value : box.Items[0];
            else if (slider != null) { double parsed; if (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out parsed)) slider.Value = Math.Max(slider.Minimum, Math.Min(slider.Maximum, parsed)); }
            else ((TextBox)entry.Value).Text = value;
        }
        string extra;
        psExtra.Text = d.TryGetValue("extra", out extra) ? extra : "";
    }

    void SaveEditionSettings(List<string> settings)
    {
        if (IsPs5 && editionBox.SelectedItem is LibraryGame) { ((LibraryGame)editionBox.SelectedItem).Path = psGame.Text; ((LibraryGame)editionBox.SelectedItem).Options = CurrentPsOptions(); }
        settings.Add("edition=" + (IsPs5 ? "ps5" : "xbox"));
        settings.Add("library.selected=" + editionBox.SelectedIndex);
        settings.Add("library.count=" + Math.Max(0, library.Count - 2));
        for (int i = 2; i < library.Count; i++) {
            settings.Add("library." + (i - 2) + ".name=" + library[i].Name);
            settings.Add("library." + (i - 2) + ".path=" + library[i].Path);
            foreach (var o in library[i].Options ?? new Dictionary<string, string>())
                settings.Add("library." + (i - 2) + ".ps." + o.Key + "=" + o.Value.Replace("\r\n", "\\n").Replace("\n", "\\n"));
        }
        settings.Add("ps.game=" + library[1].Path);
        foreach (var o in library[1].Options ?? psDefaults)
            settings.Add("ps." + o.Key + "=" + o.Value.Replace("\r\n", "\\n").Replace("\n", "\\n"));
    }

    // What the driver has for the selected PS5 game's executable (read only, no rights needed).
    void ShowSmooth()
    {
        var exe = psGame.Text.Trim();
        smoothBox.IsEnabled = File.Exists(exe);
        if (!File.Exists(exe)) { smoothBox.IsChecked = false; smoothNote.Text = "Pick the game executable to switch Smooth Motion for it (RTX 40 or 50)."; return; }
        try
        {
            string profile;
            smoothBox.IsChecked = SmoothMotion.IsOn(exe, SmoothMotion.Vulkan, out profile);
            smoothNote.Text = profile.Length == 0 ? "Off: " + Path.GetFileName(exe) + " has no NVIDIA driver profile yet. Turning it on makes one for this executable only."
                : (smoothBox.IsChecked == true ? "On" : "Off") + " in the driver profile \"" + profile + "\" (this executable's own).";
        }
        catch (Exception ex) { smoothBox.IsChecked = false; smoothBox.IsEnabled = false; smoothNote.Text = "No NVIDIA driver settings here: " + ex.Message; }
    }

    void SetSmooth(bool on)
    {
        var exe = psGame.Text.Trim();
        if (Running()) { Say("Change Smooth Motion after the game ends: the driver reads it at start.", Yellow); ShowSmooth(); return; }
        smoothBox.IsEnabled = false;
        smoothNote.Text = "Waiting for Windows to allow the change...";
        System.Threading.ThreadPool.QueueUserWorkItem(delegate {
            int code = SmoothMotion.SetElevated(exe, on, SmoothMotion.Vulkan);
            Window.Dispatcher.BeginInvoke(new Action(() => {
                var report = code == -1 ? "Smooth Motion not changed. Windows permission declined." : SmoothMotion.LastReport();
                Say(report, code == 0 ? Green : Yellow);
                ShowSmooth();
                if (code != 0 && psGame.Text.Trim() == exe) smoothNote.Text = report;
            }));
        });
    }

    static string OptionValue(Control control)
    {
        var box = control as ComboBox;
        if (box != null) return V(box);
        var slider = control as Slider;
        if (slider != null) return slider.Value.ToString("0.0", CultureInfo.InvariantCulture);
        return ((TextBox)control).Text;
    }

    void AddPsSlider(string key, string label, string hint, double min, double max, double step)
    {
        var panel = F<StackPanel>("PsFields");
        panel.Children.Add(new TextBlock { Text = label, Style = (Style)Window.FindResource("RowLabel"), ToolTip = hint });
        var slider = new Slider { Minimum = min, Maximum = max, TickFrequency = step, IsSnapToTickEnabled = true, ToolTip = hint, Margin = new Thickness(2, 0, 2, 4) };
        psOptions.Add(key, slider);
        panel.Children.Add(slider);
    }

    void ShowEdition()
    {
        if (libraryReady && editionBox.SelectedIndex >= 0) {
            var game = editionBox.SelectedItem as LibraryGame;
            // Each PS5 game has its own options: keep what the fields show for the game being left, show the next one's.
            if (shownGame != null && !shownGame.Xbox && shownGame != game) shownGame.Options = CurrentPsOptions();
            if (game != null && !game.Xbox && game != shownGame) { psGame.Text = game.Path; ShowPsOptions(game.Options ?? psDefaults); }
            shownGame = game;
            if (game != null && !game.Xbox) ShowSmooth();
        }
        var xbox = IsPs5 ? Visibility.Collapsed : Visibility.Visible;
        foreach (string name in new[] { "XboxSettings", "CheckPcButton", "DiscordPanel", "VramCard" })
            F<FrameworkElement>(name).Visibility = xbox;
        F<FrameworkElement>("PsSettings").Visibility = IsPs5 ? Visibility.Visible : Visibility.Collapsed;
        F<Button>("LastRunButton").Content = IsPs5 ? "Open last AnyPS5 log" : "Sum up the last run";
        F<Button>("RemoveGameButton").IsEnabled = editionBox.SelectedIndex > 1 && !Running();
        ShowModsEdition();
        if (started != null && !Running() && runPs5 != IsPs5) {
            // Clear the previous edition's telemetry and log before switching.
            started = null; gamePid = 0; logPath = null;
            logBox.Document.Blocks.Clear(); Banner(null, null);
            foreach (var field in new[] { fpsValue, memValue, vramValue, shaderValue, timeValue }) field.Text = "-";
            SetIdle("Ready.");
        }
    }

    string PsCacheDir()
    {
        var value = ((TextBox)psOptions["ANYPS5_SHADER_CACHE_DIR"]).Text.Trim();
        return Path.Combine(Path.GetDirectoryName(psGame.Text) ?? "", value.Length == 0 ? "shader_cache" : value);
    }

    void ShowLastPsLog()
    {
        var last = Directory.Exists(EditionLogs) ? new DirectoryInfo(EditionLogs).GetFiles("anyps5-*.log")
            .OrderByDescending(f => f.LastWriteTimeUtc).FirstOrDefault() : null;
        if (last == null) Say("No AnyPS5 launcher log yet.", Dim);
        else Process.Start("notepad.exe", "\"" + last.FullName + "\"");
    }

    ProcessStartInfo LaunchSettings()
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(GamePath));
        var info = new ProcessStartInfo(IsPs5 ? Path.GetFullPath(GamePath) : XboxRunner, IsPs5 ? "" : Args()) {
            WorkingDirectory = dir, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true
        };
        if (!IsPs5) {
            if (ViseOn) {
                var config = new System.Xml.XmlDocument { XmlResolver = null };
                config.Load(Path.Combine(dir, "MicrosoftGame.config"));
                if (!Path.GetFileName(GamePath).Equals("game_scarlett_master.exe", StringComparison.OrdinalIgnoreCase)
                    || config.SelectSingleNode("/Game/Identity[@Version='1.0.2.1']") == null)
                    throw new IOException("VISE requires the Xbox game build 1.0.2.1. Turn it off for other games.");
                ValidateVise(ViseDir, runner);
            }
            return info;
        }
        if (!Directory.Exists(Path.Combine(dir, "app0")) || !File.Exists(Path.Combine(dir, @"libs\libkernel.prx")))
            throw new IOException("Choose the staged AnyPS5 executable beside app0 and libs (including libkernel.prx).");
        foreach (var entry in psOptions) {
            var box = entry.Value as ComboBox;
            string value = OptionValue(entry.Value).Trim();
            if (box != null && box.SelectedIndex == 0 || value.Length == 0) continue;
            switch (entry.Key) {
                case "ANYPS5_LANGUAGE": value = (box.SelectedIndex - 1).ToString(); break;
                case "ANYPS5_OVERLAY": value = value == "On" ? "1" : "0"; break;
                case "ANYPS5_NO_SHADER_CACHE": value = value == "Disabled" ? "1" : "0"; break;
                case "ANYPS5_DLSS": value = value.ToLowerInvariant(); break;
                case "ANYPS5_UPSCALER":
                    value = value == "FSR 1 (experimental)" ? "fsr1" : "bilinear";
                    break;
            }
            if (entry.Key == "ANYPS5_SHARPNESS" && value == "0.0") continue;
            if (entry.Key == "ANYPS5_UPSCALER" && value == "bilinear") continue;
            info.EnvironmentVariables[entry.Key] = value;
        }
        // AnyPS5 Vulkan presentation uses its own FSR switch and RCAS attenuation
        // in stops. Keep the older presentation options for existing builds.
        if (info.EnvironmentVariables["ANYPS5_UPSCALER"] == "fsr1")
        {
            var strength = ((Slider)psOptions["ANYPS5_SHARPNESS"]).Value;
            info.EnvironmentVariables["ANYPS5_UPSCALE"] = "fsr";
            info.EnvironmentVariables["ANYPS5_FSR_SHARPNESS"] =
                (2.0 * (1.0 - strength)).ToString("0.0", CultureInfo.InvariantCulture);
        }
        foreach (string raw in psExtra.Text.Split('\n')) {
            string line = raw.Trim();
            if (line.Length == 0) continue;
            int at = line.IndexOf('=');
            if (at < 1 || !Regex.IsMatch(line.Substring(0, at), @"^[A-Za-z_][A-Za-z0-9_]*$"))
                throw new FormatException("Use NAME=value for each advanced environment setting.");
            info.EnvironmentVariables[line.Substring(0, at)] = line.Substring(at + 1);
        }
        // File mods (AnyPS5 libc, ANYPS5_MODS_FILES): mods\ps5\files replaces /app0's files at the same paths. A value
        // set under Advanced wins.
        if (string.IsNullOrEmpty(info.EnvironmentVariables["ANYPS5_MODS_FILES"]) && Directory.Exists(FilesDir) && Directory.EnumerateFiles(FilesDir, "*", SearchOption.AllDirectories).Any())
            info.EnvironmentVariables["ANYPS5_MODS_FILES"] = FilesDir;
        string dlss = info.EnvironmentVariables["ANYPS5_DLSS"];
        if (!string.IsNullOrEmpty(dlss) && dlss != "off") {
            string sl = info.EnvironmentVariables["ANYPS5_STREAMLINE_DIR"];
            sl = string.IsNullOrEmpty(sl) ? Path.Combine(dir, "streamline") : Path.Combine(dir, sl);
            var missing = new[] { "sl.interposer.dll", "sl.common.dll", "sl.dlss.dll", "nvngx_dlss.dll" }.Where(n => !File.Exists(Path.Combine(sl, n))).ToList();
            if (missing.Count > 0) throw new IOException("DLSS needs " + string.Join(", ", missing) + " in " + sl);
        }
        string input = info.EnvironmentVariables["ANYPS5_INPUT_CONFIG"];
        if (!string.IsNullOrEmpty(input) && !File.Exists(Path.Combine(dir, input)))
            throw new IOException("Input mapping file missing: " + input);
        return info;
    }

    bool TakeGameSlot()
    {
        if (gameSlot != null) ReleaseGameSlot();
        var slot = new Mutex(false, @"Global\BluOneGame");
        try {
            bool held;
            try { held = slot.WaitOne(0); } catch (AbandonedMutexException) { held = true; }
            if (!held) { Banner(Yellow, "Another game run holds the shared game slot."); return false; }
            gameSlot = slot;
            foreach (var p in Process.GetProcesses()) using (p) {
                if (!Regex.IsMatch(p.ProcessName, @"^(RocketLeague|VALORANT(?:-Win64-Shipping)?|blu|game_scarlett_master|FortniteClient.*|cs2|r5apex|eldenring)$", RegexOptions.IgnoreCase)
                    && !library.Any(g => g.Path.Length > 0 && string.Equals(Path.GetFileNameWithoutExtension(g.Path), p.ProcessName, StringComparison.OrdinalIgnoreCase))) continue;
                Banner(Yellow, "Close " + p.ProcessName + " before starting another game.");
                ReleaseGameSlot();
                return false;
            }
            return true;
        } catch (Exception ex) {
            if (gameSlot != null) ReleaseGameSlot();
            Banner(Red, "Could not acquire the game slot: " + ex.Message);
            return false;
        } finally { if (gameSlot == null) slot.Dispose(); }
    }

    void ReleaseGameSlot()
    {
        if (gameSlot == null) return;
        gameSlot.ReleaseMutex(); gameSlot.Dispose(); gameSlot = null;
    }
}
