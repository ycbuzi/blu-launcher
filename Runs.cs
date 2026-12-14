// The Runs tab: one line per finished run (logs\runs.csv, written when a game ends) and a viewer for every log the
// launcher keeps, with an errors-only view and a crash summary to paste into a bug report. Also the setup window
// that asks, on the first start, where blu.exe and the games are.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

partial class BluLauncher
{
    sealed class LogEntry
    {
        public string Path;
        public override string ToString()
        {
            var f = new FileInfo(Path);
            return f.LastWriteTime.ToString("MM-dd HH:mm") + (Path.Contains(@"\AnyPS5\") ? "  PS5  " : "  Xbox ") + (f.Length / 1024.0).ToString("N0", CultureInfo.InvariantCulture) + " KB";
        }
    }

    const string RunsHeader = "time,game,edition,seconds,exit,avg_fps,min_fps,peak_vram_gb,errors,warnings,log";
    static readonly Regex ErrorLine = new Regex(@"(^\S+\s+(ERROR|WARN)\s)|FATAL|panicked|what\(\):|unhandled exception|Unhandled exception|abort|^Failed to load module|^GetLastError", RegexOptions.Compiled);
    string RunsCsv { get { return Path.Combine(logsDir, "runs.csv"); } }
    TextBox runsTable, logView;
    ListBox logList;
    ComboBox logFilter;

    void InitRuns()
    {
        runsTable = F<TextBox>("RunsTable");
        logView = F<TextBox>("LogView");
        logList = F<ListBox>("LogList");
        logFilter = Fill(F<ComboBox>("LogFilter"), "Whole log", "Errors and warnings", "Crash summary");
        logFilter.SelectionChanged += delegate { ShowLog(); };
        logList.SelectionChanged += delegate { ShowLog(); };
        On("RefreshRunsButton", ListRuns);
        On("LogOpenButton", () => { var e = logList.SelectedItem as LogEntry; if (e != null) Process.Start("notepad.exe", "\"" + e.Path + "\""); });
        On("LogCopyButton", () => {
            var e = logList.SelectedItem as LogEntry;
            if (e == null) { Say("Pick a log first.", Yellow); return; }
            try { Clipboard.SetText(CrashSummary(e.Path)); Say("Crash summary of " + System.IO.Path.GetFileName(e.Path) + " copied.", Green); }
            catch (Exception ex) { Say("Not copied: " + ex.Message, Yellow); }
        });
        On("SetupButton", Setup);
        if (!File.Exists(settingsFile)) Window.ContentRendered += delegate { Setup(); };
    }

    // ---------------------------------------------------------------- runs

    static string Csv(string s) { return (s ?? "").Replace(",", " ").Replace("\r", " ").Replace("\n", " "); }

    // Called once when a game ends: what the run's log says, as one line of runs.csv and one line in the live view.
    void RecordRun(int code)
    {
        if (logPath == null || !File.Exists(logPath)) return;
        var fps = new List<double>();
        int peakVram = 0, errors = 0, warnings = 0;
        try
        {
            using (var r = new StreamReader(new FileStream(logPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)))
                for (string line; (line = r.ReadLine()) != null; )
                {
                    var m = FrameTimes.Match(line);
                    double ms;
                    if (m.Success && double.TryParse(m.Groups[2].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out ms) && ms > 0) fps.Add(1000.0 / ms);
                    var c = CardMemory.Match(line);
                    if (c.Success) peakVram = Math.Max(peakVram, int.Parse(c.Groups[1].Value));
                    if (Regex.IsMatch(line, @"^\S+\s+WARN\s")) warnings++;
                    else if (ErrorLine.IsMatch(line)) errors++;
                }
        }
        catch (Exception ex) { Say("Run not summed up: " + ex.Message, Yellow); return; }
        var game = editionBox.SelectedItem as LibraryGame;
        double seconds = (DateTime.Now - startedAt).TotalSeconds;
        string avg = fps.Count > 0 ? fps.Average().ToString("0.0", CultureInfo.InvariantCulture) : "";
        string min = fps.Count > 0 ? fps.Min().ToString("0.0", CultureInfo.InvariantCulture) : "";
        string vram = peakVram > 0 ? (peakVram / 1024.0).ToString("0.0", CultureInfo.InvariantCulture) : "";
        try
        {
            bool fresh = !File.Exists(RunsCsv);
            File.AppendAllLines(RunsCsv, (fresh ? new[] { RunsHeader } : new string[0]).Concat(new[] { string.Join(",", new[] {
                startedAt.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture), Csv(game != null ? game.Name : ""), runPs5 ? "ps5" : "xbox",
                seconds.ToString("0", CultureInfo.InvariantCulture), code.ToString("X8"), avg, min, vram, errors.ToString(), warnings.ToString(), Csv(System.IO.Path.GetFileName(logPath)) }) }));
        }
        catch (Exception ex) { Say("runs.csv not written: " + ex.Message, Yellow); }
        Say(string.Format(CultureInfo.InvariantCulture, "Run: {0}:{1:00}{2}{3}, {4} error lines, {5} warnings. The Runs tab has the history and the log.",
            (int)(seconds / 60), (int)seconds % 60, fps.Count > 0 ? ", " + avg + " fps average (lowest " + min + ")" : "",
            vram.Length > 0 ? ", video memory peak " + vram + " GB" : "", errors, warnings), errors > 0 || code != 0 ? Yellow : Dim);
    }

