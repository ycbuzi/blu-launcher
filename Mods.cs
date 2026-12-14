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
    string FilesDir { get { return Path.Combine(modsDir, "files"); } }
    string FilesOffDir { get { return Path.Combine(modsDir, "files.off"); } }
    // Where new file mods go: the folder that is there, so file mods that are off stay off.
    string FilesTarget { get { return Directory.Exists(FilesOffDir) && !Directory.Exists(FilesDir) ? FilesOffDir : FilesDir; } }

    void ListMods()
    {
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
            string gameDir = null;
            try { var g = gameBox.Text.Trim(); if (g.Length > 0 && File.Exists(g)) gameDir = Path.GetDirectoryName(g); } catch { }
            var lines = new List<string>();
            int replaces = 0, fresh = 0;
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
                    lines.Add(string.Format("{0,-60} {1,10}{2}", rel, size >= 1 << 20 ? (size / 1048576.0).ToString("N1") + " MB" : (size / 1024.0).ToString("N0") + " KB", tag));
                }
                if (all.Count > 1000) lines.Add("... and more");
            }
            if (lines.Count > 0 && gameDir != null)
                lines.Insert(0, string.Format("{0} {1} the game's own files, {2} new (the game reads a new file only if it asks for that name).\r\n", replaces, replaces == 1 ? "replaces" : "replace", fresh));
            fileList.Text = lines.Count > 0 ? string.Join("\r\n", lines) : "None yet. Drop a folder laid out like the game's folder, or a .zip, on this tab.";
        }
        catch (Exception ex) { Say("Mods not listed: " + ex.Message, Yellow); }
        finally { listingMods = false; }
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
            using (var s = new FileStream(f.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var r = new StreamReader(s))
            {
                // The mods load before the title's first line, so the head of the log is enough.
                string line; int n = 0;
                while ((line = r.ReadLine()) != null && n++ < 20000)
                {
                    var m = Regex.Match(line, @"^Mod (.+) loaded \(");
                    if (m.Success) { status[m.Groups[1].Value] = "loaded"; continue; }
                    m = Regex.Match(line, @"^Mod (.+) did not load \(Windows error (\d+)\)");
                    if (m.Success) status[m.Groups[1].Value] = m.Groups[2].Value;
                }
            }
        }
        catch { }
        return status;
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
        if (!on) { text = "off"; brush = Dim; }
        else if (runAt == DateTime.MinValue || added > runAt) { text = "not run yet"; brush = Dim; }
        else if (!status.TryGetValue(Path.GetFileNameWithoutExtension(name), out said)) { text = "not in the last run"; brush = Yellow; }
        else if (said == "loaded") { text = "loaded in the last run"; brush = Green; }
        else { text = "did not load: " + LoadErrorMeaning(said); brush = Red; }
        var note = new TextBlock { Text = text, Foreground = brush, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
        DockPanel.SetDock(note, Dock.Right);
        row.Children.Add(note);

        var c = new CheckBox { Content = name, IsChecked = on, VerticalAlignment = VerticalAlignment.Center };
        c.Checked += delegate { SetDll(name, true); };
        c.Unchecked += delegate { SetDll(name, false); };
        row.Children.Add(c);
        dllPanel.Children.Add(row);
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
                if (Directory.Exists(p)) files += CopyTree(p, FilesTarget);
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
            string top = null;
            var firsts = entries.Select(e => e.FullName.Replace('/', '\\')).Select(x => x.Contains("\\") ? x.Substring(0, x.IndexOf('\\') + 1) : "").Distinct().ToList();
            if (firsts.Count == 1 && firsts[0].Length > 0) top = firsts[0];
            var root = Path.GetFullPath(FilesTarget) + "\\";
            foreach (var e in entries)
            {
                if (e.Name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)) { InstallDll(null, e.Name, e); continue; }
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

    void OpenModsFolder()
    {
        try
        {
            Directory.CreateDirectory(modsDir);
            if (!Directory.Exists(FilesOffDir)) Directory.CreateDirectory(FilesDir);
            System.Diagnostics.Process.Start("explorer.exe", "\"" + modsDir + "\"");
        }
        catch (Exception ex) { Say("Mods folder not opened: " + ex.Message, Yellow); }
    }
}
