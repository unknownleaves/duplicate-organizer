using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Threading;
using System.Web.Script.Serialization;

namespace DuplicateOrganizer
{
    public class Release { public Version Version; public string Url, Sha; public long Size; public List<string> Notes = new List<string>(); }

    public static class Updater
    {
        public const string Feed = "https://api.github.com/repos/unknownleaves/duplicate-organizer/releases/latest";

        static HttpWebRequest Ask(string url)
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            var r = (HttpWebRequest)WebRequest.Create(url); r.UserAgent = "DuplicateOrganizer"; r.Timeout = 15000; r.ReadWriteTimeout = 30000; return r;
        }

        // Returns the newest release if it is newer than this one, or null.
        public static Release Check(Version current, string feed = Feed)
        {
            string json;
            try { using (var a = Ask(feed).GetResponse()) using (var s = new StreamReader(a.GetResponseStream())) json = s.ReadToEnd(); }
            catch (WebException e) when ((e.Response as HttpWebResponse)?.StatusCode == HttpStatusCode.NotFound) { return null; }   // nothing released yet
            var d = new JavaScriptSerializer { MaxJsonLength = 10000000 }.Deserialize<Dictionary<string, object>>(json);
            Version v; if (!Version.TryParse(Convert.ToString(d["tag_name"]).TrimStart('v', 'V'), out v) || v <= current) return null;
            foreach (Dictionary<string, object> x in ((System.Collections.IEnumerable)d["assets"]).Cast<Dictionary<string, object>>())
            {
                object dig; if (Convert.ToString(x["name"]) != "DuplicateOrganizer.exe") continue;
                var r = new Release { Version = v, Url = Convert.ToString(x["browser_download_url"]), Size = Convert.ToInt64(x["size"]) };
                string sha = x.TryGetValue("digest", out dig) ? Convert.ToString(dig) : ""; r.Sha = sha.StartsWith("sha256:") ? sha.Substring(7) : "";
                object body; if (d.TryGetValue("body", out body)) r.Notes = Convert.ToString(body).Split('\n').Select(l => l.Trim()).Where(l => l.StartsWith("- ") || l.StartsWith("* ")).Select(l => l.Substring(2).Replace("**", "")).Take(5).ToList();
                return r;
            }
            return null;
        }

        // Downloads and checks the new app. Throws if it is not exactly the file that GitHub lists.
        public static string Download(Release r, string folder, Action<double> progress, Func<bool> cancelled)
        {
            string to = Path.Combine(folder, "update.exe.part");
            try
            {
                using (var a = Ask(r.Url).GetResponse()) using (var s = a.GetResponseStream()) using (var f = File.Create(to))
                {
                    var b = new byte[65536]; long got = 0, all = Math.Max(1, a.ContentLength > 0 ? a.ContentLength : r.Size); int n;
                    while ((n = s.Read(b, 0, b.Length)) > 0) { if (cancelled()) throw new OperationCanceledException(); f.Write(b, 0, n); got += n; progress(Math.Min(1.0, got / (double)all)); }
                }
                if (r.Sha == "") throw new InvalidDataException("GitHub gave no fingerprint for this download, so it was not installed.");
                string sha; using (var h = new SHA256Cng()) using (var f = File.OpenRead(to)) sha = BitConverter.ToString(h.ComputeHash(f)).Replace("-", "");
                if (!sha.Equals(r.Sha, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("The download did not match its fingerprint, so it was thrown away.");
                string done = Path.Combine(folder, "update.exe"); if (File.Exists(done)) File.Delete(done); File.Move(to, done); return done;
            }
            finally { try { if (File.Exists(to)) File.Delete(to); } catch { } }
        }

        // Swaps in the new version, starts it, and puts the old one back if the new one does not report that it opened.
        public static bool Apply(string exe, string fresh, int waitMs = 25000)
        {
            string old = exe + ".old", mark = Path.Combine(Path.GetDirectoryName(exe), "started.ok");
            if (File.Exists(old)) File.Delete(old); if (File.Exists(mark)) File.Delete(mark);
            File.Move(exe, old); Process p = null;
            try
            {
                File.Move(fresh, exe);
                p = Process.Start(new ProcessStartInfo(exe, "--updated") { UseShellExecute = false });
                for (int t = 0; t < waitMs; t += 200) { if (File.Exists(mark)) { File.Delete(mark); return true; } if (p.HasExited) break; Thread.Sleep(200); }
            }
            catch { }
            try { if (p != null && !p.HasExited) { p.Kill(); p.WaitForExit(5000); } } catch { }
            if (File.Exists(exe)) File.Delete(exe);
            File.Move(old, exe); return false;
        }
        public static void ReportStarted(string exe) { try { File.WriteAllText(Path.Combine(Path.GetDirectoryName(exe), "started.ok"), ""); } catch { } }
        public static void CleanUp(string exe) { try { if (File.Exists(exe + ".old")) File.Delete(exe + ".old"); } catch { } }
    }
}
