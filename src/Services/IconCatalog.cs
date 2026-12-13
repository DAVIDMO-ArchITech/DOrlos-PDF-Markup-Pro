using System.Collections.Concurrent;
using System.Text.Json;
using System.Windows.Media;

namespace PdfMarkupPro.Services;

public sealed record IconInfo(string Name, int Code, string Tags, string Category)
{
    public string Glyph => char.ConvertFromUtf32(Code);
}

/// <summary>A font made of pictures: bundled icon sets and the symbol fonts that come with Windows.</summary>
public sealed class IconSet
{
    public required string Key { get; init; }
    public required string Title { get; init; }
    public required FontFamily Family { get; init; }
    public required Func<GlyphTypeface?> Glyphs { get; init; }
    public string Note { get; init; } = "";
    public string License { get; init; } = "";
    public bool FromWindows { get; init; }
    Func<List<IconInfo>> load = () => [];
    List<IconInfo>? icons;
    public List<IconInfo> Icons => icons ??= load();
    public required Func<List<IconInfo>> Loader { init => load = value; }
    public override string ToString() => Title;
}

public static class IconCatalog
{
    static List<IconSet>? sets;
    static readonly ConcurrentDictionary<string, (List<PathOp>, VRect)?> outlines = new();

    static readonly (string Family, string Title)[] WindowsSymbolFonts =
    [
        ("Segoe Fluent Icons", "Segoe Fluent Icons (Windows)"), ("Segoe MDL2 Assets", "Segoe MDL2 Assets (Windows)"),
        ("Segoe UI Symbol", "Segoe UI Symbol (Windows)"), ("Segoe UI Emoji", "Emoji outlines (Windows)"),
        ("Wingdings", "Wingdings (Windows)"), ("Wingdings 2", "Wingdings 2 (Windows)"), ("Wingdings 3", "Wingdings 3 (Windows)"),
        ("Webdings", "Webdings (Windows)"), ("Symbol", "Symbol (Windows)"),
    ];

    public static IReadOnlyList<IconSet> Sets => sets ??= LoadSets();

    public static IconSet? Get(string key) => Sets.FirstOrDefault(s => s.Key == key);

