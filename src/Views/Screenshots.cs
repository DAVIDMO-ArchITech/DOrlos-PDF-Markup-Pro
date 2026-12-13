using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace PdfMarkupPro.Views;

/// <summary>
/// Makes the README screenshots: PdfMarkupPro.exe --shots &lt;out folder&gt; &lt;sample.pdf&gt; [dark|light]
/// Opens the sample, adds some markups and captures the window at each step. Nothing is saved.
/// </summary>
public static class Screenshots
{
    public static async Task Run(string[] args)
    {
        Services.Settings.DontSave = true;
        var outDir = args.Length > 0 ? args[0] : ".";
        var pdf = args.Length > 1 ? args[1] : null;
        if (args.Contains("dark")) App.ApplyTheme("Dark");
        else if (args.Contains("light")) App.ApplyTheme("Light");
        Directory.CreateDirectory(outDir);
        var w = new MainWindow { Width = 1440, Height = 900, WindowStartupLocation = WindowStartupLocation.CenterScreen, WindowState = WindowState.Normal };
        Application.Current.MainWindow = w;
        w.Show();
        try
        {
            await Settle(800);
            Capture(w, Path.Combine(outDir, "welcome.png"));
            if (pdf != null)
            {
                await w.OpenPath(pdf);
                await Settle(1500);
                Capture(w, Path.Combine(outDir, "open.png"));
                await w.ShotsScript(outDir);
            }
        }
        catch (Exception ex) { File.WriteAllText(Path.Combine(outDir, "shots-error.txt"), ex.ToString()); }
        foreach (var t in w.OpenDocs()) t.Doc.Dispose();
        Environment.Exit(0);
    }

    public static async Task Settle(int ms)
    {
        var end = DateTime.Now.AddMilliseconds(ms);
        while (DateTime.Now < end)
        {
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            await Task.Delay(50);
        }
    }

    public static void Capture(Window w, string path)
    {
        var el = (FrameworkElement)w.Content;
        var dpi = VisualTreeHelper.GetDpi(w);
        var rtb = new RenderTargetBitmap((int)(el.ActualWidth * dpi.DpiScaleX), (int)(el.ActualHeight * dpi.DpiScaleY), 96 * dpi.DpiScaleX, 96 * dpi.DpiScaleY, PixelFormats.Pbgra32);
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.DrawRectangle(w.Background ?? Brushes.White, null, new Rect(0, 0, el.ActualWidth, el.ActualHeight));
            dc.DrawRectangle(new VisualBrush(el), null, new Rect(0, 0, el.ActualWidth, el.ActualHeight));
        }
        rtb.Render(dv);
        File.WriteAllBytes(path, Images.ToPng(rtb));
    }
}