    void ListRuns()
    {
        var rows = new List<string> { string.Format("{0,-17} {1,-18} {2,-5} {3,7} {4,-9} {5,6} {6,6} {7,6} {8,6} {9,6}", "started", "game", "kind", "time", "exit", "fps", "lowest", "VRAM", "errors", "warns") };
        try
        {
            if (File.Exists(RunsCsv))
                foreach (var line in File.ReadAllLines(RunsCsv).Skip(1).Reverse().Take(50))
                {
                    var c = line.Split(',');
                    if (c.Length < 11) continue;
                    int s; int.TryParse(c[3], out s);
                    rows.Add(string.Format("{0,-17} {1,-18} {2,-5} {3,7} {4,-9} {5,6} {6,6} {7,6} {8,6} {9,6}", c[0].Length > 16 ? c[0].Substring(0, 16) : c[0],
                        c[1].Length > 18 ? c[1].Substring(0, 18) : c[1], c[2], (s / 60) + ":" + (s % 60).ToString("00"), c[4] == "00000000" ? "ok" : c[4], c[5], c[6], c[7], c[8], c[9]));
                }
        }
        catch (Exception ex) { rows.Add("runs.csv not read: " + ex.Message); }
        if (rows.Count == 1) rows.Add("No runs yet: a line appears here each time a game ends.");
        runsTable.Text = string.Join("\r\n", rows);

        var keep = logList.SelectedItem as LogEntry;
        logList.Items.Clear();
        var files = new List<FileInfo>();
        foreach (var dir in new[] { logsDir, System.IO.Path.Combine(logsDir, "AnyPS5") })
            if (Directory.Exists(dir)) files.AddRange(new DirectoryInfo(dir).GetFiles("*.log"));
        foreach (var f in files.OrderByDescending(f => f.LastWriteTimeUtc).Take(200))
        {
            var e = new LogEntry { Path = f.FullName };
            logList.Items.Add(e);
            if (keep != null && keep.Path == e.Path) logList.SelectedItem = e;
        }
        if (logList.SelectedItem == null && logList.Items.Count > 0) logList.SelectedIndex = 0;
    }

