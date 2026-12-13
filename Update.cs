// Update check: asks GitHub for the newest release of the launcher's repository and says when it is newer than this
// build. It only reads (one HTTPS GET, no download, nothing installed). The repository comes from the setting
// update.repo=owner/name; with none set there is nothing to ask and the button says so. Tools > "Check for
// updates" asks at once; with update.auto=1 the launcher also asks once a day at start.
using System;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;
using System.Threading;

partial class BluLauncher
{
    public const string LauncherVersion = "1.1.0";
    const string DefaultUpdateRepo = "";

    void InitUpdate()
    {
        On("UpdateButton", () => CheckUpdate(true));
        var kv = ReadKv();
        string auto, last;
        DateTime lastAt;
        if (kv.TryGetValue("update.auto", out auto) && auto == "1"
            && !(kv.TryGetValue("update.last", out last) && DateTime.TryParse(last, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out lastAt) && DateTime.UtcNow - lastAt < TimeSpan.FromDays(1)))
            Window.ContentRendered += delegate { CheckUpdate(false); };
    }

    string UpdateRepo
    {
        get { string repo; return ReadKv().TryGetValue("update.repo", out repo) && Regex.IsMatch(repo.Trim(), @"^[\w.-]+/[\w.-]+$") ? repo.Trim() : DefaultUpdateRepo; }
    }

    static Version ParseVersion(string tag)
    {
        var m = Regex.Match(tag ?? "", @"(\d+)\.(\d+)(?:\.(\d+))?");
        if (!m.Success) return null;
        return new Version(int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value), m.Groups[3].Success ? int.Parse(m.Groups[3].Value) : 0);
    }

    void CheckUpdate(bool asked)
    {
        var repo = UpdateRepo;
        if (repo.Length == 0) { if (asked) Say("No update source: set update.repo=owner/name in launcher-settings.txt (the GitHub repository the launcher comes from).", Yellow); return; }
        if (asked) Say("Asking GitHub for the newest release of " + repo + "...", Dim);
        ThreadPool.QueueUserWorkItem(delegate {
            string message; System.Windows.Media.Brush colour;
            try
            {
                ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072;   // TLS 1.2 on .NET 4
                string json;
                using (var web = new WebClient())
                {
                    web.Headers[HttpRequestHeader.UserAgent] = "BLU-Launcher";
                    web.Headers[HttpRequestHeader.Accept] = "application/vnd.github+json";
                    json = web.DownloadString("https://api.github.com/repos/" + repo + "/releases/latest");
                }
                var tag = Regex.Match(json, "\"tag_name\"\\s*:\\s*\"([^\"]+)\"").Groups[1].Value;
                var page = Regex.Match(json, "\"html_url\"\\s*:\\s*\"(https://github\\.com/[^\"]+)\"").Groups[1].Value;
                Version latest = ParseVersion(tag), mine = ParseVersion(LauncherVersion);
                if (latest == null) { message = "The newest release has no version number (" + tag + ")."; colour = Yellow; }
                else if (latest > mine) { message = "Launcher " + tag + " is out (this is " + LauncherVersion + "): " + page; colour = Green; }
                else { message = "The launcher is up to date (" + LauncherVersion + ")."; colour = Dim; }
            }
            catch (WebException ex)
            {
                var r = ex.Response as HttpWebResponse;
                message = r != null && r.StatusCode == HttpStatusCode.NotFound ? "No releases yet on " + repo + "." : "Update check failed: " + ex.Message;
                colour = Yellow;
            }
            catch (Exception ex) { message = "Update check failed: " + ex.Message; colour = Yellow; }
            Window.Dispatcher.BeginInvoke(new Action(() => {
                if (asked || colour == Green) Say(message, colour);
                if (colour == Green) Banner(Green, message);
                SaveSettings();
                try
                {
                    var lines = System.IO.File.ReadAllLines(settingsFile).Where(l => !l.StartsWith("update.last=")).ToList();
                    lines.Add("update.last=" + DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture));
                    System.IO.File.WriteAllLines(settingsFile, lines);
                }
                catch (Exception) { }
            }));
        });
    }
}
