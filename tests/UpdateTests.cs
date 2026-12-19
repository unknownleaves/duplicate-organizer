#if NETFRAMEWORK
using System;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using DuplicateOrganizer;

// The updater, end to end, against a pretend GitHub on this computer. Needs the built app as the third argument.
public static partial class Tests
{
    static partial void WindowsOnly()
    {
        ForceDelete();
        var args = Environment.GetCommandLineArgs(); if (args.Length < 4) return; string app = Path.GetFullPath(args[3]), box = dir + "-update"; Directory.CreateDirectory(box);
        byte[] good = File.ReadAllBytes(app); string sha = BitConverter.ToString(SHA256.Create().ComputeHash(good)).Replace("-", "").ToLower(); string digest = sha; bool none = false;
        var web = new HttpListener(); web.Prefixes.Add("http://localhost:8977/"); web.Start();
        Task.Run(() => { while (web.IsListening) { try { var c = web.GetContext(); byte[] b; if (c.Request.Url.AbsolutePath == "/app") b = good; else if (none) { c.Response.StatusCode = 404; b = new byte[0]; } else b = Encoding.UTF8.GetBytes("{\"tag_name\":\"v9.1.0\",\"body\":\"Intro\\n- First note\\n- Second note\",\"assets\":[{\"name\":\"DuplicateOrganizer.exe\",\"size\":" + good.Length + ",\"digest\":\"sha256:" + digest + "\",\"browser_download_url\":\"http://localhost:8977/app\"}]}"); c.Response.ContentLength64 = b.Length; c.Response.OutputStream.Write(b, 0, b.Length); c.Response.Close(); } catch { } } });
        string feed = "http://localhost:8977/latest"; var r = Updater.Check(new Version(2, 0, 0), feed);
        Ok(r != null && r.Version == new Version(9, 1, 0) && r.Notes.Count == 2, "a newer version is found, with its notes"); Ok(Updater.Check(new Version(9, 1, 0), feed) == null, "the same version is not offered again");
        none = true; Ok(Updater.Check(new Version(2, 0, 0), feed) == null, "no releases yet is not an error"); none = false;
        string f = Updater.Download(r, box, p => { }, () => false); Ok(File.Exists(f) && new FileInfo(f).Length == good.Length, "a genuine download is accepted"); File.Delete(f);
        digest = new string('0', 64); bool refused = false; try { Updater.Download(Updater.Check(new Version(2, 0, 0), feed), box, p => { }, () => false); } catch (InvalidDataException) { refused = true; }
        Ok(refused && !File.Exists(Path.Combine(box, "update.exe")) && !File.Exists(Path.Combine(box, "update.exe.part")), "a tampered download is refused and thrown away");
        string exe = Path.Combine(box, "DuplicateOrganizer.exe"), fresh = Path.Combine(box, "new.exe"); File.WriteAllText(exe, "the old version"); File.Copy(app, fresh, true);
        Ok(Updater.Apply(exe, fresh) && new FileInfo(exe).Length == good.Length, "a good update is installed and opens"); foreach (var p in System.Diagnostics.Process.GetProcessesByName("DuplicateOrganizer")) { p.Kill(); p.WaitForExit(); }
        File.WriteAllText(exe, "the old version"); File.Copy(Path.Combine(Environment.SystemDirectory, "whoami.exe"), fresh, true);
        Ok(!Updater.Apply(exe, fresh, 5000) && File.ReadAllText(exe) == "the old version", "an update that does not open is rolled back by itself"); web.Stop();
    }
}
#endif