    static List<string> ReadTail(string path, int maxBytes)
    {
        using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        {
            long from = Math.Max(0, fs.Length - maxBytes);
            fs.Seek(from, SeekOrigin.Begin);
            var lines = new StreamReader(fs, Encoding.UTF8).ReadToEnd().Split('\n').Select(l => l.TrimEnd('\r')).ToList();
            if (from > 0 && lines.Count > 0) { lines[0] = "... (the start of this log is left out: open it in Notepad for all of it)"; }
            return lines;
        }
    }

    void ShowLog()
    {
        var e = logList.SelectedItem as LogEntry;
        if (e == null) { logView.Text = ""; return; }
        try
        {
            if (logFilter.SelectedIndex == 2) logView.Text = CrashSummary(e.Path);
            else
            {
                var lines = ReadTail(e.Path, 2 << 20);
                if (logFilter.SelectedIndex == 1) lines = lines.Where(l => ErrorLine.IsMatch(l)).ToList();
                logView.Text = lines.Count == 0 ? "(nothing)" : string.Join("\r\n", lines);
            }
            logView.ScrollToEnd();
        }
        catch (Exception ex) { logView.Text = "Not read: " + ex.Message; }
    }

    // What a bug report needs: which run, how it ended, its last errors and its last lines.
    string CrashSummary(string path)
    {
        var name = System.IO.Path.GetFileName(path);
        var sb = new StringBuilder();
        sb.AppendLine("BLU Launcher crash summary: " + name);
        try
        {
            if (File.Exists(RunsCsv))
            {
                var row = File.ReadAllLines(RunsCsv).LastOrDefault(l => l.EndsWith("," + name));
                if (row != null)
                {
                    sb.AppendLine(RunsHeader).AppendLine(row);
                    var cells = row.Split(',');
                    uint code;
                    if (cells.Length > 4 && uint.TryParse(cells[4], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out code) && ExitMeaning((int)code) != null)
                        sb.AppendLine("Exit " + cells[4] + ": " + ExitMeaning((int)code) + ".");
                }
            }
            if (System.IO.Path.GetFileName(path).StartsWith("blu-nvidia-play-")) sb.AppendLine(ModsSummary(path));
            var lines = ReadTail(path, 8 << 20);
            var errs = lines.Where(l => ErrorLine.IsMatch(l)).ToList();
            sb.AppendLine().AppendLine(string.Format("Errors and warnings: {0} (the last {1}):", errs.Count, Math.Min(25, errs.Count)));
            foreach (var l in errs.Skip(Math.Max(0, errs.Count - 25))) sb.AppendLine(l);
            sb.AppendLine().AppendLine("The last lines:");
            foreach (var l in lines.Where(l => l.Length > 0).Reverse().Take(20).Reverse()) sb.AppendLine(l);
        }
        catch (Exception ex) { sb.AppendLine("Not read: " + ex.Message); }
        return sb.ToString();
    }

    // ---------------------------------------------------------------- setup

    static string RootOfRuntime(string exe)
    {
        var dir = new DirectoryInfo(System.IO.Path.GetDirectoryName(exe));
        if (dir.Name.Equals("release", StringComparison.OrdinalIgnoreCase) && dir.Parent != null && dir.Parent.Name.Equals("target", StringComparison.OrdinalIgnoreCase) && dir.Parent.Parent != null)
            dir = dir.Parent.Parent;
        return dir.FullName;
    }

