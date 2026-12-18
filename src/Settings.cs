using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DuplicateOrganizer
{
    public class Settings
    {
        public static string Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DuplicateOrganizer");
        static string FilePath => Path.Combine(Dir, "settings.txt");
        public bool Stay = true, Subfolders = true, Videos = true, AutoUpdate = true;
        public int Best = 0, Strictness = 1, Power = 1;
        public string Folder = "", Skip = "";

        public static Settings Load()
        {
            var s = new Settings();
            try
            {
                var d = File.ReadAllLines(FilePath).Select(l => l.Split(new[] { '=' }, 2)).Where(p => p.Length == 2).GroupBy(p => p[0]).ToDictionary(g => g.Key, g => g.Last()[1]);
                string v; int n;
                if (d.TryGetValue("stay", out v)) s.Stay = v == "1";
                if (d.TryGetValue("sub", out v)) s.Subfolders = v == "1";
                if (d.TryGetValue("videos", out v)) s.Videos = v == "1";
                if (d.TryGetValue("update", out v)) s.AutoUpdate = v == "1";
                if (d.TryGetValue("best", out v) && int.TryParse(v, out n)) s.Best = Math.Max(0, Math.Min(2, n));
                if (d.TryGetValue("strict", out v) && int.TryParse(v, out n)) s.Strictness = Math.Max(0, Math.Min(2, n));
                if (d.TryGetValue("power", out v) && int.TryParse(v, out n)) s.Power = Math.Max(0, Math.Min(2, n));
                if (d.TryGetValue("folder", out v)) s.Folder = v;
                if (d.TryGetValue("skip", out v)) s.Skip = v;
            }
            catch { }
            return s;
        }
        public void Save()
        {
            Func<bool, string> b = x => x ? "1" : "0";
            try { Directory.CreateDirectory(Dir); File.WriteAllLines(FilePath, new[] { "stay=" + b(Stay), "sub=" + b(Subfolders), "videos=" + b(Videos), "update=" + b(AutoUpdate), "best=" + Best, "strict=" + Strictness, "power=" + Power, "folder=" + Folder, "skip=" + Skip }); } catch { }
        }
        public ScanOptions Options() => new ScanOptions { Subfolders = Subfolders, Videos = Videos, Strictness = Strictness, Power = Power, Best = (BestRule)Best };
    }
}
