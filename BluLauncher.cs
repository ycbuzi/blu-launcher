// BLU Launcher: a front end for blu.exe and AnyPS5 games. This window holds settings, embeds the game window,
// starts and stops the game, and shows live what it is doing: state, frames a second, video
// memory, memory, shaders being made, and the play log as it is written, with a banner for what needs fixing. It also
// turns mods on and off and sets up Discord's "Playing" card.
// The look is LauncherUi.xaml (WPF, built in as a resource): a Windows 11 acrylic window with rounded corners.
// Build: build-launcher.cmd (the .NET Framework's own csc, C# 5; no SDK needed).
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using WinForms = System.Windows.Forms;

static class Program
{
    [STAThread]
    // "BLU Launcher.exe --play" starts the game with the saved settings as soon as the window shows (for a shortcut).
    // "BLU Launcher.exe <mod.zip|mod.dll|folder>..." adds those mods and shows the Mods tab.
    static void Main(string[] args)
    {
        if (args.Length >= 4 && args[0] == "--smooth-motion") { Environment.ExitCode = SmoothMotion.Elevated(args); return; }
        var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
        var launcher = new BluLauncher();
        if (args.Any(a => a.Equals("--play", StringComparison.OrdinalIgnoreCase))) launcher.Window.ContentRendered += delegate { launcher.Play(); };
        // Mods given to the exe (dropped on its icon, or "Open with"): .dll, .zip or folders, added as the Mods tab adds them.
        var mods = args.Where(a => !a.StartsWith("--") && (Directory.Exists(a) || Regex.IsMatch(a, @"\.(dll|zip)$", RegexOptions.IgnoreCase) && File.Exists(a))).ToArray();
        if (mods.Length > 0) launcher.Window.ContentRendered += delegate { launcher.Tab(1); launcher.InstallMods(mods); };
        app.Run(launcher.Window);
    }
}

