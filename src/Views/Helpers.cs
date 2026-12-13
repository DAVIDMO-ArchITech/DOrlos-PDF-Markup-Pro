using System.Windows.Media;
using System.Windows.Media.Imaging;
using PdfMarkupPro.Services;

namespace PdfMarkupPro.Views;

/// <summary>The ready-made stamps and their colors.</summary>
public static class Stamps
{
    public static readonly string[] Standard =
    [
        "APPROVED", "NOT APPROVED", "REVIEWED", "RECEIVED", "COMPLETED", "PAID", "FINAL", "DRAFT",
        "CONFIDENTIAL", "FOR COMMENT", "FOR REVIEW", "REJECTED", "VOID", "AS IS", "URGENT", "COPY",
    ];
    public static readonly string[] SignHere = ["SIGN HERE", "INITIAL HERE", "WITNESS"];
    public static readonly HashSet<string> WithDate = [];

    public static IEnumerable<string> All => Standard.Concat(SignHere).Concat(Settings.Current.CustomStamps);

    public static uint ColorFor(string stamp) => stamp switch
    {
        "APPROVED" or "COMPLETED" or "PAID" or "FINAL" or "RECEIVED" or "REVIEWED" => 0xFF16A34A,
        "NOT APPROVED" or "REJECTED" or "VOID" or "URGENT" or "CONFIDENTIAL" => 0xFFDC2626,
        "SIGN HERE" or "INITIAL HERE" or "WITNESS" => 0xFFD97706,
        _ => 0xFF2563EB,
    };
}

public static class Signatures
{
    /// <summary>Turns a saved signature into a markup that fills a box on the page.</summary>
    public static Markup ToMarkup(SavedSignature s, VRect r)
    {
        var m = new Markup { Kind = MarkKind.Signature, Rect = r, Color = s.Color, Width = Math.Max(1, r.H / 30), Contents = "Signature" };
        switch (s.Kind)
        {
            case "drawn":
                m.Strokes = s.Strokes.Select(st => Enumerable.Range(0, st.Length / 2).Select(i => new Pt(r.X + st[2 * i] * r.W, r.Y + st[2 * i + 1] * r.H)).ToList()).ToList();
                break;
            case "image":
                m.Image = Images.FromPng(Convert.FromBase64String(s.ImagePng));
                break;
            default:
                m.Text = s.Text;
                m.FontKey = s.FontKey.Length > 0 ? s.FontKey : "b:Dancing Script";
                break;
        }
        return m;
    }
}

public static class Images
{
    const int MaxSide = 3000;

    public static ImageData? FromFile(string path)
    {
        var bytes = File.ReadAllBytes(path);
        var bmp = Decode(bytes);
        if (bmp == null) return null;
        var data = FromBitmap(bmp);
        bool jpeg = bytes.Length > 3 && bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF;
        // a JPEG that was not shrunk goes in as-is: smaller file, no quality loss
        if (jpeg && data.Width == bmp.PixelWidth && Math.Max(bmp.PixelWidth, bmp.PixelHeight) <= MaxSide) data.Jpeg = bytes;
        return data;
    }

    public static ImageData? FromPng(byte[] bytes) => Decode(bytes) is { } b ? FromBitmap(b) : null;

    public static ImageData? FromClipboard()
    {
        try { return Clipboard.GetImage() is { } b ? FromBitmap(b) : null; }
        catch { return null; }
    }

    static BitmapSource? Decode(byte[] bytes)
    {
        try
        {
            var img = new BitmapImage();
            img.BeginInit();
            img.CacheOption = BitmapCacheOption.OnLoad;
            img.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            img.StreamSource = new MemoryStream(bytes);
            img.EndInit();
            img.Freeze();
            return img;
        }
        catch { return null; }
    }

    public static ImageData FromBitmap(BitmapSource src)
    {
        double k = Math.Min(1, (double)MaxSide / Math.Max(src.PixelWidth, src.PixelHeight));
        if (k < 1) src = new TransformedBitmap(src, new ScaleTransform(k, k));
        var conv = new FormatConvertedBitmap(src, PixelFormats.Bgra32, null, 0);
        int w = conv.PixelWidth, h = conv.PixelHeight;
        var px = new byte[w * h * 4];
        conv.CopyPixels(px, w * 4, 0);
        return new ImageData { Bgra = px, Width = w, Height = h };
    }

    public static byte[] ToPng(BitmapSource b)
    {
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(b));
        using var ms = new MemoryStream();
        enc.Save(ms);
        return ms.ToArray();
    }
}
