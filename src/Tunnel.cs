using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace DuplicateOrganizer
{
    // Every copy of a video as a tunnel of its own frames, side by side, or fused into one.
    public class Tunnel : FrameworkElement
    {
        public ImageSource[][] Pics = new ImageSource[0][];
        public bool[] Off = new bool[0];
        public double Time, Alpha;             // Time runs from 0 to 1
        public bool Fuse, Show;
        double tau, fuse, clock;
        static readonly Color[] Cols = { Color.FromRgb(77, 184, 255), Color.FromRgb(255, 138, 61), Colors.White };
        static readonly Brush Dark = Frozen(new SolidColorBrush(Color.FromRgb(5, 7, 11))), GlowB = Glow(Cols[0]), GlowO = Glow(Cols[1]), Sheen = Frozen(new LinearGradientBrush(Color.FromArgb(0, 255, 255, 255), Color.FromArgb(120, 255, 255, 255), 90));
        static Brush Glow(Color c) => Frozen(new RadialGradientBrush(new GradientStopCollection { new GradientStop(Color.FromArgb(115, c.R, c.G, c.B), 0), new GradientStop(Color.FromArgb(45, c.R, c.G, c.B), 0.3), new GradientStop(Color.FromArgb(0, c.R, c.G, c.B), 1) }));
        static T Frozen<T>(T f) where T : Freezable { f.Freeze(); return f; }
        public int Slices => Off.Length;
        public static double Width(int n) => n >= 3 ? 276 : n == 2 ? 380 : 440;
        public static double Left(int n, int i) { double w = Width(n); return 826 - (n * w + (n - 1) * 14) / 2 + i * (w + 14); }
        public static double Top(int n) => n >= 3 ? 458 : 428;

        double Rest => Math.Round(Time * Math.Max(0, Slices - 1));   // always comes to rest on a whole frame
        public void Reset() { tau = 0; Time = 0; Fuse = false; fuse = 0; }
        public void Settle() { Alpha = Show ? 1 : 0; fuse = Fuse ? 1 : 0; tau = Rest; InvalidateVisual(); }
        public void Tick(double dt)
        {
            double was = Alpha; clock += dt; Alpha += ((Show ? 1 : 0) - Alpha) * (1 - Math.Exp(-dt * 5)); fuse += ((Fuse ? 1 : 0) - fuse) * (1 - Math.Exp(-dt * 4.5)); tau += (Rest - tau) * (1 - Math.Exp(-dt * 6));
            if (Alpha > 0.005 || was > 0.005) InvalidateVisual();
        }
        protected override void OnRender(DrawingContext d)
        {
            int n = Pics.Length; if (n == 0 || Alpha < 0.005) return;
            const double F = 760, vx = 1080, vy = 60, mid = 826; double w = Width(n), h = w * 9 / 16, ny = Top(n);
            for (int j = Slices - 1; j >= 0; j--)
            {
                double dz = (j - tau) * 250; if (dz < -240) continue;
                double s = F / (F + dz), near = dz < 0 ? Math.Max(0, 1 + dz / 240) : 1, fog = Math.Min(1, Math.Max(0, dz) / 2600), a = Alpha * near, foc = Math.Max(0, 1 - Math.Abs(dz) / 200), W = w * s, H = h * s, y = vy + (ny - vy) * s; bool bad = Off[j];
                var x = new double[n]; for (int m = 0; m < n; m++) { double x0 = Left(n, m) + w / 2; x[m] = vx + (x0 + (mid - x0) * fuse - vx) * s; }
                if (foc > 0) { d.PushOpacity(a * foc); d.DrawEllipse(GlowB, null, new Point(x[0] - W * 0.2, y), W * 0.95 + 60, H * 1.05); d.DrawEllipse(GlowO, null, new Point(x[n - 1] + W * 0.2, y), W * 0.95 + 60, H * 1.05); d.Pop(); }
                for (int m = n - 1; m >= 0; m--)
                {
                    if (fuse > 0.985 && m > 0 && !bad) continue;
                    var r = new Rect(x[m] - W / 2, y - H / 2, W, H); double o = a * (fuse > 0.5 && m > 0 ? 1 - (fuse - 0.5) * 1.2 : 1);
                    d.PushOpacity(o); d.DrawRectangle(Dark, null, r); var pic = j < Pics[m].Length ? Pics[m][j] : null;
                    if (pic != null) { d.PushOpacity(1 - fog * 0.86); d.DrawImage(pic, r); d.Pop(); }
                    d.Pop();
                    var c = fuse > 0.97 && !bad ? Colors.White : Cols[Math.Min(2, m)]; var b = new SolidColorBrush(c); b.Freeze(); d.PushOpacity(a * (0.28 + 0.72 * foc) * (1 - fog * 0.6));
                    d.DrawRectangle(null, Frozen(new Pen(b, 0.8 + 1.4 * foc)), r); var t = Frozen(new Pen(b, 3 * s * (1 + foc))); double q = 18 * s;
                    d.DrawLine(t, new Point(r.Left, r.Top + q), r.TopLeft); d.DrawLine(t, r.TopLeft, new Point(r.Left + q, r.Top)); d.DrawLine(t, new Point(r.Right - q, r.Bottom), r.BottomRight); d.DrawLine(t, r.BottomRight, new Point(r.Right, r.Bottom - q)); d.Pop();
                }
                if (fuse < 0.9)
                {
                    if (bad) continue; d.PushOpacity(a * (1 - fuse) * (0.35 + 0.65 * foc)); var t = Frozen(new Pen(Brushes.White, 2.4 * s));
                    for (int m = 0; m < n - 1; m++) for (int q = -2; q < 3; q++) d.DrawLine(t, new Point(x[m] + W / 2, y + q * 13 * s), new Point(x[m + 1] - W / 2, y + q * 13 * s));
                    d.Pop();
                }
                else if (foc > 0)
                {
                    var r = new Rect(x[0] - W / 2, y - H / 2, W, H); double p = (clock * 0.35 + j * 0.13) % 1; d.PushOpacity(a * foc * 0.8); d.PushClip(new RectangleGeometry(r)); d.DrawRectangle(Sheen, null, new Rect(r.Left, r.Top + H * p - 26, W, 26)); d.Pop(); d.Pop();
                }
            }
        }
    }

    public static class Pictures
    {
        static string Sec(double t) => t.ToString("0.###", CultureInfo.InvariantCulture);
        static BitmapSource Decode(byte[] b)
        {
            if (b == null || b.Length == 0) return null;
            var i = new BitmapImage(); i.BeginInit(); i.CacheOption = BitmapCacheOption.OnLoad; i.StreamSource = new System.IO.MemoryStream(b); i.EndInit(); i.Freeze(); return i;
        }
        public static BitmapSource Frame(Item it, double at, int w)
        {
            if (it.Kind == Kind.Other || Engine.Ffmpeg == null || !System.IO.File.Exists(Engine.Ffmpeg)) return Bytes(it, 0, w);
            try
            {
                int h = w * 9 / 16; string seek = it.Kind == Kind.Video ? "-ss " + Sec(at) + " " : "";
                var p = Decode(Engine.Run("-v quiet -nostdin -threads 2 " + seek + "-i \"" + it.Path + "\" -map 0:v:0 -frames:v 1 -vf scale=" + w + ":" + h + ":force_original_aspect_ratio=decrease,pad=" + w + ":" + h + ":(ow-iw)/2:(oh-ih)/2 -f image2pipe -c:v mjpeg -q:v 4 -", false));
                return p ?? Bytes(it, 0, w);
            }
            catch { return null; }
        }
        // For files that are not pictures: their own bytes, drawn as light.
        public static BitmapSource Bytes(Item it, double part, int w)
        {
            try
            {
                int h = w * 9 / 16, cols = 27, rows = 15; var b = new byte[cols * rows]; int n;
                using (var f = new System.IO.FileStream(it.Path, System.IO.FileMode.Open, System.IO.FileAccess.Read, System.IO.FileShare.ReadWrite | System.IO.FileShare.Delete)) { f.Position = (long)(Math.Max(0, f.Length - b.Length) * part); n = f.Read(b, 0, b.Length); }
                var px = new int[w * h]; double cw = w / (double)cols, ch = h / (double)rows;
                for (int y = 0; y < h; y++) for (int x = 0; x < w; x++)
                {
                    int c = (int)(x / cw), r = (int)(y / ch), i = r * cols + c; double v = n == 0 ? 0 : b[i % n] / 255.0; bool gap = x - c * cw > cw * 0.78 || y - r * ch > ch * 0.78;
                    double a = gap || v < 0.05 ? 0 : 0.12 + v * v * 0.8; int R = 10, G = 20, B = 36; int TR = v > 0.93 ? 235 : 77, TG = v > 0.93 ? 244 : 164, TB = 250;
                    px[y * w + x] = (int)(R + (TR - R) * a) << 16 | (int)(G + (TG - G) * a) << 8 | (int)(B + (TB - B) * a);
                }
                var s = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgr32, null, px, w * 4); s.Freeze(); return s;
            }
            catch { return null; }
        }
    }
}
