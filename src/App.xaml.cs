using System.Windows.Threading;
using PdfMarkupPro.Services;
using PdfMarkupPro.Views;

namespace PdfMarkupPro;

public partial class App : Application
{
    public const string AppName = "D.Orlo's PDF Markup Pro";
    static readonly string LogPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DOrlosPdfMarkupPro", "errors.log");

    protected override void OnStartup(StartupEventArgs e)
    {
        DispatcherUnhandledException += OnUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += (_, a) => Log(a.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, a) => { Log(a.Exception); a.SetObserved(); };
        Settings.Load();
        ApplyTheme(Settings.Current.Theme);
        // the PDF engine asks the app for fonts and icon outlines when it draws markups
        PdfDoc.FontResolver = FontCatalog.Resolve;
        PdfDoc.GlyphResolver = IconCatalog.Outline;
        base.OnStartup(e);
        ShutdownMode = ShutdownMode.OnMainWindowClose;
        var shots = Array.IndexOf(e.Args, "--shots");
        if (shots >= 0)
        {
            _ = Screenshots.Run(e.Args.Skip(shots + 1).ToArray());
            return;
        }
        MainWindow = new MainWindow();
        MainWindow.Show();
    }

    public static void ApplyTheme(string theme)
    {
#pragma warning disable WPF0001
        Current.ThemeMode = theme switch { "Light" => ThemeMode.Light, "Dark" => ThemeMode.Dark, _ => ThemeMode.System };
#pragma warning restore WPF0001
    }

    void OnUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Log(e.Exception);
        Dialogs.Warn(MainWindow, $"Something went wrong, but your document is safe (nothing is saved unless you save it).\n\n{e.Exception.Message}");
        e.Handled = true;
    }

    static void Log(Exception? ex)
    {
        if (ex == null) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(LogPath)!);
            File.AppendAllText(LogPath, $"{DateTime.Now:u}  {ex}\n\n");
        }
        catch { }
    }
}
