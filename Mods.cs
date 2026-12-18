// The Mods tab. Two kinds of mod, both read by blu.exe at each start:
// - DLL mods: mods\*.dll are loaded into the game process before the title runs (blu play.rs load_mods), which
//   prints "Mod <name> loaded (...)" or "Mod <name> did not load (Windows error N)" to the run's log. Each row here
//   shows what the newest Xbox run said about it. Off: renamed *.dll.off. Remove: to the Recycle Bin.
// - File mods: mods\files is laid out as the game's package; a file there replaces the game's file at the same
//   path (blu-hle files.rs). Off: the folder renamed files.off. Each file is marked "replaces" when the game's folder
//   has that path and "new" when it does not (the game reads a new file only if it asks for that name).
// Dropping .dll, .zip or folders on the tab installs them: DLLs into mods, everything else into mods\files.
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

partial class BluLauncher
{
    // PS5 file mods have a folder of their own, laid out like the game's app0 (AnyPS5 ANYPS5_MODS_FILES); DLL mods are
    // Xbox only.
    string ModsRoot { get { return IsPs5 ? Path.Combine(modsDir, "ps5") : modsDir; } }
    string FilesDir { get { return Path.Combine(ModsRoot, "files"); } }
    string FilesOffDir { get { return Path.Combine(ModsRoot, "files.off"); } }

    void ShowModsEdition()
    {
        F<FrameworkElement>("DllBox").Visibility = IsPs5 ? Visibility.Collapsed : Visibility.Visible;
        ((RowDefinition)Window.FindName("DllRow")).Height = IsPs5 ? new GridLength(0) : new GridLength(2, GridUnitType.Star);
        F<TextBlock>("DllTitle").Text = IsPs5 ? "PS5 mods" : "DLL mods";
        F<TextBlock>("DllSub").Text = IsPs5 ? "  file mods only (DLL mods are Xbox only)" : "  code mods, scripts";
        if (F<RadioButton>("TabMods").IsChecked == true) ListMods();
    }
    // Where new file mods go: the folder that is there, so file mods that are off stay off.
    string FilesTarget { get { return Directory.Exists(FilesOffDir) && !Directory.Exists(FilesDir) ? FilesOffDir : FilesDir; } }

    void ListMods()
    {
        ShowVise();
        listingMods = true;
        try
        {
            dllPanel.Children.Clear();
            DateTime runAt;
            var status = LastModStatus(out runAt);
            if (Directory.Exists(modsDir))
            {
                foreach (var f in Directory.GetFiles(modsDir, "*.dll").OrderBy(x => x)) AddDllRow(Path.GetFileName(f), true, status, runAt);
                foreach (var f in Directory.GetFiles(modsDir, "*.dll.off").OrderBy(x => x)) { var n = Path.GetFileName(f); AddDllRow(n.Substring(0, n.Length - 4), false, status, runAt); }
            }
            if (dllPanel.Children.Count == 0)
                dllPanel.Children.Add(new TextBlock { Text = "None yet. Add mod..., or drop .dll or .zip files on this tab.", Foreground = Dim, Margin = new Thickness(0, 6, 0, 6) });

            bool on = Directory.Exists(FilesDir), off = !on && Directory.Exists(FilesOffDir);
            filesOn.IsChecked = on || !off;
            var dir = on ? FilesDir : off ? FilesOffDir : null;
            string gameDir = GameDataDir();
            var lines = new List<string>();
            int replaces = 0, fresh = 0, read = 0;
            var used = FilesReadLastRun();
            if (dir != null)
            {
                var all = Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Take(1001).ToList();
                foreach (var f in all.Take(1000))
                {
                    var rel = f.Substring(dir.Length + 1);
                    long size = new FileInfo(f).Length;
                    string tag = "";
                    if (gameDir != null)
                    {
                        bool known = File.Exists(Path.Combine(gameDir, rel));
                        if (known) replaces++; else fresh++;
                        tag = known ? "  replaces" : "  new";
                    }
                    if (used != null && used.Contains(rel.Replace('/', '\\').ToLowerInvariant())) { tag += ", read in the last run"; read++; }
                    lines.Add(string.Format("{0,-60} {1,10}{2}", rel, size >= 1 << 20 ? (size / 1048576.0).ToString("N1") + " MB" : (size / 1024.0).ToString("N0") + " KB", tag));
                }
                if (all.Count > 1000) lines.Add("... and more");
            }
            if (lines.Count > 0 && gameDir != null)
                lines.Insert(0, string.Format("{0} {1} the game's own files, {2} new (the game reads a new file only if it asks for that name).{3}\r\n", replaces, replaces == 1 ? "replaces" : "replace", fresh,
                    used == null ? "" : string.Format(" The last run read {0} of them.", read)));
            fileList.Text = lines.Count > 0 ? string.Join("\r\n", lines) : "None yet. Drop a folder laid out like the game's folder, or a .zip, on this tab.";
        }
        catch (Exception ex) { Say("Mods not listed: " + ex.Message, Yellow); }
        finally { listingMods = false; ShowAllModsButton(); }
    }

