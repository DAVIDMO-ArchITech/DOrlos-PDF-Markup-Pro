using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;

namespace PdfMarkupPro.Services;

/// <summary>Reads the words on scanned pages with the text recognition built into Windows (free, offline).</summary>
public static class Ocr
{
    public static string? LanguageName => OcrEngine.TryCreateFromUserProfileLanguages()?.RecognizerLanguage.DisplayName;

    public static async Task<List<(string Text, VRect Box)>> ReadPage(PdfDoc doc, int index)
    {
        var engine = OcrEngine.TryCreateFromUserProfileLanguages()
            ?? throw new InvalidOperationException("Windows has no text recognition language installed. Add one in Settings ▸ Time & language ▸ Language.");
        var g = doc.Geom(index);
        double scale = Math.Min(300 / 72.0, OcrEngine.MaxImageDimension / Math.Max(g.Width, g.Height));
        var r = await Task.Run(() => doc.Render(index, scale, annotations: false));
        using var bmp = SoftwareBitmap.CreateCopyFromBuffer(r.Pixels.AsBuffer(), BitmapPixelFormat.Bgra8, r.Width, r.Height, BitmapAlphaMode.Premultiplied);
        var result = await engine.RecognizeAsync(bmp);
        var words = new List<(string, VRect)>();
        foreach (var line in result.Lines)
            foreach (var w in line.Words)
            {
                var b = w.BoundingRect;
                words.Add((w.Text, new VRect(b.X / scale, b.Y / scale, b.Width / scale, b.Height / scale)));
            }
        return words;
    }

    /// <summary>A font for the hidden text: the built-in Helvetica (adds nothing to the file) unless the words need more.</summary>
    public static PdfFontSpec FontFor(IEnumerable<string> words)
    {
        bool latin = words.All(w => w.All(c => c < 256));
        return latin || FontCatalog.Find("sys:Arial") is not { } arial ? new PdfFontSpec { Key = "std:Helvetica", Standard = "Helvetica" } : FontCatalog.Spec(arial, false, false);
    }
}