    // Where blu.exe and the games are: asked on the first start (no settings yet) and from Tools > Setup.
    void Setup()
    {
        var win = new Window { Title = "BLU Launcher setup", Owner = Window, Width = 720, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, Background = B(0xFF161A22), Foreground = Fore, FontFamily = Window.FontFamily, FontSize = 13 };
        win.Resources.MergedDictionaries.Add(Window.Resources);
        var panel = new StackPanel { Margin = new Thickness(22, 18, 22, 18) };
        panel.Children.Add(new TextBlock { Text = "Where things are", FontSize = 20, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 6) });
        panel.Children.Add(new TextBlock { Text = "Point the launcher at the runtimes and games you have. Leave a line blank to skip it; Tools > Setup brings this back.", TextWrapping = TextWrapping.Wrap, Foreground = Dim, Margin = new Thickness(0, 0, 0, 12) });
        Func<string, string, string, Func<string, string>, TextBox> row = (label, value, filter, check) => {
            panel.Children.Add(new TextBlock { Text = label, Margin = new Thickness(0, 8, 0, 4) });
            var line = new DockPanel();
            var browse = new Button { Content = "Browse...", Style = (Style)Window.FindResource("Btn"), Margin = new Thickness(8, 0, 0, 0) };
            DockPanel.SetDock(browse, Dock.Right);
            var box = new TextBox { Text = value ?? "" };
            line.Children.Add(browse); line.Children.Add(box);
            var note = new TextBlock { FontSize = 12, Margin = new Thickness(2, 3, 0, 0) };
            Action update = () => { var msg = check(box.Text.Trim()); note.Text = msg ?? "found"; note.Foreground = msg == null ? Green : box.Text.Trim().Length == 0 ? Dim : Yellow; };
            box.TextChanged += delegate { update(); };
            browse.Click += delegate {
                var d = new Microsoft.Win32.OpenFileDialog { Filter = filter, Title = label };
                try { if (File.Exists(box.Text)) d.InitialDirectory = System.IO.Path.GetDirectoryName(box.Text); } catch { }
                if (d.ShowDialog(win) == true) box.Text = d.FileName;
            };
            panel.Children.Add(line); panel.Children.Add(note);
            update();
            return box;
        };
        var blu = row("blu.exe, the Xbox runtime", File.Exists(runner) ? runner : "", "BLU runtime (blu.exe)|blu.exe",
            p => p.Length == 0 ? "skipped: Xbox games need it" : File.Exists(p) && System.IO.Path.GetFileName(p).Equals("blu.exe", StringComparison.OrdinalIgnoreCase) ? null : "not blu.exe");
        var xbox = row("Xbox game executable", gameBox.Text, "Game executable|*.exe",
            p => p.Length == 0 ? "skipped" : !File.Exists(p) ? "not found" : IsPsExecutable(p) ? "this is a PS5 (AnyPS5) game: put it in the next line" : null);
        var ps5 = row("PS5 game executable (made by AnyPS5, beside app0 and libs)", library.Count > 1 ? library[1].Path : "", "AnyPS5 executable|*.exe",
            p => p.Length == 0 ? "skipped" : !File.Exists(p) ? "not found" : IsPsExecutable(p) ? null : "app0 and libs\\libkernel.prx are not beside it");
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) };
        var save = new Button { Content = "Save", Style = (Style)Window.FindResource("AccentBtn"), MinWidth = 110, Height = 36 };
        var skip = new Button { Content = "Not now", Style = (Style)Window.FindResource("Btn"), MinWidth = 90, Margin = new Thickness(0, 0, 8, 0) };
        skip.Click += delegate { win.DialogResult = false; };
        save.Click += delegate { win.DialogResult = true; };
        buttons.Children.Add(skip); buttons.Children.Add(save);
        panel.Children.Add(buttons);
        win.Content = panel;
        if (win.ShowDialog() != true) { SaveSettings(); return; }
        var b = blu.Text.Trim();
        if (File.Exists(b)) { bluRoot = RootOfRuntime(b); SetRoot(bluRoot); }
        if (xbox.Text.Trim().Length > 0) gameBox.Text = xbox.Text.Trim();
        if (library.Count > 1 && ps5.Text.Trim().Length > 0)
        {
            library[1].Path = ps5.Text.Trim();
            if (editionBox.SelectedIndex == 1) psGame.Text = library[1].Path;
        }
        SaveSettings();
        ShowCommand();
        Banner(null, null);
        Say("Setup saved. blu.exe: " + (File.Exists(runner) ? runner : "not set"), Green);
    }
}