    // The file mods the newest run of this edition read, as lower-case paths joined by \, from its log: blu-hle files.rs
    // ("loose-file mod used in place of the game's file file=KEY") or AnyPS5 libc ("loose-file mod: /app0/KEY comes
    // from ..."). Null when there is no run log, or the run had no file mods.
    HashSet<string> FilesReadLastRun()
    {
        try
        {
            var dir = EditionLogs;
            if (!Directory.Exists(dir)) return null;
            var f = new DirectoryInfo(dir).GetFiles(IsPs5 ? "anyps5-*.log" : "blu-nvidia-play-*.log").OrderByDescending(x => x.CreationTime).FirstOrDefault();
            if (f == null) return null;
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            bool listed = false;
            using (var st = new FileStream(f.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var r = new StreamReader(st))
            {
                string line; int n = 0;
                while ((line = r.ReadLine()) != null && n++ < 200000)
                {
                    if (line.Contains("loose-file mods")) listed = true;
                    var m = Regex.Match(line, @"loose-file mod used in place of the game's file\s+file=(.+?)\s*$");
                    if (!m.Success) m = Regex.Match(line, @"loose-file mod: /app0/(.+?) comes from ");
                    if (m.Success) used.Add(m.Groups[1].Value.Replace('/', '\\').ToLowerInvariant());
                }
            }
            return listed ? used : null;
        }
        catch { return null; }
    }

    // What the newest Xbox run's log says about each DLL mod, by file name without .dll; runAt: when that run started.
    Dictionary<string, string> LastModStatus(out DateTime runAt)
    {
        var status = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        runAt = DateTime.MinValue;
        try
        {
            if (!Directory.Exists(logsDir)) return status;
            var f = new DirectoryInfo(logsDir).GetFiles("blu-nvidia-play-*.log").OrderByDescending(x => x.CreationTime).FirstOrDefault();
            if (f == null) return status;
            runAt = f.CreationTime;
            string files;
            return ModsInLog(f.FullName, out files);
        }
        catch { }
        return status;
    }

    // The mod lines of one run's log, by DLL name without .dll: "loaded", or the Windows error number of a DLL that
    // did not load; files: blu-hle's loose-file mods line, or null. The mods load before the title's first line, so
    // the head of the log is enough.
    static Dictionary<string, string> ModsInLog(string path, out string files)
    {
        var status = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        files = null;
        using (var s = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        using (var r = new StreamReader(s))
        {
            string line; int n = 0;
            while ((line = r.ReadLine()) != null && n++ < 20000)
            {
                var m = Regex.Match(line, @"^Mod (.+) loaded \(");
                if (m.Success) { status[m.Groups[1].Value] = "loaded"; continue; }
                m = Regex.Match(line, @"^Mod (.+) did not load \(Windows error (\d+)\)");
                if (m.Success) { status[m.Groups[1].Value] = m.Groups[2].Value; continue; }
                // blu.exe's tracing form (blu-gpu streamline::load_mod), the one release builds write:
                // "mod NAME (blu\mods): loaded dll=..." or "mod NAME (blu\mods): did not load dll=... code=N".
                m = Regex.Match(line, @"\bmod (.+?) \(blu\\mods\): (loaded|did not load)\b(?:.*\bcode=(\d+))?");
                if (m.Success) { status[m.Groups[1].Value] = m.Groups[2].Value == "loaded" ? "loaded" : (m.Groups[3].Success ? m.Groups[3].Value : "0"); continue; }
                if (files == null && line.Contains("loose-file mods")) files = line.Trim();
            }
        }
        return status;
    }

    // One line per mod for the crash summary: what that run's log says.
    static string ModsSummary(string path)
    {
        string files;
        var mods = ModsInLog(path, out files);
        var parts = mods.OrderBy(k => k.Key).Select(k => k.Value == "loaded" ? k.Key + " loaded" : k.Key + " did not load (" + LoadErrorMeaning(k.Value) + ")").ToList();
        var m = files == null ? null : Regex.Match(files, @"files\s*=\s*(\d+)");
        if (m != null && m.Success) parts.Add("file mods: " + m.Groups[1].Value + " files");
        return parts.Count == 0 ? "Mods: none." : "Mods: " + string.Join("; ", parts) + ".";
    }

    // What a DLL is by its PE header, before any run: null for a 64-bit (x64) Windows DLL, else why it cannot load.
    static string DllProblem(string path)
    {
        try
        {
            using (var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (var r = new BinaryReader(f))
            {
                if (f.Length < 0x40 || r.ReadUInt16() != 0x5A4D) return "not a Windows DLL";
                f.Position = 0x3C; int pe = r.ReadInt32();
                if (pe <= 0 || pe > f.Length - 6) return "not a Windows DLL";
                f.Position = pe;
                if (r.ReadUInt32() != 0x00004550) return "not a Windows DLL";
                switch (r.ReadUInt16())
                {
                    case 0x8664: return null;
                    case 0x014C: return "a 32-bit DLL; the game is 64-bit";
                    case 0xAA64: return "an ARM64 DLL; the game is x64";
                    default: return "not an x64 Windows DLL";
                }
            }
        }
        catch (Exception ex) { return "not readable: " + ex.Message; }
    }

    static string LoadErrorMeaning(string code)
    {
        switch (code)
        {
            case "2": return "file not found";
            case "5": return "access denied";
            case "126": return "a DLL it needs is missing";
            case "193": return "not a 64-bit Windows DLL";
            case "1114": return "it failed while starting";
            default: return "Windows error " + code;
        }
    }

    void AddDllRow(string name, bool on, Dictionary<string, string> status, DateTime runAt)
    {
        var row = new DockPanel { Margin = new Thickness(0, 2, 0, 2), LastChildFill = true };
        var remove = new Button { Content = "Remove", Style = (Style)Window.FindResource("Btn"), Margin = new Thickness(8, 0, 0, 0), ToolTip = "Move this mod to the Recycle Bin" };
        DockPanel.SetDock(remove, Dock.Right);
        remove.Click += delegate { RemoveDll(name, on); };
        row.Children.Add(remove);

        string text; Brush brush;
        var file = Path.Combine(modsDir, on ? name : name + ".off");
        DateTime added = DateTime.MinValue;
        try { added = File.GetCreationTime(file); } catch { }
        string said;
        var problem = DllProblem(file);
        if (!on) { text = problem != null ? "off (" + problem + ")" : "off"; brush = Dim; }
        else if (problem != null) { text = "will not load: " + problem; brush = Red; }
        else if (runAt == DateTime.MinValue || added > runAt) { text = "not run yet"; brush = Dim; }
        else if (!status.TryGetValue(Path.GetFileNameWithoutExtension(name), out said)) { text = "not in the last run"; brush = Yellow; }
        else if (said == "loaded") { text = "loaded in the last run"; brush = Green; }
        else { text = "did not load: " + LoadErrorMeaning(said); brush = Red; }
        var note = new TextBlock { Text = text, Foreground = brush, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
        DockPanel.SetDock(note, Dock.Right);
        row.Children.Add(note);

        var c = new CheckBox { Content = name, IsChecked = on, VerticalAlignment = VerticalAlignment.Center, ToolTip = DllAbout(file) };
        c.Checked += delegate { SetDll(name, true); };
        c.Unchecked += delegate { SetDll(name, false); };
        row.Children.Add(c);
        dllPanel.Children.Add(row);
    }

    // The tooltip of a DLL row: its own name, version and maker, as its version resource gives them, and its size.
    static string DllAbout(string path)
    {
        try
        {
            var v = System.Diagnostics.FileVersionInfo.GetVersionInfo(path);
            var lines = new List<string>();
            var title = string.IsNullOrWhiteSpace(v.FileDescription) ? v.ProductName : v.FileDescription;
            if (!string.IsNullOrWhiteSpace(title)) lines.Add(title.Trim());
            var ver = string.IsNullOrWhiteSpace(v.ProductVersion) ? v.FileVersion : v.ProductVersion;
            if (!string.IsNullOrWhiteSpace(ver)) lines.Add("Version " + ver.Trim());
            if (!string.IsNullOrWhiteSpace(v.CompanyName)) lines.Add("By " + v.CompanyName.Trim());
            long size = new FileInfo(path).Length;
            lines.Add(size >= 1 << 20 ? (size / 1048576.0).ToString("N1") + " MB" : (size / 1024.0).ToString("N0") + " KB");
            lines.Add("Added " + File.GetCreationTime(path).ToString("d MMM yyyy HH:mm"));
            return string.Join("\n", lines);
        }
        catch { return null; }
    }

    void SetDll(string name, bool on)
    {
        if (listingMods) return;
        string dll = Path.Combine(modsDir, name), off = dll + ".off";
        try
        {
            if (on && File.Exists(off)) File.Move(off, dll);
            else if (!on && File.Exists(dll)) File.Move(dll, off);
            Say(string.Format("Mod {0} {1} from the next start.", name, on ? "on" : "off"), Dim);
        }
        catch (Exception ex) { Say("Could not change " + name + ": " + ex.Message, Yellow); }
        ListMods();
    }

    void RemoveDll(string name, bool on)
    {
        var file = Path.Combine(modsDir, on ? name : name + ".off");
        try
        {
            Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(file, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
            Say("Mod " + name + " moved to the Recycle Bin.", Dim);
        }
        catch (Exception ex) { Say("Could not remove " + name + ": " + ex.Message, Yellow); }
        ListMods();
    }

    // "Turn all mods off" remembers which were on in mods\all-off.txt; while that file is there the button says
    // "Turn mods back on" and turns on exactly those (a mod added meanwhile stays as it is).
    string AllOffList { get { return Path.Combine(ModsRoot, "all-off.txt"); } }

    void ShowAllModsButton()
    {
        var b = F<Button>("AllModsButton");
        if (b != null) b.Content = File.Exists(AllOffList) ? "Turn mods back on" : "Turn all mods off";
    }

    void ToggleAllMods()
    {
        try
        {
            Directory.CreateDirectory(ModsRoot);
            if (File.Exists(AllOffList))
            {
                int n = 0;
                foreach (var name in File.ReadAllLines(AllOffList).Where(l => l.Trim().Length > 0))
                {
                    if (name == "files") { if (Directory.Exists(FilesOffDir) && !Directory.Exists(FilesDir)) { Directory.Move(FilesOffDir, FilesDir); n++; } continue; }
                    if (name == "VISE") { n++; continue; }
                    string dll = Path.Combine(modsDir, Path.GetFileName(name)), off = dll + ".off";
                    if (File.Exists(off) && !File.Exists(dll)) { File.Move(off, dll); n++; }
                }
                File.Delete(AllOffList);
                Say(string.Format("{0} mod{1} back on from the next start.", n, n == 1 ? "" : "s"), Green);
            }
            else
            {
                var was = new List<string>();
                if (ViseOn) was.Add("VISE");
                if (!IsPs5) foreach (var f in Directory.GetFiles(modsDir, "*.dll")) { File.Move(f, f + ".off"); was.Add(Path.GetFileName(f)); }
                if (Directory.Exists(FilesDir) && !Directory.Exists(FilesOffDir) && Directory.EnumerateFileSystemEntries(FilesDir).Any()) { Directory.Move(FilesDir, FilesOffDir); was.Add("files"); }
                if (was.Count == 0) { Say("No mod is on.", Dim); return; }
                File.WriteAllLines(AllOffList, was);
                Say(string.Format("All mods off from the next start ({0}). Turn mods back on restores them.", was.Count), Green);
            }
        }
        catch (Exception ex) { Say("Mods not switched: " + ex.Message, Yellow); }
        ShowCommand();
        ListMods();
    }

    void SetFiles(bool on)
    {
        if (listingMods) return;
        try
        {
            if (on && Directory.Exists(FilesOffDir) && !Directory.Exists(FilesDir)) Directory.Move(FilesOffDir, FilesDir);
            else if (!on && Directory.Exists(FilesDir) && !Directory.Exists(FilesOffDir)) Directory.Move(FilesDir, FilesOffDir);
            Say("File mods " + (on ? "on" : "off") + " from the next start.", Dim);
        }
        catch (Exception ex) { Say("Could not switch file mods: " + ex.Message, Yellow); ListMods(); }
    }

    void AddDll()
    {
        var d = new Microsoft.Win32.OpenFileDialog { Filter = "Mod DLL or zip (*.dll;*.zip)|*.dll;*.zip", Title = "A mod to add", Multiselect = true };
        if (d.ShowDialog(Window) != true) return;
        InstallMods(d.FileNames);
    }

    // A .dll goes into mods; a .zip's DLLs go into mods and its other files into mods\files; a folder is copied into
    // mods\files as laid out like the game's folder. Anything else is left alone and named.
    internal void InstallMods(string[] paths)
    {
        int files = 0;
        var skipped = new List<string>();
        foreach (var p in paths)
        {
            try
            {
                Directory.CreateDirectory(modsDir);
                var ext = Path.GetExtension(p).ToLowerInvariant();
                if (Directory.Exists(p) && File.Exists(Path.Combine(p, "vise-bundle.json")))
                    throw new IOException("Use Add VISE with the original Windows ZIP.");
                if (Directory.Exists(p)) files += CopyTree(p, FilesTarget);
                else if (ext == ".dll" && IsPs5) skipped.Add(Path.GetFileName(p) + " (DLL mods are Xbox only)");
                else if (ext == ".dll") InstallDll(p, Path.GetFileName(p), null);
                else if (ext == ".zip") files += InstallZip(p);
                else skipped.Add(Path.GetFileName(p));
            }
            catch (Exception ex) { Say("Mod not added from " + Path.GetFileName(p) + ": " + ex.Message, Yellow); }
        }
        if (files > 0) Say(string.Format("File mods added: {0} file{1}.", files, files == 1 ? "" : "s"), Green);
        if (skipped.Count > 0) Say("Not a mod the launcher can add (use .dll, .zip or a folder): " + string.Join(", ", skipped), Yellow);
        ListMods();
    }

    // A mod that is there already is replaced where it is, so one that was off stays off.
    void InstallDll(string from, string name, ZipArchiveEntry entry)
    {
        var to = Path.Combine(modsDir, name);
        bool off = File.Exists(to + ".off") && !File.Exists(to), had = off || File.Exists(to);
        var dest = off ? to + ".off" : to;
        if (entry != null) entry.ExtractToFile(dest, true); else File.Copy(from, dest, true);
        // A fresh creation time, so the row says "not run yet" until the next run (a copy keeps the source's times).
        File.SetCreationTime(dest, DateTime.Now);
        Say((had ? "Mod replaced" + (off ? " (still off): " : ": ") : "Mod added: ") + name, Green);
    }

    int CopyTree(string from, string to)
    {
        int n = 0;
        foreach (var f in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            var dest = Path.Combine(to, f.Substring(from.TrimEnd('\\').Length + 1));
            Directory.CreateDirectory(Path.GetDirectoryName(dest));
            File.Copy(f, dest, true);
            n++;
        }
        return n;
    }

    // DLLs (at any depth) go into mods; other files into mods\files by their path in the zip, less one top folder
    // that every entry shares ("MyMod\x\y.bin" is x\y.bin). Read-me and picture files at the top are left out.
    int InstallZip(string zip)
    {
        int n = 0;
        using (var a = ZipFile.OpenRead(zip))
        {
            var entries = a.Entries.Where(e => e.Name.Length > 0).ToList();
            if (entries.Any(e => e.Name.Equals("vise-bundle.json", StringComparison.OrdinalIgnoreCase))) {
                if (IsPs5 || Running()) throw new IOException("Select Xbox with the game stopped to add VISE.");
                StageVise(zip, runner, ViseDir);
                Say("VISE installed. Click VISE: Off to enable it.", Green);
                return 0;
            }
            string top = null;
            var firsts = entries.Select(e => e.FullName.Replace('/', '\\')).Select(x => x.Contains("\\") ? x.Substring(0, x.IndexOf('\\') + 1) : "").Distinct().ToList();
            if (firsts.Count == 1 && firsts[0].Length > 0) top = firsts[0];
            var root = Path.GetFullPath(FilesTarget) + "\\";
            foreach (var e in entries)
            {
                if (e.Name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)) { if (!IsPs5) InstallDll(null, e.Name, e); continue; }
                var rel = e.FullName.Replace('/', '\\');
                if (top != null) rel = rel.Substring(top.Length);
                if (!rel.Contains("\\") && Regex.IsMatch(rel, @"\.(txt|md|nfo|url|pdf|png|jpe?g|gif)$", RegexOptions.IgnoreCase)) continue;
                var dest = Path.GetFullPath(Path.Combine(root, rel));
                // Never outside mods\files, whatever the zip's paths say.
                if (!dest.StartsWith(root, StringComparison.OrdinalIgnoreCase)) continue;
                Directory.CreateDirectory(Path.GetDirectoryName(dest));
                e.ExtractToFile(dest, true);
                n++;
            }
        }
        return n;
    }

    void DropOnMods(object sender, DragEventArgs e)
    {
        var paths = e.Data.GetData(DataFormats.FileDrop) as string[];
        if (paths != null && paths.Length > 0) InstallMods(paths);
        e.Handled = true;
    }

    void DragOverMods(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    // The folder file mods mirror: the Xbox game's folder, or the PS5 game's app0. Null when the game is not set.
    string GameDataDir()
    {
        try { var g = GamePath; if (g.Length > 0 && File.Exists(g)) return IsPs5 ? Path.Combine(Path.GetDirectoryName(g), "app0") : Path.GetDirectoryName(g); } catch { }
        return null;
    }

    // Copies game files into the file mods at the same relative path, so a mod starts from the game's own bytes. Big
    // files are copied off the UI thread; a copy that would leave under 2 GB free on the mods drive is refused.
    void CopyGameFile()
    {
        var gameDir = GameDataDir();
        if (gameDir == null || !Directory.Exists(gameDir)) { Say("Set the game first: file mods mirror its folder.", Yellow); return; }
        var d = new Microsoft.Win32.OpenFileDialog { Title = "Game files to copy into the file mods", Multiselect = true, InitialDirectory = gameDir };
        if (d.ShowDialog(Window) != true) return;
        string root = Path.GetFullPath(gameDir).TrimEnd('\\') + "\\";
        string target = Directory.Exists(FilesOffDir) ? FilesOffDir : FilesDir;
        var jobs = new List<KeyValuePair<string, string>>();
        long total = 0;
        foreach (var f in d.FileNames)
        {
            var full = Path.GetFullPath(f);
            if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase)) { Say(Path.GetFileName(f) + " is not inside the game's folder (" + gameDir + "): not copied.", Yellow); continue; }
            var dest = Path.Combine(target, full.Substring(root.Length));
            if (File.Exists(dest) && MessageBox.Show(Window, full.Substring(root.Length) + " is already in the file mods. Replace it with the game's own?", "BLU Launcher", MessageBoxButton.YesNo) != MessageBoxResult.Yes) continue;
            jobs.Add(new KeyValuePair<string, string>(full, dest));
            total += new FileInfo(full).Length;
        }
        if (jobs.Count == 0) return;
        Directory.CreateDirectory(target);
        long free = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(target))).AvailableFreeSpace;
        if (total > free - (2L << 30)) { Say(string.Format("Not copied: {0:N1} GB would leave under 2 GB free on {1}.", total / 1073741824.0, Path.GetPathRoot(target)), Yellow); return; }
        Say(string.Format("Copying {0} game file(s), {1:N1} MB...", jobs.Count, total / 1048576.0), Dim);
        System.Threading.ThreadPool.QueueUserWorkItem(delegate
        {
            string error = null;
            try { foreach (var j in jobs) { Directory.CreateDirectory(Path.GetDirectoryName(j.Value)); File.Copy(j.Key, j.Value, true); } }
            catch (Exception ex) { error = ex.Message; }
            Window.Dispatcher.BeginInvoke(new Action(delegate
            {
                if (error != null) Say("Copy failed: " + error, Yellow);
                else Say(string.Format("Copied {0} game file(s) into the file mods. Edit them there; the game reads them from the next start.", jobs.Count), Green);
                ListMods();
            }));
        });
    }

    // Saves the mods that are on as one zip: DLL mods at the top (Xbox), file mods under files\. InstallZip reads that
    // layout back (DLLs into mods, the rest into the file mods with the shared top folder dropped).
    void ExportMods()
    {
        var dlls = IsPs5 || !Directory.Exists(modsDir) ? new string[0] : Directory.GetFiles(modsDir, "*.dll");
        var files = Directory.Exists(FilesDir) ? Directory.GetFiles(FilesDir, "*", SearchOption.AllDirectories) : new string[0];
        if (dlls.Length + files.Length == 0) { Say("No mods are on, so there is nothing to export.", Yellow); return; }
        var d = new Microsoft.Win32.SaveFileDialog { Title = "Save the mods as", Filter = "Zip (*.zip)|*.zip", FileName = (IsPs5 ? "ps5-mods-" : "mods-") + DateTime.Now.ToString("yyyyMMdd") + ".zip" };
        if (d.ShowDialog(Window) != true) return;
        var zipPath = d.FileName;
        string filesDir = FilesDir;
        Say(string.Format("Exporting {0} DLL mod(s) and {1} file mod(s)...", dlls.Length, files.Length), Dim);
        System.Threading.ThreadPool.QueueUserWorkItem(delegate
        {
            string error = null;
            try
            {
                if (File.Exists(zipPath)) File.Delete(zipPath);
                using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
                {
                    foreach (var f in dlls) zip.CreateEntryFromFile(f, Path.GetFileName(f), CompressionLevel.Optimal);
                    foreach (var f in files) zip.CreateEntryFromFile(f, "files/" + f.Substring(filesDir.Length + 1).Replace('\\', '/'), CompressionLevel.Fastest);
                }
            }
            catch (Exception ex) { error = ex.Message; try { File.Delete(zipPath); } catch { } }
            Window.Dispatcher.BeginInvoke(new Action(delegate
            {
                if (error != null) Say("Export failed: " + error, Yellow);
                else Say("Exported the mods to " + zipPath + ". Add mod... or a drop on the Mods tab installs them again.", Green);
            }));
        });
    }

    void OpenModsFolder()
    {
        try
        {
            Directory.CreateDirectory(modsDir);
            if (!Directory.Exists(FilesOffDir)) Directory.CreateDirectory(FilesDir);
            System.Diagnostics.Process.Start("explorer.exe", "\"" + ModsRoot + "\"");
        }
        catch (Exception ex) { Say("Mods folder not opened: " + ex.Message, Yellow); }
    }
}