partial class BluLauncher
{
    static Brush B(uint argb)
    {
        var b = new SolidColorBrush(Color.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb));
        b.Freeze();
        return b;
    }
    static readonly Brush Fore = B(0xFFE6EAF2), Dim = B(0xFF8E97A8), Blue = B(0xFF6FA8FF), Red = B(0xFFFF7070);
    static readonly Brush Yellow = B(0xFFF0C85A), Green = B(0xFF6EDC8C);

    public readonly Window Window;
    string root, runner, rigScript;
    readonly string home, logsDir, shaderDir, settingsFile, modsDir;

    readonly TextBox gameBox, extraBox, commandBox, fileList, discordBox;
    readonly ComboBox consoleBox, resBox, dlssBox, fgBox, fgTypeBox, fpsBox, workersBox;
    readonly CheckBox borderlessBox, preloadBox, filesOn;
    readonly Button playButton, stopButton, maxButton;
    readonly FrameworkElement fgNote, advancedPanel, vramCard;
    readonly TextBlock stateValue, fpsValue, memValue, commitValue, shaderValue, timeValue, vramValue, bannerText;
    readonly Border banner;
    readonly RichTextBox logBox;
    readonly StackPanel dllPanel;
    readonly FrameworkElement[] pages;
    readonly DispatcherTimer timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };

    Process started;            // what this window started (blu.exe play, which starts the game process)
    DateTime startedAt;
    string logPath;             // the run's play log
    long logPos;
    int gamePid;
    DateTime? framesAt, windowAt;
    IntPtr window = IntPtr.Zero;
    bool madeBorderless, listingMods;
    EmbeddedGameHost embeddedGameHost;
    IntPtr embeddedWindow, embeddedParent;
    long embeddedStyle;
    WindowRect embeddedRect;     // where the embedded window was before, for giving it back
    bool embeddedOptOut;
    bool viseRun, ownedPane;
    long paneExStyle;
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hwnd);
    int shadersAtStart = -1, tick;
    readonly List<double> fpsRecent = new List<double>();
    readonly HashSet<string> said = new HashSet<string>();
    string bluRoot;            // launcher-settings.txt blu.root=<folder with blu.exe or target\release\blu.exe>
    string discordId = "";      // launcher-settings.txt discord=<Application ID>; empty: blu.exe's own; off: no card

    T F<T>(string name) where T : class
    {
        var o = Window.FindName(name) as T;
        if (o == null) throw new InvalidOperationException("LauncherUi.xaml has no " + typeof(T).Name + " " + name);
        return o;
    }

    void On(string button, Action act) { F<Button>(button).Click += delegate { act(); }; }

    public BluLauncher()
    {
        home = Environment.GetEnvironmentVariable("BLU_HOME");
        if (string.IsNullOrEmpty(home)) home = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "blu");
        logsDir = Path.Combine(home, "logs");
        shaderDir = Path.Combine(home, @"cache\shaders");
        settingsFile = Path.Combine(home, "launcher-settings.txt");
        modsDir = Path.Combine(home, "mods");
        ReadKv().TryGetValue("blu.root", out bluRoot);
        SetRoot(FindRoot(bluRoot));

        using (var s = typeof(BluLauncher).Assembly.GetManifestResourceStream("LauncherUi.xaml")) Window = (Window)XamlReader.Load(s);

        gameBox = F<TextBox>("GameBox"); extraBox = F<TextBox>("ExtraBox"); commandBox = F<TextBox>("CommandBox");
        fileList = F<TextBox>("FileList"); discordBox = F<TextBox>("DiscordBox");
        consoleBox = Fill(F<ComboBox>("ConsoleBox"), "Series X", "Series S");
        resBox = Fill(F<ComboBox>("ResBox"), "1440", "1080to1440", "4k");
        dlssBox = Fill(F<ComboBox>("DlssBox"), "quality", "balanced", "performance", "ultraperformance", "dlaa", "off");
        fgBox = Fill(F<ComboBox>("FgBox"), "off", "2x", "3x", "4x", "5x", "6x");
        fgTypeBox = Fill(F<ComboBox>("FgTypeBox"), "auto", "dlss", "fsr", "fsr4");
        fpsBox = Fill(F<ComboBox>("FpsBox"), "1000", "30", "60", "120", "144", "165");
        workersBox = Fill(F<ComboBox>("WorkersBox"), "auto", "2", "4", "6", "8", "12");
        borderlessBox = F<CheckBox>("BorderlessBox"); preloadBox = F<CheckBox>("PreloadBox"); filesOn = F<CheckBox>("FilesOn");
        playButton = F<Button>("PlayButton"); stopButton = F<Button>("StopButton"); maxButton = F<Button>("MaxButton");
        fgNote = F<FrameworkElement>("FgNote"); advancedPanel = F<FrameworkElement>("AdvancedPanel"); vramCard = F<FrameworkElement>("VramCard");
        stateValue = F<TextBlock>("StateValue"); fpsValue = F<TextBlock>("FpsValue"); memValue = F<TextBlock>("MemValue");
        commitValue = F<TextBlock>("CommitValue"); shaderValue = F<TextBlock>("ShaderValue"); timeValue = F<TextBlock>("TimeValue");
        vramValue = F<TextBlock>("VramValue"); bannerText = F<TextBlock>("BannerText"); banner = F<Border>("Banner");
        logBox = F<RichTextBox>("LogBox"); dllPanel = F<StackPanel>("DllPanel");
        pages = new[] { F<FrameworkElement>("ActivityPage"), F<FrameworkElement>("ModsPage"), F<FrameworkElement>("ToolsPage"), F<FrameworkElement>("RunsPage") };

        logBox.Document = new FlowDocument { PagePadding = new Thickness(0), FontFamily = logBox.FontFamily, FontSize = logBox.FontSize };
        embeddedGameHost = new EmbeddedGameHost();
        F<Panel>("EmbeddedGameHostPanel").Children.Add(embeddedGameHost);
        embeddedGameHost.SizeChanged += delegate { ResizeEmbeddedWindow(); };
        Window.LocationChanged += delegate { if (ownedPane) ResizeEmbeddedWindow(); };
        Window.StateChanged += delegate { if (ownedPane) ResizeEmbeddedWindow(); };
        On("PsZoomButton", () => {
            if (!runPs5 || embeddedWindow == IntPtr.Zero || ownedPane) return;
            psQuarter = !psQuarter;
            F<Button>("PsZoomButton").Content = psQuarter ? "Show full frame" : "Fit quarter image";
            ResizeEmbeddedWindow();
        });
        On("DetachGameButton", () => { embeddedOptOut = true; DetachEmbeddedWindow(); });

        // Window frame: own title bar buttons; the acrylic backdrop, dark frame and rounded corners come from Windows.
        Window.SourceInitialized += delegate { Glass(); };
        On("MinButton", () => Window.WindowState = WindowState.Minimized);
        On("MaxButton", () => Window.WindowState = Window.WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized);
        On("CloseButton", () => Window.Close());
        Window.StateChanged += delegate
        {
            bool max = Window.WindowState == WindowState.Maximized;
            F<Grid>("Root").Margin = new Thickness(max ? 8 : 0);   // a maximized frameless window reaches past the screen
            maxButton.Content = max ? "\uE923" : "\uE922";
        };
        var glow = F<FrameworkElement>("GlowRight");
        Window.SizeChanged += delegate
        {
            Canvas.SetLeft(glow, Window.ActualWidth - 470);
            Canvas.SetTop(glow, Window.ActualHeight - 440);
        };

        On("PlayButton", Play);
        On("StopButton", Stop);
        On("PickGameButton", PickGame);
        On("ResetButton", () => { PresetForPc(); ShowCommand(); });
        On("SmoothButton", () => { PresetSmooth(); ShowCommand(); });
        On("SharpFgButton", () => { PresetSharpFg(); ShowCommand(); });
        On("AdvancedButton", () =>
        {
            bool show = advancedPanel.Visibility != Visibility.Visible;
            advancedPanel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            F<Button>("AdvancedButton").Content = show ? "Advanced settings  \u25b4" : "Advanced settings  \u25be";
        });
        F<Button>("AdvancedButton").Content = "Advanced settings  \u25be";
        F<RadioButton>("TabActivity").Checked += delegate { ShowPage(0); };
        F<RadioButton>("TabMods").Checked += delegate { ShowPage(1); };
        F<RadioButton>("TabTools").Checked += delegate { ShowPage(2); };
        F<RadioButton>("TabRuns").Checked += delegate { ShowPage(3); };
        On("AddDllButton", AddDll);
        var modsPage = F<FrameworkElement>("ModsPage"); modsPage.AllowDrop = true; modsPage.Drop += DropOnMods; modsPage.DragOver += DragOverMods;
        On("OpenModsButton", OpenModsFolder);
        On("RefreshModsButton", ListMods);
        On("AllModsButton", ToggleAllMods);
        On("ViseButton", ChangeVise);
        On("ViseFolder", () => OpenFolder(ViseDir));
        On("CopyGameFileButton", CopyGameFile);
        On("ExportModsButton", ExportMods);
        filesOn.Checked += delegate { SetFiles(true); };
        filesOn.Unchecked += delegate { SetFiles(false); };
        On("CheckPcButton", () => { Tab(0); RunRig("-Check"); });
        On("LastRunButton", () => { Tab(0); if (IsPs5) ShowLastPsLog(); else RunRig("-Summary"); });
        On("LogsFolderButton", () => OpenFolder(EditionLogs));
        On("ModsFolderButton", OpenModsFolder);
        On("ShaderFolderButton", () => OpenFolder(IsPs5 ? PsCacheDir() : shaderDir));
        On("GameFolderButton", () => { try { OpenFolder(Path.GetDirectoryName(GamePath)); } catch { } });
        On("DiscordSaveButton", SetDiscord);

        InitEditions();
        InitRuns();
        InitPad();
        InitUpdate();
        LoadSettings();
        ShowEdition();
        foreach (var c in new[] { consoleBox, resBox, dlssBox, fgBox, fgTypeBox, fpsBox, workersBox })
            c.SelectionChanged += delegate { ShowCommand(); };
        fgBox.SelectionChanged += delegate { ShowFgNote(); };
        gameBox.TextChanged += delegate { ShowCommand(); };
        extraBox.TextChanged += delegate { ShowCommand(); };
        preloadBox.Checked += delegate { ShowCommand(); };
        preloadBox.Unchecked += delegate { ShowCommand(); };
        ShowFgNote();
        discordBox.Text = discordId;
        ShowCommand();
        ListMods();
        SetIdle("Ready. Settings are saved when the game starts.");
        if (!IsPs5 && !File.Exists(runner)) Banner(Yellow, "blu.exe not found: Play asks where it is.");

        timer.Tick += delegate { Tick(); };
        timer.Start();
        Tick();
        Window.Closing += (sender, e) => {
            SaveSettings();
            if (Running()) {
                e.Cancel = true;
                Banner(Yellow, "Use Stop before closing, or minimize the launcher to keep playing.");
            } else ReleaseGameSlot();
        };
    }

    static ComboBox Fill(ComboBox c, params string[] items)
    {
        foreach (var i in items) c.Items.Add(i);
        c.SelectedIndex = 0;
        return c;
    }

    static string V(ComboBox c) { var item = c.SelectedItem as ComboBoxItem; return c.SelectedItem as string ?? (item == null ? "" : Convert.ToString(item.Content)); }
    static bool On(CheckBox c) { return c.IsChecked == true; }

    void ShowFgNote() { fgNote.Visibility = V(fgBox) != "off" ? Visibility.Visible : Visibility.Collapsed; }

    internal void Tab(int index) { F<RadioButton>(new[] { "TabActivity", "TabMods", "TabTools", "TabRuns" }[index]).IsChecked = true; }

    // The embedded game shares the page area with the tabs, so it shows on Activity only;
    // on Mods, Runs or Tools it is hidden (the game keeps running) and comes back on Activity.
    int shownPage;
    bool gameEmbedding, psQuarter;

    void ShowEmbed(bool on)
    {
        gameEmbedding = on;
        var border = Window == null ? null : Window.FindName("EmbeddedGameBorder") as FrameworkElement;
        if (border != null) border.Visibility = on && shownPage == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    void ShowPage(int index)
    {
        shownPage = index;
        for (int i = 0; i < pages.Length; i++) pages[i].Visibility = i == index ? Visibility.Visible : Visibility.Collapsed;
        ShowEmbed(gameEmbedding);
        if (ownedPane) ResizeEmbeddedWindow();
        if (index == 0 && embeddedWindow != IntPtr.Zero) Window.Dispatcher.BeginInvoke(new Action(ResizeEmbeddedWindow), System.Windows.Threading.DispatcherPriority.Loaded);
        if (index == 1) ListMods();
        if (index == 3) ListRuns();
    }

    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int attribute, ref int value, int size);

    // Windows 11 (22H2 and later): dark frame (20), rounded corners (33 = round), acrylic behind the window (38 = 3).
    // Where Windows has none of it, the window is the same dark tint without the blur.
    void Glass()
    {
        var h = new WindowInteropHelper(Window).Handle;
        var src = HwndSource.FromHwnd(h);
        if (src != null && src.CompositionTarget != null) src.CompositionTarget.BackgroundColor = Colors.Transparent;
        int dark = 1, round = 2, acrylic = 3;
        try
        {
            // Without the system menu style Windows draws no caption buttons of its own behind ours.
            SetWindowLongPtr(h, -16, new IntPtr(GetWindowLongPtr(h, -16).ToInt64() & ~0x80000L));
            DwmSetWindowAttribute(h, 20, ref dark, 4);
            DwmSetWindowAttribute(h, 33, ref round, 4);
            DwmSetWindowAttribute(h, 38, ref acrylic, 4);
        }
        catch { }
    }

    // ---------------------------------------------------------------- settings

    void SetRoot(string folder)
    {
        root = folder;
        runner = File.Exists(Path.Combine(root, "blu.exe")) ? Path.Combine(root, "blu.exe") : Path.Combine(root, @"target\release\blu.exe");
        rigScript = Path.Combine(root, @"scripts\play-rig.ps1");
    }

    // Asks where blu.exe is when it is not found; a build's target\release folder counts as its checkout.
    bool ChooseRuntime()
    {
        var d = new Microsoft.Win32.OpenFileDialog { Filter = "BLU runtime (blu.exe)|blu.exe", Title = "Where is blu.exe?" };
        if (d.ShowDialog(Window) != true) return false;
        bluRoot = RootOfRuntime(d.FileName);
        SetRoot(bluRoot);
        SaveSettings();
        ShowCommand();
        Say("blu.exe: " + runner, Green);
        return File.Exists(runner);
    }

    // Where blu.exe lives: BLU_ROOT, then blu.root in the settings, then a folder above the launcher holding .blu-root.
    static string FindRoot(string saved)
    {
        var env = Environment.GetEnvironmentVariable("BLU_ROOT");
        if (!string.IsNullOrEmpty(env)) return env;
        if (!string.IsNullOrEmpty(saved) && Directory.Exists(saved)) return saved;
        var d = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
        while (d != null && !File.Exists(Path.Combine(d.FullName, ".blu-root"))) d = d.Parent;
        return d != null ? d.FullName : AppDomain.CurrentDomain.BaseDirectory;
    }

    Dictionary<string, string> ReadKv()
    {
        var kv = new Dictionary<string, string>();
        if (File.Exists(settingsFile))
            foreach (var line in File.ReadAllLines(settingsFile))
            {
                int i = line.IndexOf('=');
                if (i > 0) kv[line.Substring(0, i)] = line.Substring(i + 1).Replace("\\n", "\r\n");
            }
        return kv;
    }

    void LoadSettings()
    {
        var kv = ReadKv();
        string v;
        // A long path shows its end (the file name), with the whole path on hover.
        gameBox.TextChanged += (s, e) => { gameBox.ToolTip = gameBox.Text; gameBox.ScrollToHorizontalOffset(double.MaxValue); };
        gameBox.Loaded += (s, e) => gameBox.ScrollToHorizontalOffset(double.MaxValue);
        gameBox.Text = kv.TryGetValue("game", out v) ? v : "";
        LoadEditionSettings(kv);
        if (kv.TryGetValue("discord", out v)) discordId = v.Trim();
        if (!kv.ContainsKey("res")) { PresetForPc(); return; }
        Pick(consoleBox, kv, "console"); Pick(resBox, kv, "res"); Pick(dlssBox, kv, "dlss"); Pick(fgBox, kv, "framegen");
        Pick(fgTypeBox, kv, "fgtype"); Pick(fpsBox, kv, "fps"); Pick(workersBox, kv, "workers");
        if (kv.TryGetValue("borderless", out v)) borderlessBox.IsChecked = v == "1";
        // Preload is never kept on between starts: it makes all 67,000 shaders again (about 10 minutes), while blu.exe
        // preloads by itself when its cache needs it (a new build, or a cleared cache).
        if (kv.TryGetValue("extra", out v)) extraBox.Text = v;
    }

    static void Pick(ComboBox c, Dictionary<string, string> kv, string key)
    {
        string v;
        if (kv.TryGetValue(key, out v) && c.Items.Contains(v)) c.SelectedItem = v;
    }

    void SaveSettings()
    {
        try
        {
            Directory.CreateDirectory(home);
            var settings = new List<string> {
                "game=" + gameBox.Text, "console=" + V(consoleBox), "res=" + V(resBox), "dlss=" + V(dlssBox),
                "framegen=" + V(fgBox), "fgtype=" + V(fgTypeBox), "fps=" + V(fpsBox), "workers=" + V(workersBox),
                "borderless=" + (On(borderlessBox) ? "1" : "0"), "preload=" + (On(preloadBox) ? "1" : "0"),
                "extra=" + extraBox.Text.Replace("\r\n", "\\n").Replace("\n", "\\n"), "discord=" + discordId, "blu.root=" + (bluRoot ?? "") };
            SaveEditionSettings(settings);
            // Keys this build does not know (from a newer or older launcher) are kept, not dropped.
            var known = new HashSet<string>(settings.Select(l => l.Substring(0, l.IndexOf('='))));
            foreach (var old in ReadKv())
                if (!known.Contains(old.Key) && !old.Key.StartsWith("library."))
                    settings.Add(old.Key + "=" + old.Value.Replace("\r\n", "\\n"));
            File.WriteAllLines(settingsFile, settings);
        }
        catch (Exception ex) { Say("settings not saved: " + ex.Message, Yellow); }
    }

    void PickGame()
    {
        var d = new Microsoft.Win32.OpenFileDialog { Filter = "Game (game_scarlett_master.exe)|*.exe", Title = "The game's game_scarlett_master.exe" };
        try { d.InitialDirectory = Path.GetDirectoryName(gameBox.Text); } catch { }
        if (d.ShowDialog(Window) == true) gameBox.Text = d.FileName;
    }

    // What suits this PC: DLSS on an NVIDIA card; the scene size follows the monitor; fewer pipeline workers while
    // Windows has less than the 32 GB of commit the game wants.
    void PresetForPc()
    {
        // With two NVIDIA cards (say an RTX and an older GTX), the newest RTX one is what blu.exe uses.
        string gpu = "";
        int gen = -1;
        try
        {
            using (var s = new ManagementObjectSearcher("SELECT Name FROM Win32_VideoController"))
                foreach (ManagementObject o in s.Get())
                {
                    var n = Convert.ToString(o["Name"]);
                    if (n.IndexOf("NVIDIA", StringComparison.OrdinalIgnoreCase) < 0) continue;
                    var m = Regex.Match(n, @"RTX\s*(\d+)0\d0");
                    int g = m.Success ? int.Parse(m.Groups[1].Value) : 0;
                    if (g > gen) { gen = g; gpu = n; }
                }
        }
        catch { }
        int h = WinForms.Screen.PrimaryScreen.Bounds.Height;
        consoleBox.SelectedItem = "Series X";
        resBox.SelectedItem = h >= 2160 ? "4k" : h >= 1440 ? "1440" : "1080to1440";
        dlssBox.SelectedItem = gpu.Length > 0 ? "quality" : "off";
        // Frame generation stays off: on this 12 GB RTX 4070 SUPER it pushed video memory past the budget and the GPU
        // hung (2026-12-01, the PC froze). It can be picked by hand where the card has the room.
        fgBox.SelectedItem = "off";
        fgTypeBox.SelectedItem = "auto";
        fpsBox.SelectedItem = "1000";
        workersBox.SelectedItem = CommitFreeGB() < 32 ? "4" : "auto";
        borderlessBox.IsChecked = true;
        Say(string.Format("This PC's best: {0}, monitor {1} lines, {2:N1} GB commit free.", gpu.Length > 0 ? gpu : "no NVIDIA card", h, CommitFreeGB()), Green);
    }

    // Smooth: the Series S profile and DLSS frame generation 2x, textures at 72% (see Args). Runs 2026-12-02: 28 to 37
    // frames rendered (56 to 74 shown) by place, 7.9 GB of the card's 11.2 GB budget, the fewest stutters of the presets;
    // the Series X profile stays near 31 (the title's own 30 fps load).
    void PresetSmooth()
    {
        PresetForPc();
        consoleBox.SelectedItem = "Series S";
        fgBox.SelectedItem = "2x";
        Say("Smooth: Series S profile with frame generation 2x (about 60 fps shown, fewest stutters, softer picture).", Green);
    }

    // Sharp + frame gen: the Series X profile and frame generation 2x with Reflex off (see Args): about 29 frames
    // rendered and 58 shown, 9.0 GB of the card's 11.2 GB budget (run x-fg2-noreflex, 2026-12-02).
    void PresetSharpFg()
    {
        PresetForPc();
        fgBox.SelectedItem = "2x";
        Say("Sharp + frame gen: Series X profile, frame generation 2x, Reflex off (about 58 fps shown, a little more input lag).", Green);
    }

    string Args()
    {
        var a = new StringBuilder("play \"" + gameBox.Text + "\"");
        if (V(consoleBox) == "Series S") a.Append(" --series-s");
        a.Append(" --res " + V(resBox) + " --dlss " + V(dlssBox) + " --fg-type " + V(fgTypeBox) + " --fps " + V(fpsBox));
        if (V(fgBox) != "off") a.Append(" --framegen " + V(fgBox).TrimEnd('x'));
        // Series X with frame generation: Reflex off. Its pacing left the card about 12 ms a frame idle there
        // (runs x-fg2*, 2026-12-02: 46 fps shown with it, 58 without); on Series S it gained nothing.
        if (V(consoleBox) == "Series X" && V(fgBox) != "off") a.Append(" --set BLU_FG_REFLEX=0");
        // Frame generation on: no slot eviction. Series X, runs sb-sharp-fg-noevict-* against sb-sharp-fg-* (2026-12-02):
        // 36-42 stutters in 4 min against 47-50, same fps; video memory levels off near 10.0 GB of the 11.2 GB budget
        // (noevict-long, 15 min). Series S at 72%, smooth-noevict-* against smooth-room72-*: 8-22 against 17-24, 8.3 GB.
        if (V(fgBox) != "off") a.Append(" --set BLU_SLOT_EVICT=0");
        // Series S with frame generation: textures get 72% of the card's room, not 80%. Runs smooth-room72-* against
        // sb-smooth-* (2026-12-02): about 30 frames rendered against 28, 7.9 GB at most against 8.5, stutters alike.
        if (V(consoleBox) == "Series S" && V(fgBox) != "off") a.Append(" --set BLU_TEXTURE_ROOM_PERCENT=72");
        // Four 15-minute release runs on the repaired queue (a6ddb74b) had no device loss, including Sharp + FG 2x.
        // Keep the measured Series S + frame-generation preset's 4 MiB upload queue enabled.
        if (V(consoleBox) == "Series S" && V(fgBox) != "off") a.Append(" --set BLU_UPLOAD_QUEUE=4");
        if (V(workersBox) != "auto") a.Append(" --set BLU_PIPELINE_WORKERS=" + V(workersBox));
        foreach (var line in extraBox.Text.Split('\n'))
        {
            var t = line.Trim();
            if (t.Length > 0 && t.Contains("=")) a.Append(" --set " + (t.Contains(" ") ? "\"" + t + "\"" : t));
        }
        if (On(preloadBox)) a.Append(" --preload");
        return a.ToString();
    }

    void ShowCommand() { commandBox.Text = "\"" + XboxRunner + "\" " + Args(); }

    // ---------------------------------------------------------------- play / stop

    internal void Play()
    {
        if (Running()) { Say("The game is already running.", Yellow); return; }
        if (!IsPs5 && !File.Exists(runner) && !ChooseRuntime()) { Banner(Red, "blu.exe not found: " + runner); return; }
        if (!File.Exists(GamePath)) { Banner(Red, "Game executable missing: " + GamePath); return; }
        if (!IsPs5 && IsPsExecutable(GamePath)) { Banner(Yellow, "Choose the PS5 edition to play this executable."); return; }
        ProcessStartInfo psi;
        try { psi = LaunchSettings(); }
        catch (Exception ex) { Banner(Red, ex.Message); return; }
        if (!TakeGameSlot()) return;
        // Xbox: blu keeps the game's window off the screen until it is embedded here, so it is never
        // seen loading outside the launcher (Detach still brings it out).
        if (!IsPs5) psi.EnvironmentVariables["BLU_WINDOW_START_HIDDEN"] = "1";
        runPs5 = IsPs5;
        fpsValue.ToolTip = null;
        psQuarter = false;
        F<Button>("PsZoomButton").Content = "Fit quarter image";
        F<Button>("PsZoomButton").Visibility = runPs5 ? Visibility.Visible : Visibility.Collapsed;
        viseRun = !runPs5 && psi.FileName == Path.Combine(ViseDir, "blu.exe");
        SaveSettings();
        logBox.Document.Blocks.Clear(); said.Clear(); fpsRecent.Clear(); Banner(null, null);
        logPath = null; logPos = 0; gamePid = 0; framesAt = null; windowAt = null; cardOverSince = null; cardWarned = false; window = IntPtr.Zero; madeBorderless = false;
        embeddedOptOut = false;
        DetachEmbeddedWindow();
        shadersAtStart = IsPs5 ? -1 : CountShaders();
        startedAt = DateTime.Now;
        stopAsked = false;
        foreach (var v in new[] { fpsValue, vramValue, memValue, shaderValue, timeValue }) { v.Text = "-"; v.Foreground = Fore; }
        Tab(0);
        // The world needs about 24 GB of commit room while it loads; with less, blu.exe holds back shader compiles and
        // the game sits on a black screen at 0 fps (2026-12-01: 0.8 GB left with Rocket League open, page file 27 GB).
        double room = CommitFreeGB();
        if (!IsPs5 && room < 26)
        {
            var big = Process.GetProcesses().Where(p => { try { return p.ProcessName != "blu" && p.ProcessName != "BLU Launcher" && p.PrivateMemorySize64 > 1L << 30; } catch { return false; } })
                .OrderByDescending(p => p.PrivateMemorySize64).Take(3).Select(p => string.Format("{0} {1:N1} GB", p.ProcessName, p.PrivateMemorySize64 / 1073741824.0));
            Banner(Yellow, string.Format("Only {0:N0} GB of memory room (the world needs about 24): close {1}, or restart Windows if the page file was raised.", room, string.Join(", ", big.DefaultIfEmpty("other programs"))));
        }
        try
        {
            // blu.exe writes its log to stderr (and some lines to stdout), not to a file: both go to this run's log in
            // the logs folder, which the live view tails and "Last run" reads.
            Directory.CreateDirectory(EditionLogs);
            var path = Path.Combine(EditionLogs, (IsPs5 ? "anyps5-" : "blu-nvidia-play-") + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".log");
            var w = new StreamWriter(new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete), new UTF8Encoding(false)) { AutoFlush = true };
            var process = new Process { StartInfo = psi };
            DataReceivedEventHandler write = (s, e) => { if (e.Data != null) lock (w) w.WriteLine(e.Data); };
            process.OutputDataReceived += write; process.ErrorDataReceived += write;
            try { process.Start(); } catch { w.Dispose(); process.Dispose(); throw; }
            started = process;
            // Close the writer only after the asynchronous readers have drained.
            System.Threading.ThreadPool.QueueUserWorkItem(delegate {
                try { process.WaitForExit(); } finally { lock (w) w.Dispose(); }
            });
            // stdin is closed: with the hidden console as its stdin, blu.exe waited forever at its "Download them now?"
            // question (DLSS files missing); without a terminal it skips the question and says so in the log.
            started.StandardInput.Close();
            started.BeginOutputReadLine(); started.BeginErrorReadLine();
            logPath = path; gamePid = started.Id;
            if (!IsPs5 && psi.FileName == Path.Combine(ViseDir, "blu.exe"))
                Say("VISE runner selected. Runtime log: " + Path.Combine(ViseDir, "vise.log"), Dim);
            Say("Started: " + psi.FileName + " " + psi.Arguments, Blue);
            if (runPs5)
            {
                // What AnyPS5 was started with, for the live view; the log itself holds only AnyPS5's own output.
                Say("AnyPS5 pid " + gamePid + ", working folder " + psi.WorkingDirectory, Dim);
                var env = psi.EnvironmentVariables.Keys.Cast<string>().Where(k => k.StartsWith("ANYPS5_") || k.StartsWith("APS5_"))
                    .OrderBy(k => k).Select(k => k + "=" + psi.EnvironmentVariables[k]).ToList();
                Say(env.Count == 0 ? "AnyPS5 options: defaults" : "AnyPS5 options: " + string.Join("  ", env), Dim);
            }
            Say("Log: " + logPath, Dim);
            stateValue.Text = "Starting"; stateValue.Foreground = Yellow;
            Tick();
        }
        catch (Exception ex) { if (!Running()) ReleaseGameSlot(); Banner(Red, "Launch failed: " + ex.Message); }
    }

    void Stop()
    {
        embeddedOptOut = true;
        DetachEmbeddedWindow();
        var ids = new List<int>();
        if (started != null) { try { if (!started.HasExited) ids.Add(started.Id); } catch { } }
        if (gamePid != 0 && !ids.Contains(gamePid) && Running()) ids.Add(gamePid);
        foreach (var id in ids)
            try { Process.Start(new ProcessStartInfo("taskkill.exe", "/PID " + id + " /T /F") { CreateNoWindow = true, UseShellExecute = false }).WaitForExit(5000); } catch { }
        stopAsked = true;
        Say("Stopped.", Yellow);
    }

    bool Running()
    {
        if (started != null) { try { if (!started.HasExited) return true; } catch { } }
        return started != null && gamePid != started.Id && gamePid != 0 && Alive(gamePid);
    }

    static bool Alive(int pid)
    {
        try { return !Process.GetProcessById(pid).HasExited; } catch { return false; }
    }

    // ---------------------------------------------------------------- the live view

    void Tick()
    {
        tick++;
        double free = CommitFreeGB();
        commitValue.Text = string.Format("{0:N1} GB", free);
        commitValue.Foreground = free < 8 ? Red : free < 16 ? Yellow : Fore;
        bool live = Running();
        playButton.IsEnabled = !live; playButton.Content = live ? "PLAYING" : "PLAY";
        stopButton.IsEnabled = live;
        editionBox.IsEnabled = !live;
        F<Button>("AddGameButton").IsEnabled = !live;
        F<Button>("RemoveGameButton").IsEnabled = !live && editionBox.SelectedIndex > 1;
        F<FrameworkElement>("PsSettings").IsEnabled = !live;
        if (!live) ReleaseGameSlot();
        if (started == null) return;

        if (logPath == null) FindLog();
        if (logPath != null) Tail();

        var t = DateTime.Now - startedAt;
        if (live || gamePid != 0) timeValue.Text = string.Format("{0}:{1:00}", (int)t.TotalMinutes, t.Seconds);
        if (gamePid != 0 && Alive(gamePid))
        {
            try { memValue.Text = string.Format("{0:N1} GB", Process.GetProcessById(gamePid).PrivateMemorySize64 / 1073741824.0); } catch { }
            TryEmbedWindow();
            if (!runPs5 && !ownedPane && On(borderlessBox)) MaybeBorderless();
        }
        else if (embeddedWindow != IntPtr.Zero) { DetachEmbeddedWindow(); embeddedOptOut = false; }
        if (tick % 10 == 0 && shadersAtStart >= 0 && live) shaderValue.Text = (CountShaders() - shadersAtStart).ToString("N0");

        if (live)
        {
            if (runPs5) {
                var title = new StringBuilder(256);
                if (embeddedWindow != IntPtr.Zero) GetWindowText(embeddedWindow, title, title.Capacity);
                var frames = Regex.Match(title.ToString(), @"\bFPS:\s*(\d+(?:[.,]\d+)?)");
                fpsValue.Text = frames.Success ? frames.Groups[1].Value : "-";
                fpsValue.ToolTip = "AnyPS5 presentation rate. Includes loading screens.";
                stateValue.Text = embeddedWindow == IntPtr.Zero && !embeddedOptOut ? "Starting" : "AnyPS5 running";
                stateValue.Foreground = Green;
            }
            else if (framesAt == null) { stateValue.Text = gamePid != 0 ? "Loading" : "Starting"; stateValue.Foreground = Yellow; }
            else { stateValue.Text = "Running"; stateValue.Foreground = Green; }
        }
        else if (stateValue.Text != "Ended")
        {
            int code = 0;
            try { code = started.ExitCode; } catch { }
            stateValue.Text = "Ended"; stateValue.Foreground = code == 0 ? Dim : Red;
            if (logPath != null) Tail();
            gamePid = 0;
            if (runPs5)
                Say(string.Format("AnyPS5 ended after {0:N0} s{1}. \"Open last AnyPS5 log\" in Tools shows the whole log.",
                    (DateTime.Now - startedAt).TotalSeconds, code != 0 ? string.Format(" with code {0:X8}", code) : ""), code == 0 ? Dim : Red);
            else
                Say("blu.exe ended" + (code != 0 ? string.Format(" with code {0:X8}", code) : "") + ". \"Sum up the last run\" in Tools reads the log.", code == 0 ? Dim : Red);
            if (code != 0 && !stopAsked) Explain(code);
            RecordRun(code);
        }
    }

    bool stopAsked;

    // What a Windows exit code means, for the codes a game run ends with most.
    static string ExitMeaning(int code)
    {
        switch ((uint)code)
        {
            case 0xC0000135: return "a DLL it needs is missing";
            case 0xC0000139: return "a DLL it loaded is missing a function (wrong version)";
            case 0xC0000142: return "a DLL failed to start";
            case 0xC0000005: return "it crashed (access violation)";
            case 0xC000001D: return "it crashed (an instruction this CPU does not have)";
            case 0xC00000FD: return "it crashed (stack overflow)";
            case 0xC0000374: return "it crashed (heap corruption)";
            case 0xC0000409: return "it stopped itself (fail-fast)";
            case 0x80000003: return "it hit a breakpoint (often an unimplemented console function)";
            case 0xC0000017: case 0xC000012D: return "Windows ran out of memory (commit)";
            default: return null;
        }
    }

    // After a failed run: say what the code means, and for AnyPS5 name a module that would not load.
    void Explain(int code)
    {
        string meaning = ExitMeaning(code), module = null;
        if (runPs5 && logPath != null)
            try
            {
                foreach (var line in ReadTail(logPath, 1 << 20))
                    if (line.StartsWith("Failed to load module: ")) module = line.Substring(23).Trim();
            }
            catch { }
        if (module != null)
            Banner(Red, "AnyPS5 could not load " + Path.GetFileName(module) + ". The libs folder beside the game does not match this game exe: use the exe built with those libs.");
        else if (meaning != null)
            Banner(Red, string.Format("The game ended with {0:X8}: {1}.", code, meaning));
    }

    // The play log of this run: the newest blu-*-play-*-<pid>.log written since the start; <pid> is the game process.
    void FindLog()
    {
        if (!Directory.Exists(logsDir)) return;
        var f = new DirectoryInfo(logsDir).GetFiles("*-play-*-*.log")
            .Where(x => x.CreationTime >= startedAt.AddSeconds(-5)).OrderByDescending(x => x.CreationTime).FirstOrDefault();
        if (f == null) return;
        logPath = f.FullName; logPos = 0;
        var m = Regex.Match(f.Name, @"-(\d+)\.log$");
        if (m.Success) gamePid = int.Parse(m.Groups[1].Value);
        Say("Log: " + logPath, Dim);
    }

    void Tail()
    {
        try
        {
            using (var fs = new FileStream(logPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                if (fs.Length <= logPos) return;
                fs.Seek(logPos, SeekOrigin.Begin);
                var buf = new byte[Math.Min(fs.Length - logPos, 4 << 20)];
                int n = fs.Read(buf, 0, buf.Length);
                var text = Encoding.UTF8.GetString(buf, 0, n);
                int cut = text.LastIndexOf('\n');
                if (cut < 0) return;
                logPos += Encoding.UTF8.GetByteCount(text.Substring(0, cut + 1));
                foreach (var line in text.Substring(0, cut).Split('\n')) Line(line.TrimEnd('\r'));
            }
        }
        catch { }
    }

    static readonly Regex FrameTimes = new Regex(@"frame times: (\d+) frames, median ([\d.]+) ms");
    static readonly Regex CardMemory = new Regex(@"memory now: .*?the card's own (\d+) MB in use of a budget of (\d+) MB");
    DateTime? cardOverSince;
    bool cardWarned;

    // The card's own memory past its budget, kept up: on 2026-12-01 it ran 12.1 GB of a 11.1 GB budget for 12 minutes,
    // then the GPU hung, the driver could not reset it and Windows froze (power button). Warned after 1 minute over;
    // the game is stopped after 4, before it takes the PC down with it.
    void WatchCardMemory(string line)
    {
        var m = CardMemory.Match(line);
        if (!m.Success) return;
        int used = int.Parse(m.Groups[1].Value), budget = int.Parse(m.Groups[2].Value);
        vramValue.Text = string.Format("{0:N1} GB", used / 1024.0);
        vramValue.Foreground = used > budget ? Red : used > budget * 0.9 ? Yellow : Fore;
        vramCard.ToolTip = string.Format("{0:N1} GB of the {1:N1} GB Windows lets the game have. Over it, for long, hangs the GPU.", used / 1024.0, budget / 1024.0);
        if (used <= budget + 256) { cardOverSince = null; cardWarned = false; return; }
        if (cardOverSince == null) cardOverSince = DateTime.Now;
        double over = (DateTime.Now - cardOverSince.Value).TotalMinutes;
        if (over >= 1 && !cardWarned)
        {
            cardWarned = true;
            Banner(Yellow, string.Format("Video memory full ({0:N1} of {1:N1} GB). Frame gen off or DLSS performance fits; the game stops itself in 3 minutes if it stays full.", used / 1024.0, budget / 1024.0));
        }
        if (over >= 4)
        {
            cardOverSince = null;
            Stop();
            Banner(Red, "Stopped the game: video memory stayed full 4 minutes, which froze the PC before. Turn frame gen off (or DLSS performance) and play again.");
        }
    }

    void Line(string line)
    {
        if (runPs5) {
            if (line.Contains("[shader-disk-cache]")) {
                var counts = Regex.Match(line, @"([0-9]+) hits, ([0-9]+) misses");
                if (counts.Success) shaderValue.Text = counts.Groups[1].Value + " hits";
            }
            bool fatal = line.Contains("FATAL") || line.Contains("what():") || line.Contains("unhandled exception");
            if (fatal || said.Add(line.Length > 60 ? line.Substring(0, 60) : line))
                Say(line.Length > 400 ? line.Substring(0, 400) : line, fatal ? Red : Fore);
            return;
        }
        WatchCardMemory(line);
        var m = FrameTimes.Match(line);
        if (m.Success)
        {
            double ms;
            if (double.TryParse(m.Groups[2].Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out ms) && ms > 0)
            {
                if (framesAt == null) framesAt = DateTime.Now;
                fpsRecent.Add(1000.0 / ms);
                if (fpsRecent.Count > 10) fpsRecent.RemoveAt(0);
                double fps = fpsRecent.Average();
                fpsValue.Text = fps.ToString("N0"); fpsValue.Foreground = fps >= 50 ? Green : fps >= 28 ? Yellow : Red;
            }
        }
        if (line.StartsWith("No NVIDIA files"))
            Banner(Yellow, "No DLSS or frame gen: NVIDIA's files are missing. Get-NVIDIA-DLSS.cmd fetches them (70 MB, once).");
        if (line.Contains("reads past the end of this file"))
        {
            var p = Regex.Match(line, @"path=(.+?\.\w+)\s");
            Banner(Red, "Incomplete game file: " + (p.Success ? p.Groups[1].Value : "see the log") + ". Re-extract the game's data.");
        }
        else if (line.Contains("0x8007000E") || line.Contains("E_OUTOFMEMORY")) Banner(Yellow, "Out of memory: close other programs; a bigger page file helps (Check this PC says how).");

        bool error = Regex.IsMatch(line, @"^\S+\s+ERROR\s"), warn = Regex.IsMatch(line, @"^\S+\s+WARN\s");
        // The log is long: only errors, warnings, frame times and the first sight of a kind of line are shown.
        string kind = Regex.Replace(line.Length > 40 ? line.Substring(Math.Min(line.Length, 28)) : line, @"[\d.]+", "#");
        if (kind.Length > 60) kind = kind.Substring(0, 60);
        if (!(error || warn || m.Success) && !said.Add(kind)) return;
        Say(line.Length > 400 ? line.Substring(0, 400) + " ..." : line, error ? Red : warn ? Yellow : m.Success ? Green : Fore);
    }

    void Say(string text, Brush color)
    {
        var blocks = logBox.Document.Blocks;
        if (blocks.Count > 3000) for (int i = 0; i < 500; i++) blocks.Remove(blocks.FirstBlock);
        blocks.Add(new Paragraph(new Run(text) { Foreground = color }) { Margin = new Thickness(0) });
        logBox.ScrollToEnd();
    }

    void Banner(Brush color, string text)
    {
        if (text == null) { banner.Visibility = Visibility.Collapsed; return; }
        banner.Background = color; bannerText.Text = text; banner.Visibility = Visibility.Visible;
        Say(text, color);
    }

    void SetIdle(string text) { stateValue.Text = "Idle"; stateValue.Foreground = Dim; Say(text, Dim); }

    // Not while the game starts: a style change seconds after its window appeared froze a start in its DirectStorage
    // set-up (2026-11-28). Only 15 s after frames show, and once the window has stayed the same for 3 s.
    void MaybeBorderless()
    {
        if (embeddedWindow != IntPtr.Zero || madeBorderless || framesAt == null) return;
        IntPtr h;
        try { h = Process.GetProcessById(gamePid).MainWindowHandle; } catch { return; }
        if (h == IntPtr.Zero) return;
        if (h != window) { window = h; windowAt = DateTime.Now; return; }
        if ((DateTime.Now - windowAt.Value).TotalSeconds < 3 || (DateTime.Now - framesAt.Value).TotalSeconds < 15) return;
        var r = WinForms.Screen.FromHandle(h).Bounds;
        SetWindowLongPtr(h, -16, new IntPtr(0x90000000L));   // WS_POPUP | WS_VISIBLE
        SetWindowPos(h, IntPtr.Zero, r.Left, r.Top, r.Width, r.Height, 0x0060);   // FRAMECHANGED | SHOWWINDOW
        madeBorderless = true;
        Say(string.Format("Game window made borderless full screen ({0}x{1}).", r.Width, r.Height), Green);
    }

    int CountShaders()
    {
        try { return Directory.Exists(shaderDir) ? Directory.EnumerateFiles(shaderDir, "*", SearchOption.AllDirectories).Count() : 0; }
        catch { return -1; }
    }

    // ---------------------------------------------------------------- tools

    void OpenFolder(string dir)
    {
        if (dir != null && Directory.Exists(dir)) Process.Start("explorer.exe", "\"" + dir + "\"");
        else Say("No folder yet: " + dir, Yellow);
    }

    void SetDiscord()
    {
        var id = discordBox.Text.Trim();
        // blu.exe itself shows the card while the game runs, however it was started; it reads this
        // setting at its start. Empty: BLU's own application; "off": no card.
        if (id.Length > 0 && id != "off" && !Regex.IsMatch(id, @"^\d{15,22}$")) { Say("A Discord Application ID is a long number (15 to 22 digits), or off.", Yellow); Tab(0); return; }
        discordId = id;
        SaveSettings();
        Say(id == "off" ? "Discord card off from the next start." : "Discord card on: it shows while the game runs (from the next start).", Green);
    }

    // ---------------------------------------------------------------- the rig checks, shown here

    void RunRig(string what)
    {
        if (!File.Exists(rigScript)) { Say("Not found: " + rigScript, Red); return; }
        var args = "-NoProfile -ExecutionPolicy Bypass -File \"" + rigScript + "\" " + what + " -Exe \"" + gameBox.Text + "\"";
        var psi = new ProcessStartInfo("powershell.exe", args) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true };
        Say("--- " + (what == "-Check" ? "Check this PC" : "The last run") + " ---", Blue);
        try
        {
            var p = Process.Start(psi);
            p.StandardInput.Close();
            p.OutputDataReceived += (s, e) => { if (e.Data != null) Window.Dispatcher.BeginInvoke((Action)(() => Say(e.Data, RigColor(e.Data)))); };
            p.ErrorDataReceived += (s, e) => { if (e.Data != null) Window.Dispatcher.BeginInvoke((Action)(() => Say(e.Data, Red))); };
            p.BeginOutputReadLine(); p.BeginErrorReadLine();
        }
        catch (Exception ex) { Say("Could not run the checks: " + ex.Message, Red); }
    }

    static Brush RigColor(string line)
    {
        if (line.Contains("[FIX ]")) return Red;
        if (line.Contains("[WARN]")) return Yellow;
        if (line.Contains("[OK  ]")) return Green;
        return Fore;
    }

    // ---------------------------------------------------------------- Windows

    [StructLayout(LayoutKind.Sequential)]
    class MemoryStatus
    {
        public uint Length = 64, Load;
        public ulong TotalPhys, AvailPhys, TotalPageFile, AvailPageFile, TotalVirtual, AvailVirtual, AvailExtended;
    }
    [DllImport("kernel32.dll")] static extern bool GlobalMemoryStatusEx([In, Out] MemoryStatus status);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)] static extern IntPtr SetWindowLongPtr(IntPtr h, int index, IntPtr value);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] static extern IntPtr GetWindowLongPtr(IntPtr h, int index);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll", SetLastError = true)] static extern IntPtr SetParent(IntPtr child, IntPtr parent);
    [DllImport("kernel32.dll")] static extern void SetLastError(uint error);
    [StructLayout(LayoutKind.Sequential)] struct WindowRect { public int Left, Top, Right, Bottom; }
    delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr parameter);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumWindowsProc callback, IntPtr parameter);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool IsWindow(IntPtr hwnd);
    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr hwnd, uint command);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hwnd, out WindowRect rect);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr hwnd, System.Text.StringBuilder name, int size);

    static string ClassOf(IntPtr hwnd)
    {
        var name = new System.Text.StringBuilder(64);
        GetClassName(hwnd, name, name.Capacity);
        return name.ToString();
    }

    // blu.exe draws the game into its own window (class "BLU"). The title's own window
    // (e.g. "Americas") can appear first and stays blank, so blu's window always wins.
    static IntPtr FindBluWindow(int pid)
    {
        IntPtr found = IntPtr.Zero;
        EnumWindows(delegate(IntPtr hwnd, IntPtr parameter) {
            uint ownerPid;
            GetWindowThreadProcessId(hwnd, out ownerPid);
            if (ownerPid == (uint)pid && IsWindowVisible(hwnd) && ClassOf(hwnd) == "BLU") { found = hwnd; return false; }
            return true;
        }, IntPtr.Zero);
        return found;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr hwnd, System.Text.StringBuilder text, int size);

    // The window blu.exe presents to: it puts "BLU-NVIDIA" (fps, frame time) in that window's
    // title once frames are shown, whether that is the title's own window or blu's "BLU" one.
    static IntPtr FindPresentingWindow(int pid)
    {
        IntPtr found = IntPtr.Zero;
        EnumWindows(delegate(IntPtr hwnd, IntPtr parameter) {
            uint ownerPid;
            GetWindowThreadProcessId(hwnd, out ownerPid);
            if (ownerPid != (uint)pid || !IsWindowVisible(hwnd)) return true;
            var text = new System.Text.StringBuilder(256);
            GetWindowText(hwnd, text, text.Capacity);
            if (text.ToString().Contains("BLU-NVIDIA")) { found = hwnd; return false; }
            return true;
        }, IntPtr.Zero);
        return found;
    }

    // Xbox runs: only the window blu presents to. Embedding the title's window before blu's
    // swap chain exists hides it from blu, which then opens a second window of its own.
    IntPtr FindVisibleGameWindow(int pid)
    {
        if (!IsPs5) return FindPresentingWindow(pid);
        IntPtr blu = FindBluWindow(pid);
        if (blu != IntPtr.Zero) return blu;
        IntPtr best = IntPtr.Zero;
        long bestArea = 0;
        IntPtr ownedFallback = IntPtr.Zero;
        long ownedFallbackArea = 0;
        EnumWindows(delegate(IntPtr hwnd, IntPtr parameter) {
            uint ownerPid;
            GetWindowThreadProcessId(hwnd, out ownerPid);
            if (ownerPid != (uint)pid || !IsWindowVisible(hwnd)) return true;
            if ((GetWindowLongPtr(hwnd, -16).ToInt64() & 0x40000000L) != 0) return true;
            WindowRect rect;
            if (!GetWindowRect(hwnd, out rect)) return true;
            long area = Math.Max(0, rect.Right - rect.Left) * (long)Math.Max(0, rect.Bottom - rect.Top);
            if (area == 0) return true;
            // Prefer ordinary top-level windows, but some Xbox-build windows are owned by a
            // hidden host window. Keep the largest owned window as a fallback for those builds.
            if (GetWindow(hwnd, 4) != IntPtr.Zero) {
                if (area > ownedFallbackArea) { ownedFallback = hwnd; ownedFallbackArea = area; }
            } else if (area > bestArea) { best = hwnd; bestArea = area; }
            return true;
        }, IntPtr.Zero);
        return best != IntPtr.Zero ? best : ownedFallback;
    }

    void TryEmbedWindow()
    {
        if (embeddedOptOut) return;
        // A splash window that closed: let go of it, so the game's real window is embedded next.
        if (embeddedWindow != IntPtr.Zero && !IsWindow(embeddedWindow)) { embeddedWindow = IntPtr.Zero; embeddedParent = IntPtr.Zero; ownedPane = false; }
        // The title's blank window was embedded before blu's appeared: give it back where it
        // was and embed blu's window instead.
        if (!ownedPane && embeddedWindow != IntPtr.Zero && gamePid != 0 && ClassOf(embeddedWindow) != "BLU" && FindBluWindow(gamePid) != IntPtr.Zero) {
            SetParent(embeddedWindow, embeddedParent);
            SetWindowLongPtr(embeddedWindow, -16, new IntPtr(embeddedStyle));
            SetWindowPos(embeddedWindow, IntPtr.Zero, embeddedRect.Left, embeddedRect.Top, embeddedRect.Right - embeddedRect.Left, embeddedRect.Bottom - embeddedRect.Top, 0x0014);
            embeddedWindow = IntPtr.Zero; embeddedParent = IntPtr.Zero;
        }
        if (embeddedWindow != IntPtr.Zero) { ResizeEmbeddedWindow(); return; }
        if (gamePid == 0) return;
        ShowEmbed(true);
        if (embeddedGameHost.HostHandle == IntPtr.Zero) return;
        IntPtr gameWindow = FindVisibleGameWindow(gamePid);
        if (gameWindow == IntPtr.Zero || gameWindow == new WindowInteropHelper(Window).Handle) return;
        long style = GetWindowLongPtr(gameWindow, -16).ToInt64();
        GetWindowRect(gameWindow, out embeddedRect);
        // VISE enumerates foreground top-level windows and excludes child and tool windows.
        // Keep the game owned by BLU and aligned to the host's physical screen rectangle.
        if (viseRun) {
            SetLastError(0);
            var priorOwner = SetWindowLongPtr(gameWindow, -8, new WindowInteropHelper(Window).Handle);
            if (priorOwner == IntPtr.Zero && Marshal.GetLastWin32Error() != 0) return;
            embeddedParent = priorOwner;
            embeddedStyle = style;
            paneExStyle = GetWindowLongPtr(gameWindow, -20).ToInt64();
            SetWindowLongPtr(gameWindow, -20, new IntPtr(paneExStyle & ~0x08240080L));
            SetWindowLongPtr(gameWindow, -16, new IntPtr((style & ~0x40CF0000L) | 0x80000000L));
            embeddedWindow = gameWindow;
            ownedPane = true;
            ResizeEmbeddedWindow();
            if (shownPage == 0 && Window.IsActive) SetForegroundWindow(gameWindow);
            return;
        }
        SetWindowLongPtr(gameWindow, -16, new IntPtr((style & ~0x80CF0000L) | 0x50000000L));
        SetLastError(0);
        IntPtr parent = SetParent(gameWindow, embeddedGameHost.HostHandle);
        if (parent == IntPtr.Zero && Marshal.GetLastWin32Error() != 0) {
            SetWindowLongPtr(gameWindow, -16, new IntPtr(style));
            return;
        }
        embeddedWindow = gameWindow;
        embeddedParent = parent;
        embeddedStyle = style;
        ShowEmbed(true);
        ResizeEmbeddedWindow();
        Say("Game window embedded in the launcher. Use Detach to pop it out.", Dim);
    }

    // The guest image occupies the upper-left quarter inside a letterboxed 16:9 buffer.
    // Double the child and offset its letterbox so the active image stays centered.
    static int[] PsQuarterRect(int w, int h)
    {
        int activeW = Math.Min(w, (int)Math.Round(h * 16.0 / 9));
        int activeH = Math.Min(h, (int)Math.Round(w * 9.0 / 16));
        return new[] { (activeW - w) / 2, (activeH - h) / 2, w * 2, h * 2 };
    }

    void ResizeEmbeddedWindow()
    {
        if (embeddedWindow == IntPtr.Zero || embeddedGameHost == null || embeddedGameHost.HostHandle == IntPtr.Zero) return;
        if (ownedPane) {
            WindowRect box;
            if (shownPage != 0 || Window.WindowState == WindowState.Minimized || !embeddedGameHost.IsVisible ||
                !GetWindowRect(embeddedGameHost.HostHandle, out box) || box.Right <= box.Left || box.Bottom <= box.Top) {
                SetWindowPos(embeddedWindow, IntPtr.Zero, 0, 0, 0, 0, 0x0097);
                return;
            }
            WindowRect current;
            if (IsWindowVisible(embeddedWindow) && GetWindowRect(embeddedWindow, out current) &&
                current.Left == box.Left && current.Top == box.Top && current.Right == box.Right && current.Bottom == box.Bottom) return;
            SetWindowPos(embeddedWindow, IntPtr.Zero, box.Left, box.Top, box.Right-box.Left, box.Bottom-box.Top, 0x0074);
            return;
        }
        double scaleX = 1.0, scaleY = 1.0;
        var source = PresentationSource.FromVisual(embeddedGameHost);
        if (source != null && source.CompositionTarget != null) {
            scaleX = source.CompositionTarget.TransformToDevice.M11;
            scaleY = source.CompositionTarget.TransformToDevice.M22;
        }
        int width = Math.Max(1, (int)(embeddedGameHost.ActualWidth * scaleX));
        int height = Math.Max(1, (int)(embeddedGameHost.ActualHeight * scaleY));
        if (runPs5 && psQuarter) {
            var rect = PsQuarterRect(width, height);
            SetWindowPos(embeddedWindow, IntPtr.Zero, rect[0], rect[1], rect[2], rect[3], 0x0014);
        } else SetWindowPos(embeddedWindow, IntPtr.Zero, 0, 0, width, height, 0x0014);
    }

    void DetachEmbeddedWindow()
    {
        if (embeddedWindow != IntPtr.Zero) {
            if (ownedPane) {
                SetWindowLongPtr(embeddedWindow, -8, embeddedParent);
                SetWindowLongPtr(embeddedWindow, -20, new IntPtr(paneExStyle));
            } else SetParent(embeddedWindow, embeddedParent);
            SetWindowLongPtr(embeddedWindow, -16, new IntPtr(embeddedStyle));
            // A window blu started hidden has no taskbar button (tool window): give it one when popped out.
            long ex = GetWindowLongPtr(embeddedWindow, -20).ToInt64();
            SetWindowLongPtr(embeddedWindow, -20, new IntPtr((ex & ~0x80L) | 0x40000L));
            SetWindowPos(embeddedWindow, IntPtr.Zero, 80, 80, 1280, 720, 0x0060);
        }
        embeddedWindow = IntPtr.Zero;
        embeddedParent = IntPtr.Zero;
        ownedPane = false;
        ShowEmbed(false);
    }

    static double CommitFreeGB()
    {
        var s = new MemoryStatus();
        return GlobalMemoryStatusEx(s) ? s.AvailPageFile / 1073741824.0 : 0;
    }
}

sealed class EmbeddedGameHost : HwndHost
{
    IntPtr child;
    public IntPtr HostHandle { get { return child; } }

    protected override HandleRef BuildWindowCore(HandleRef parent)
    {
        // SS_BLACKRECT (4): black until the game window covers it, not a white dialog face.
        child = CreateWindowEx(0, "Static", "", 0x50000004, 0, 0, 1, 1, parent.Handle, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        if (child == IntPtr.Zero) throw new InvalidOperationException("Could not create the embedded game host window.");
        return new HandleRef(this, child);
    }

    protected override void DestroyWindowCore(HandleRef hwnd)
    {
        if (child != IntPtr.Zero) DestroyWindow(child);
        child = IntPtr.Zero;
    }

    [DllImport("user32.dll", EntryPoint = "CreateWindowExW", CharSet = CharSet.Unicode)] static extern IntPtr CreateWindowEx(uint exStyle, string className, string title, uint style, int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr parameter);
    [DllImport("user32.dll")] static extern bool DestroyWindow(IntPtr hwnd);
}