    static List<IconSet> LoadSets()
    {
        var list = new List<IconSet>();
        var asm = typeof(IconCatalog).Assembly;
        string[] order = ["fontawesome-solid", "fontawesome-regular", "material", "tabler", "phosphor", "phosphor-fill", "bootstrap", "lucide"];
        foreach (var key in order)
        {
            var resName = $"icons.{key}.json";
            if (asm.GetManifestResourceInfo(resName) == null) continue;
            // read the header only now; the icon list on first use
            using var s = asm.GetManifestResourceStream(resName)!;
            using var doc = JsonDocument.Parse(s);
            var root = doc.RootElement;
            var family = root.GetProperty("family").GetString()!;
            var fontPath = root.GetProperty("font").GetString()!;
            var uri = new Uri("pack://application:,,,/Fonts/" + fontPath);
            GlyphTypeface? gt = null;
            list.Add(new IconSet
            {
                Key = key, Title = root.GetProperty("title").GetString()!,
                Family = new FontFamily(new Uri("pack://application:,,,/"), $"./Fonts/icons/#{family}"),
                Glyphs = () => gt ??= TryGlyphs(uri),
                Note = root.GetProperty("note").GetString() is { Length: > 0 } n ? n : $"{root.GetProperty("license").GetString()} licence",
                License = root.GetProperty("license").GetString()!,
                Loader = () => ReadIcons(resName),
            });
        }
        foreach (var (fam, title) in WindowsSymbolFonts)
        {
            var family = new FontFamily(fam);
            var tf = new Typeface(family, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
            if (!tf.TryGetGlyphTypeface(out var gt) || !string.Equals(family.Source, fam, StringComparison.OrdinalIgnoreCase)) continue;
            if (!Fonts.SystemFontFamilies.Any(f => string.Equals(f.Source, fam, StringComparison.OrdinalIgnoreCase))) continue;
            list.Add(new IconSet
            {
                Key = "win:" + fam, Title = title, Family = family, Glyphs = () => gt, FromWindows = true, Note = "Comes with Windows",
                Loader = () => gt.CharacterToGlyphMap.Keys.Where(c => c > 0x20 && !(c >= 0x7F && c < 0xA0) && !char.IsWhiteSpace((char)Math.Min(c, 0xFFFF)))
                    .OrderBy(c => c).Select(c => new IconInfo($"U+{c:X4}", c, "", "")).ToList(),
            });
        }
        return list;
    }

    static GlyphTypeface? TryGlyphs(Uri uri)
    {
        try { return new GlyphTypeface(uri); }
        catch
        {
            // some systems refuse pack URIs here: copy the font to a temp file once
            try
            {
                var info = Application.GetResourceStream(uri);
                if (info == null) return null;
                var tmp = Path.Combine(Path.GetTempPath(), "DOrlosPdfMarkupPro", Path.GetFileName(uri.LocalPath));
                Directory.CreateDirectory(Path.GetDirectoryName(tmp)!);
                using (var f = File.Create(tmp)) info.Stream.CopyTo(f);
                return new GlyphTypeface(new Uri(tmp));
            }
            catch { return null; }
        }
    }

    static List<IconInfo> ReadIcons(string resName)
    {
        using var s = typeof(IconCatalog).Assembly.GetManifestResourceStream(resName)!;
        using var doc = JsonDocument.Parse(s);
        var list = new List<IconInfo>();
        foreach (var i in doc.RootElement.GetProperty("icons").EnumerateArray())
            list.Add(new IconInfo(i[0].GetString()!, i[1].GetInt32(), i[2].GetString() ?? "", i[3].GetString() ?? ""));
        return list;
    }

    /// <summary>Icons whose name, tags or category contain every word typed.</summary>
    public static IEnumerable<IconInfo> Search(IconSet set, string query, string category = "")
    {
        var words = query.ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        foreach (var i in set.Icons)
        {
            if (category.Length > 0 && i.Category != category) continue;
            if (words.Length == 0) { yield return i; continue; }
            var hay = (i.Name + " " + i.Tags + " " + i.Category).ToLowerInvariant();
            if (words.All(hay.Contains)) yield return i;
        }
    }

    /// <summary>The outline of one icon, in em units with y down, for drawing it into the PDF as shapes.</summary>
    public static (List<PathOp> Ops, VRect Box)? Outline(string fontKey, string text)
    {
        var setKey = fontKey.StartsWith("icon:") ? fontKey[5..] : fontKey;
        return outlines.GetOrAdd(setKey + "\u0001" + text, _ =>
        {
            var set = Get(setKey);
            var gt = set?.Glyphs();
            if (gt == null || text.Length == 0) return null;
            int cp = char.ConvertToUtf32(text, 0);
            if (!gt.CharacterToGlyphMap.TryGetValue(cp, out var gi)) return null;
            var geo = gt.GetGlyphOutline(gi, 1000, 1000);
            return ToOps(geo, 1000);
        });
    }

    /// <summary>Turns a WPF geometry into move/line/curve steps (quadratic curves become cubic).</summary>
    public static (List<PathOp>, VRect)? ToOps(Geometry geo, double em)
    {
        var pg = PathGeometry.CreateFromGeometry(geo);
        var ops = new List<PathOp>();
        double k = 1.0 / em;
        foreach (var fig in pg.Figures)
        {
            var cur = fig.StartPoint;
            ops.Add(new PathOp(PathVerb.Move, cur.X * k, cur.Y * k));
            foreach (var seg in fig.Segments)
            {
                switch (seg)
                {
                    case LineSegment l: cur = l.Point; ops.Add(new PathOp(PathVerb.Line, cur.X * k, cur.Y * k)); break;
                    case PolyLineSegment pl: foreach (var p in pl.Points) { cur = p; ops.Add(new PathOp(PathVerb.Line, p.X * k, p.Y * k)); } break;
                    case BezierSegment b: ops.Add(new PathOp(PathVerb.Cubic, b.Point1.X * k, b.Point1.Y * k, b.Point2.X * k, b.Point2.Y * k, b.Point3.X * k, b.Point3.Y * k)); cur = b.Point3; break;
                    case PolyBezierSegment pb:
                        for (int i = 0; i + 2 < pb.Points.Count; i += 3)
                        {
                            ops.Add(new PathOp(PathVerb.Cubic, pb.Points[i].X * k, pb.Points[i].Y * k, pb.Points[i + 1].X * k, pb.Points[i + 1].Y * k, pb.Points[i + 2].X * k, pb.Points[i + 2].Y * k));
                            cur = pb.Points[i + 2];
                        }
                        break;
                    case QuadraticBezierSegment q: Quad(ops, ref cur, q.Point1, q.Point2, k); break;
                    case PolyQuadraticBezierSegment pq:
                        for (int i = 0; i + 1 < pq.Points.Count; i += 2) Quad(ops, ref cur, pq.Points[i], pq.Points[i + 1], k);
                        break;
                    case ArcSegment:
                        foreach (var f2 in PathGeometry.CreateFromGeometry(new PathGeometry([new PathFigure(cur, [seg], false)])).GetFlattenedPathGeometry().Figures)
                            foreach (var s2 in f2.Segments.OfType<PolyLineSegment>())
                                foreach (var p in s2.Points) { cur = p; ops.Add(new PathOp(PathVerb.Line, p.X * k, p.Y * k)); }
                        break;
                }
            }
            if (fig.IsClosed) ops.Add(new PathOp(PathVerb.Close));
        }
        var b2 = pg.Bounds;
        if (ops.Count == 0 || b2.IsEmpty) return null;
        return (ops, new VRect(b2.X * k, b2.Y * k, b2.Width * k, b2.Height * k));
    }

    static void Quad(List<PathOp> ops, ref Point cur, Point c, Point end, double k)
    {
        var c1 = new Point(cur.X + 2.0 / 3 * (c.X - cur.X), cur.Y + 2.0 / 3 * (c.Y - cur.Y));
        var c2 = new Point(end.X + 2.0 / 3 * (c.X - end.X), end.Y + 2.0 / 3 * (c.Y - end.Y));
        ops.Add(new PathOp(PathVerb.Cubic, c1.X * k, c1.Y * k, c2.X * k, c2.Y * k, end.X * k, end.Y * k));
        cur = end;
    }
}
