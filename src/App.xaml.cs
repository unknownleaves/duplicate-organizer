using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace DuplicateOrganizer
{
    public partial class App : Application
    {
        public static string Exe => Assembly.GetExecutingAssembly().Location;
        public static Version Version { get { var v = Assembly.GetExecutingAssembly().GetName().Version; return new Version(v.Major, v.Minor, v.Build); } }

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);
            DispatcherUnhandledException += (s, x) =>
            {
                try { Directory.CreateDirectory(Settings.Dir); File.AppendAllText(Path.Combine(Settings.Dir, "errors.txt"), DateTime.Now + "\r\n" + x.Exception + "\r\n\r\n"); } catch { }
                if (e.Args.Contains("--shots")) { Console.Error.WriteLine(x.Exception); Environment.Exit(9); }
                MessageBox.Show("Something went wrong, but your files are safe.\r\n\r\n" + x.Exception.Message, "Duplicate Organizer"); x.Handled = true;
            };
            var w = new MainWindow(); MainWindow = w;
            int i = Array.IndexOf(e.Args, "--shots"); if (i >= 0) w.Film(e.Args[i + 1], e.Args[i + 2]);
            if (e.Args.Contains("--updated")) w.ContentRendered += (s, x) => Updater.ReportStarted(Exe);
            w.Show();
        }
    }

    // A panel with two corners cut off.
    public class Cut : Decorator
    {
        static FrameworkPropertyMetadata M(object d) => new FrameworkPropertyMetadata(d, FrameworkPropertyMetadataOptions.AffectsRender);
        public static readonly DependencyProperty FillProperty = DependencyProperty.Register("Fill", typeof(Brush), typeof(Cut), M(null)), StrokeProperty = DependencyProperty.Register("Stroke", typeof(Brush), typeof(Cut), M(null)), SizeProperty = DependencyProperty.Register("Size", typeof(double), typeof(Cut), M(14.0));
        public Brush Fill { get { return (Brush)GetValue(FillProperty); } set { SetValue(FillProperty, value); } }
        public Brush Stroke { get { return (Brush)GetValue(StrokeProperty); } set { SetValue(StrokeProperty, value); } }
        public double Size { get { return (double)GetValue(SizeProperty); } set { SetValue(SizeProperty, value); } }
        protected override void OnRender(DrawingContext d)
        {
            double w = ActualWidth, h = ActualHeight, s = Size; var g = new StreamGeometry();
            using (var c = g.Open()) { c.BeginFigure(new Point(0, 0), true, true); c.PolyLineTo(new[] { new Point(w - s, 0), new Point(w, s), new Point(w, h), new Point(s, h), new Point(0, h - s) }, true, false); }
            g.Freeze(); d.DrawGeometry(Fill, Stroke == null ? null : new Pen(Stroke, 1), g);
        }
    }
}
