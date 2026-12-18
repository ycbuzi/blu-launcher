using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;

partial class BluLauncher
{
    const string ViseBundle = "VISE-Runner-Bundle-0.8.0-windows-x64";
    const string ViseDigest = "307b6ffc63b6cdb5e80cef568051075104ba65164b2d52c5b6fd64345b084982";
    string ViseDir { get { return Path.Combine(home, @"VISE\0.8.0"); } }
    string ViseFlag { get { return Path.Combine(ViseDir, "enabled.txt"); } }
    bool ViseOn { get { return !IsPs5 && File.Exists(ViseFlag) && !File.Exists(AllOffList); } }
    string XboxRunner { get { return ViseOn ? Path.Combine(ViseDir, "blu.exe") : runner; } }

    static string Digest(Stream stream)
    {
        using (var sha = SHA256.Create())
            return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "").ToLowerInvariant();
    }

    static string FileDigest(string path)
    {
        using (var input = File.OpenRead(path)) return Digest(input);
    }

    // A separate runner keeps VISE out of normal launches and the loose-file mod tree.
    public static void StageVise(string zip, string source, string dest)
    {
        dest = Path.GetFullPath(dest);
        if (Directory.Exists(dest)) throw new IOException("VISE is already staged. Open its folder to inspect it.");
        using (var input = File.OpenRead(zip))
        {
            if (Digest(input) != ViseDigest) throw new IOException("Expected the original VISE 0.8.0 Windows x64 ZIP. SHA-256 mismatch.");
            input.Position = 0;
            var staging = dest + ".stage-" + Guid.NewGuid().ToString("N");
            Directory.CreateDirectory(staging);
            using (var archive = new ZipArchive(input, ZipArchiveMode.Read))
            {
                foreach (var e in archive.Entries)
                {
                    if (e.Name.Length == 0) continue;
                    var name = e.FullName.Replace('\\','/');
                    if (!name.StartsWith(ViseBundle + "/", StringComparison.Ordinal) || name.Contains("..") || name.Contains(":"))
                        throw new IOException("Unexpected VISE archive path.");
                    var path = Path.GetFullPath(Path.Combine(staging, name.Substring(ViseBundle.Length + 1)));
                    if (!path.StartsWith(staging + "\\", StringComparison.OrdinalIgnoreCase)) throw new IOException("Invalid VISE path.");
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    e.ExtractToFile(path);
                }
            }
            foreach (var line in File.ReadLines(Path.Combine(staging, "SHA256SUMS.txt")).Where(l => l.Trim().Length > 0))
            {
                var name = line.Substring(64).Trim().TrimStart('*');
                if (FileDigest(Path.Combine(staging, name)) != line.Substring(0, 64).ToLowerInvariant())
                    throw new IOException("VISE checksum mismatch for " + name);
            }
            File.Copy(source, Path.Combine(staging, "blu.exe"));
            ValidateVise(staging, source);
            Directory.Move(staging, dest);
        }
    }

    public static void ValidateVise(string dir, string source)
    {
        foreach (var name in new[] { "xinput1_4.dll", "vise_core.dll", "vise-bundle.json", @"profiles\1.0.2.1.json" })
            if (!File.Exists(Path.Combine(dir, name))) throw new IOException("VISE is missing " + name + ". Turn VISE off for standard play.");
        if (FileDigest(source) != FileDigest(Path.Combine(dir, "blu.exe")))
            throw new IOException("BLU has changed. Turn VISE off and refresh the VISE runner.");
    }

    void ShowVise()
    {
        var button = F<Button>("ViseButton");
        bool installed = Directory.Exists(ViseDir);
        button.Visibility = IsPs5 ? Visibility.Collapsed : Visibility.Visible;
        button.Content = !installed ? "Add VISE..." : ViseOn ? "VISE: On" : "VISE: Off";
        button.IsEnabled = !File.Exists(AllOffList);
        F<Button>("ViseFolder").Visibility = installed && !IsPs5 ? Visibility.Visible : Visibility.Collapsed;
    }

    void ChangeVise()
    {
        try
        {
            if (IsPs5 || Running() || File.Exists(AllOffList)) throw new IOException("Stop the Xbox game and restore mods first.");
            if (!Directory.Exists(ViseDir))
            {
                var dialog = new Microsoft.Win32.OpenFileDialog { Title = "Select " + ViseBundle + ".zip", Filter = "VISE bundle|*.zip" };
                if (dialog.ShowDialog() != true) return;
                StageVise(dialog.FileName, runner, ViseDir);
            }
            if (ViseOn) File.Move(ViseFlag, ViseFlag + ".off");
            else
            {
                var copy = Path.Combine(ViseDir, "blu.exe");
                if (!File.Exists(copy) || FileDigest(copy) != FileDigest(runner))
                {
                    if (File.Exists(copy)) File.Move(copy, copy + "." + Guid.NewGuid().ToString("N") + ".old");
                    File.Copy(runner, copy);
                }
                ValidateVise(ViseDir, runner);
                if (File.Exists(ViseFlag + ".off")) File.Move(ViseFlag + ".off", ViseFlag);
                else File.WriteAllText(ViseFlag, "0.8.0");
            }
            Say(ViseOn ? "VISE 0.8.0 enabled for offline Xbox story mode." : "VISE off. Standard Xbox runner selected.", Green);
        }
        catch (Exception ex) { Banner(Red, ex.Message); }
        ShowVise();
        ShowCommand();
    }
}
