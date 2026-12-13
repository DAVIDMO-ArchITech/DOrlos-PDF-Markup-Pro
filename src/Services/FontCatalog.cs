using System.Collections.Concurrent;
using System.Text.Json;
using System.Windows.Media;

namespace PdfMarkupPro.Services;

/// <summary>One choice in the font list.</summary>
public sealed class FontEntry
{
    public required string Key { get; init; }          // std:Helvetica, b:Roboto, sys:Arial, doc:MyriadPro-Regular
    public required string Name { get; init; }         // what the list shows
    public required string Group { get; init; }
    public required FontFamily Wpf { get; init; }      // used to draw the name and the live text editor
    public string Note { get; init; } = "";            // e.g. "Stands in for Myriad"
    public bool IsIconSet { get; init; }               // picking it opens the icon picker
    public string IconSet { get; init; } = "";
    public bool HasBold { get; init; } = true;
    public bool HasItalic { get; init; } = true;
    public override string ToString() => Name;
}

/// <summary>A font found in the open PDF and the font that stands in for it.</summary>
public sealed record DocFont(string PdfName, FontEntry Match, string How);

/// <summary>
/// All fonts the app can write with, in groups: the PDF's own fonts, the 14 standard PDF fonts (nothing embedded),
/// bundled matching fonts, signature fonts, barcodes, Windows fonts, and icon sets.
/// </summary>
public static class FontCatalog
{
    public const string GDoc = "In this document", GStandard = "Standard PDF fonts (no embedding)", GMatch = "Matching fonts (bundled)",
        GScript = "Signature & handwriting", GBarcode = "Barcodes", GSystem = "Windows fonts", GIcons = "Icons & symbols";

    sealed record Bundled(string Family, string Category, string[] Matches, Dictionary<string, string> Files, string License);
    sealed record SysFace(string Path, int FaceIndex);
    sealed record SysFont(string Name, Dictionary<string, SysFace> Faces);

    static readonly Dictionary<string, Bundled> bundled = new(StringComparer.OrdinalIgnoreCase);
    static readonly Dictionary<string, SysFont> system = new(StringComparer.OrdinalIgnoreCase);
    static readonly ConcurrentDictionary<string, byte[]> dataCache = new();
    static readonly List<FontEntry> entries = [];
    static readonly Dictionary<string, FontEntry> byKey = new(StringComparer.OrdinalIgnoreCase);
    static Task? loading;

    public static IReadOnlyList<FontEntry> All { get { EnsureLoaded(); return entries; } }

    public static Task LoadAsync() => loading ??= Task.Run(LoadCore);
    static void EnsureLoaded() => LoadAsync().Wait();

    // Windows fonts that hold symbols rather than letters: listed with the icons.
    static readonly string[] SymbolFonts = ["Segoe Fluent Icons", "Segoe MDL2 Assets", "Segoe UI Symbol", "Segoe UI Emoji", "Wingdings", "Wingdings 2", "Wingdings 3", "Webdings", "Symbol", "Marlett", "HoloLens MDL2 Assets", "MT Extra"];

    static void LoadCore()
    {
        // bundled fonts
        using (var s = typeof(FontCatalog).Assembly.GetManifestResourceStream("fonts.json"))
        {
            if (s != null)
            {
                using var json = JsonDocument.Parse(s);
                foreach (var f in json.RootElement.GetProperty("families").EnumerateArray())
                {
                    var files = f.GetProperty("files").EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString()!);
                    var b = new Bundled(f.GetProperty("family").GetString()!, f.GetProperty("category").GetString()!,
                        f.GetProperty("matches").EnumerateArray().Select(m => m.GetString()!).ToArray(), files, f.GetProperty("license").GetString()!);
                    bundled[b.Family] = b;
                }
            }
        }

        // Windows fonts: find the file behind each style
        foreach (var fam in Fonts.SystemFontFamilies)
        {
            try
            {
                var name = fam.FamilyNames.TryGetValue(System.Windows.Markup.XmlLanguage.GetLanguage("en-us"), out var n) ? n : fam.Source;
                if (name.StartsWith("Global ", StringComparison.Ordinal) || name.StartsWith('@')) continue;
                var faces = new Dictionary<string, SysFace>();
                bool restricted = false;
                foreach (var tf in fam.GetTypefaces())
                {
                    if (tf.Stretch != FontStretches.Normal || !tf.TryGetGlyphTypeface(out var gt)) continue;
                    if (gt.EmbeddingRights is FontEmbeddingRight.RestrictedLicense) { restricted = true; continue; }
                    var path = gt.FontUri.IsFile ? gt.FontUri.LocalPath : null;
                    if (path == null || path.EndsWith(".otf", StringComparison.OrdinalIgnoreCase)) continue;
                    int faceIndex = 0;
                    if (gt.FontUri.Fragment is { Length: > 1 } frag && int.TryParse(frag.TrimStart('#'), out var fi)) faceIndex = fi;
                    string style = StyleKey(tf.Weight.ToOpenTypeWeight() >= 600, tf.Style != FontStyles.Normal);
                    if (tf.Weight.ToOpenTypeWeight() is >= 300 and <= 500 or >= 600 and <= 800)
                    {
                        // prefer the face closest to 400 / 700
                        int want = style.StartsWith('b') ? 700 : 400;
                        if (!faces.TryGetValue(style, out var have) || Math.Abs(tf.Weight.ToOpenTypeWeight() - want) < 50)
                            faces[style] = new SysFace(path, faceIndex);
                    }
                }
                if (faces.ContainsKey("regular") || (faces.Count > 0 && !restricted))
                    system[name] = new SysFont(name, faces);
            }
            catch { /* a broken font file must never stop the app */ }
        }

        var list = new List<FontEntry>();
        // standard 14
        foreach (var (name, wpf) in new[] { ("Helvetica", "Arial"), ("Times", "Times New Roman"), ("Courier", "Courier New") })
            list.Add(new FontEntry { Key = "std:" + name, Name = name, Group = GStandard, Wpf = new FontFamily(wpf), Note = "Built into every PDF reader. Latin letters only." });
        // bundled, by category
        foreach (var b in bundled.Values.OrderBy(b => b.Category switch { "Script" => 1, "Barcode" => 2, _ => 0 }).ThenBy(b => b.Family))
        {
            var group = b.Category switch { "Script" => GScript, "Barcode" => GBarcode, _ => GMatch };
            var folder = Path.GetDirectoryName(b.Files.Values.First())!.Replace('\\', '/');
            list.Add(new FontEntry
            {
                Key = "b:" + b.Family, Name = b.Family, Group = group,
                Wpf = new FontFamily(new Uri("pack://application:,,,/"), $"./Fonts/{folder}/#{b.Family}"),
                Note = b.Matches.Length > 0 ? "Close match for " + string.Join(", ", b.Matches.Take(3).Select(Pretty)) : "",
                HasBold = b.Files.ContainsKey("bold"), HasItalic = b.Files.ContainsKey("italic"),
            });
        }
        // Windows fonts
        foreach (var f in system.Values.Where(f => f.Faces.ContainsKey("regular")).OrderBy(f => f.Name))
        {
            if (SymbolFonts.Contains(f.Name, StringComparer.OrdinalIgnoreCase)) continue;
            list.Add(new FontEntry { Key = "sys:" + f.Name, Name = f.Name, Group = GSystem, Wpf = new FontFamily(f.Name), HasBold = f.Faces.ContainsKey("bold"), HasItalic = f.Faces.ContainsKey("italic") });
        }
        // icon sets (bundled and Windows symbol fonts)
        foreach (var set in IconCatalog.Sets)
            list.Add(new FontEntry { Key = "icon:" + set.Key, Name = set.Title, Group = GIcons, Wpf = set.Family, IsIconSet = true, IconSet = set.Key, Note = set.Note });

        lock (entries)
        {
            entries.Clear(); entries.AddRange(list);
            byKey.Clear(); foreach (var e in list) byKey[e.Key] = e;
        }
    }

    static string Pretty(string m) => m switch
    {
        "myriad" or "myriadpro" => "Myriad", "minion" or "minionpro" => "Minion", "garamond" => "Garamond", "futura" => "Futura",
        "helveticaneue" => "Helvetica Neue", "gillsans" => "Gill Sans", "avenir" => "Avenir", "gotham" => "Gotham",
        _ => System.Globalization.CultureInfo.InvariantCulture.TextInfo.ToTitleCase(m),
    };

    public static string StyleKey(bool bold, bool italic) => (bold, italic) switch { (true, true) => "bolditalic", (true, false) => "bold", (false, true) => "italic", _ => "regular" };

    public static FontEntry? Find(string key)
    {
        EnsureLoaded();
        var k = key.Split('|')[0];
        lock (entries) return byKey.TryGetValue(k, out var e) ? e : null;
    }

    public static FontEntry Default => Find("sys:Arial") ?? Find("std:Helvetica")!;

    /// <summary>A key that also carries bold/italic, as stored in markups.</summary>
    public static string StyledKey(FontEntry e, bool bold, bool italic) => e.Key + (bold || italic ? "|" + (bold ? "b" : "") + (italic ? "i" : "") : "");

    /// <summary>Turns a stored key back into something the PDF engine can write with.</summary>
    public static PdfFontSpec? Resolve(string styledKey)
    {
        var parts = styledKey.Split('|');
        bool bold = parts.Length > 1 && parts[1].Contains('b'), italic = parts.Length > 1 && parts[1].Contains('i');
        var e = Find(parts[0]);
        return e == null ? null : Spec(e, bold, italic);
    }

    /// <summary>The font to write with for a list entry and style.</summary>
    public static PdfFontSpec Spec(FontEntry e, bool bold, bool italic)
    {
        var style = StyleKey(bold, italic);
        var key = e.Key + "|" + style;
        switch (e.Key[..e.Key.IndexOf(':')])
        {
            case "std":
            {
                var name = e.Name switch
                {
                    "Times" => (bold, italic) switch { (true, true) => "Times-BoldItalic", (true, false) => "Times-Bold", (false, true) => "Times-Italic", _ => "Times-Roman" },
                    var n => n + (bold || italic ? "-" + (bold ? "Bold" : "") + (italic ? "Oblique" : "") : ""),
                };
                return new PdfFontSpec { Key = key, Standard = name };
            }
            case "b":
            {
                var b = bundled[e.Name];
                var (file, fakeB, fakeI) = PickFace(b.Files, style);
                return new PdfFontSpec { Key = key, Data = () => dataCache.GetOrAdd("b:" + file, _ => ReadResource("Fonts/" + file)), FakeBold = fakeB, FakeItalic = fakeI };
            }
            case "sys":
            {
                var f = system[e.Name];
                var (face, fakeB, fakeI) = PickFace(f.Faces, style);
                return new PdfFontSpec { Key = key, Data = () => dataCache.GetOrAdd($"s:{face.Path}#{face.FaceIndex}", _ => ReadFace(face)), FakeBold = fakeB, FakeItalic = fakeI };
            }
            default:
                return Spec(Default, bold, italic);
        }
    }

    static (T Item, bool FakeBold, bool FakeItalic) PickFace<T>(Dictionary<string, T> faces, string style)
    {
        if (faces.TryGetValue(style, out var f)) return (f, false, false);
        bool wantB = style.StartsWith('b'), wantI = style.EndsWith("italic");
        if (wantB && wantI && faces.TryGetValue("bold", out f)) return (f, false, true);
        if (wantB && wantI && faces.TryGetValue("italic", out f)) return (f, true, false);
        var reg = faces.TryGetValue("regular", out f) ? f : faces.Values.First();
        return (reg, wantB, wantI);
    }

    static byte[] ReadResource(string path)
    {
        var info = Application.GetResourceStream(new Uri("pack://application:,,,/" + path)) ?? throw new FileNotFoundException(path);
        using var s = info.Stream;
        using var ms = new MemoryStream();
        s.CopyTo(ms);
        return ms.ToArray();
    }

    static byte[] ReadFace(SysFace face)
    {
        var bytes = File.ReadAllBytes(face.Path);
        return bytes.Length > 4 && bytes[0] == 't' && bytes[1] == 't' && bytes[2] == 'c' && bytes[3] == 'f' ? ExtractFromCollection(bytes, face.FaceIndex) : bytes;
    }

    /// <summary>Copies one font out of a .ttc collection into a standalone TrueType file.</summary>
    public static byte[] ExtractFromCollection(byte[] ttc, int index)
    {
        static uint U32(byte[] b, int o) => (uint)(b[o] << 24 | b[o + 1] << 16 | b[o + 2] << 8 | b[o + 3]);
        static ushort U16(byte[] b, int o) => (ushort)(b[o] << 8 | b[o + 1]);
        int count = (int)U32(ttc, 8);
        if (index < 0 || index >= count) index = 0;
        int off = (int)U32(ttc, 12 + 4 * index);
        int numTables = U16(ttc, off + 4);
        int headerLen = 12 + 16 * numTables;
        var tables = new List<(byte[] Rec, int Off, int Len)>();
        for (int i = 0; i < numTables; i++)
        {
            int r = off + 12 + 16 * i;
            tables.Add((ttc[r..(r + 16)], (int)U32(ttc, r + 8), (int)U32(ttc, r + 12)));
        }
        using var ms = new MemoryStream();
        ms.Write(ttc, off, 12);
        int pos = headerLen;
        var newOffsets = new List<int>();
        foreach (var t in tables) { newOffsets.Add(pos); pos += (t.Len + 3) & ~3; }
        for (int i = 0; i < tables.Count; i++)
        {
            var rec = (byte[])tables[i].Rec.Clone();
            int o = newOffsets[i];
            rec[8] = (byte)(o >> 24); rec[9] = (byte)(o >> 16); rec[10] = (byte)(o >> 8); rec[11] = (byte)o;
            ms.Write(rec);
        }
        foreach (var t in tables)
        {
            ms.Write(ttc, t.Off, t.Len);
            for (int p = t.Len; (p & 3) != 0; p++) ms.WriteByte(0);
        }
        return ms.ToArray();
    }

    // ── matching a PDF font to one we can write with ────────────────────────

    /// <summary>Lower-case, no spaces/hyphens/commas, style words and foundry suffixes removed.</summary>
    public static string Normalize(string pdfName, out bool bold, out bool italic)
    {
        var n = PdfDoc.StripSubset(pdfName);
        var lower = n.ToLowerInvariant();
        bold = lower.Contains("bold") || lower.Contains("black") || lower.Contains("heavy") || lower.Contains("semibold") || lower.Contains("demi");
        italic = lower.Contains("italic") || lower.Contains("oblique") || lower.EndsWith("it") || lower.Contains("-it");
        // cut the style part: "Arial-BoldMT" -> "arial", "TimesNewRoman,Bold" -> "timesnewroman"
        int cut = n.IndexOfAny(['-', ',']);
        var family = (cut > 0 ? n[..cut] : n).ToLowerInvariant().Replace(" ", "").Replace("_", "");
        foreach (var suffix in new[] { "psmt", "mt", "ps", "std", "pro", "lt", "com", "bt", "regular", "roman", "bold", "italic", "oblique" })
            if (family.Length > suffix.Length + 2 && family.EndsWith(suffix)) family = family[..^suffix.Length];
        return family;
    }

    static readonly Dictionary<string, string> SystemAliases = new()
    {
        ["helvetica"] = "Arial", ["arial"] = "Arial", ["arialunicode"] = "Arial", ["univers"] = "Arial", ["nimbussans"] = "Arial", ["liberationsans"] = "Arial", ["arimo"] = "Arial",
        ["times"] = "Times New Roman", ["timesnewroman"] = "Times New Roman", ["timesroman"] = "Times New Roman", ["nimbusroman"] = "Times New Roman", ["liberationserif"] = "Times New Roman", ["tinos"] = "Times New Roman",
        ["courier"] = "Courier New", ["couriernew"] = "Courier New", ["nimbusmono"] = "Courier New", ["liberationmono"] = "Courier New", ["cousine"] = "Courier New",
        ["calibri"] = "Calibri", ["carlito"] = "Calibri", ["cambria"] = "Cambria", ["caladea"] = "Cambria", ["candara"] = "Candara", ["consolas"] = "Consolas",
        ["constantia"] = "Constantia", ["corbel"] = "Corbel", ["georgia"] = "Georgia", ["gelasio"] = "Georgia", ["verdana"] = "Verdana", ["tahoma"] = "Tahoma",
        ["trebuchet"] = "Trebuchet MS", ["trebuchetms"] = "Trebuchet MS", ["segoeui"] = "Segoe UI", ["segoe"] = "Segoe UI", ["lucidaconsole"] = "Lucida Console",
        ["lucidasans"] = "Lucida Sans Unicode", ["lucidagrande"] = "Lucida Sans Unicode", ["palatino"] = "Palatino Linotype", ["palatinolinotype"] = "Palatino Linotype",
        ["bookantiqua"] = "Palatino Linotype", ["pagella"] = "Palatino Linotype", ["microsoftsansserif"] = "Microsoft Sans Serif", ["mssansserif"] = "Microsoft Sans Serif",
        ["comicsans"] = "Comic Sans MS", ["comicsansms"] = "Comic Sans MS", ["impact"] = "Impact", ["franklingothicmedium"] = "Franklin Gothic Medium",
        ["din"] = "Bahnschrift", ["dinpro"] = "Bahnschrift", ["dinnext"] = "Bahnschrift", ["din1451"] = "Bahnschrift", ["dinot"] = "Bahnschrift", ["bahnschrift"] = "Bahnschrift",
        ["sitka"] = "Sitka Text", ["sylfaen"] = "Sylfaen", ["gabriola"] = "Gabriola", ["inkfree"] = "Ink Free", ["javanesetext"] = "Javanese Text",
        ["msgothic"] = "MS Gothic", ["msmincho"] = "MS Mincho", ["simsun"] = "SimSun", ["simhei"] = "SimHei", ["malgungothic"] = "Malgun Gothic", ["yugothic"] = "Yu Gothic",
        ["microsoftyahei"] = "Microsoft YaHei", ["mingliu"] = "MingLiU", ["batang"] = "Batang", ["gulim"] = "Gulim",
    };

    /// <summary>Finds the best font we have for a font name found in a PDF, and says how it was chosen.</summary>
    public static (FontEntry Entry, string How) Match(string pdfName)
    {
        EnsureLoaded();
        var fam = Normalize(pdfName, out _, out _);
        var shown = PdfDoc.StripSubset(pdfName);
        // the same font installed on this PC
        foreach (var f in system.Keys)
            if (string.Equals(f.Replace(" ", ""), fam, StringComparison.OrdinalIgnoreCase) && Find("sys:" + f) is { } same)
                return (same, "installed on this PC");
        if (SystemAliases.TryGetValue(fam, out var alias) && Find("sys:" + alias) is { } a)
            return (a, alias.Equals(shown, StringComparison.OrdinalIgnoreCase) ? "installed on this PC" : $"same shape and spacing, from Windows");
        foreach (var b in bundled.Values)
        {
            if (b.Family.Replace(" ", "").Equals(fam, StringComparison.OrdinalIgnoreCase) || b.Matches.Contains(fam))
                return (Find("b:" + b.Family)!, b.Family.Replace(" ", "").Equals(fam, StringComparison.OrdinalIgnoreCase) ? "bundled" : "closest bundled match");
        }
        // partial names: "MyriadProCond" -> myriad...
        foreach (var b in bundled.Values)
            foreach (var m in b.Matches)
                if (m.Length >= 5 && fam.StartsWith(m)) return (Find("b:" + b.Family)!, "closest bundled match");
        foreach (var (k, v) in SystemAliases)
            if (k.Length >= 5 && fam.StartsWith(k) && Find("sys:" + v) is { } p) return (p, "closest Windows match");
        // by look
        var lower = fam;
        if (lower.Contains("mono") || lower.Contains("code") || lower.Contains("courier") || lower.Contains("typewriter")) return (Find("sys:Courier New") ?? Default, "similar style");
        if (lower.Contains("serif") && !lower.Contains("sans") || lower.Contains("roman") || lower.Contains("book") || lower.Contains("garamond") || lower.Contains("times"))
            return (Find("sys:Times New Roman") ?? Default, "similar style");
        if (lower.Contains("script") || lower.Contains("hand")) return (Find("b:Dancing Script") ?? Default, "similar style");
        return (Default, "similar style");
    }

    /// <summary>The fonts used in a document and their stand-ins (for the font list and the status bar).</summary>
    public static List<DocFont> DocumentFonts(PdfDoc doc, IEnumerable<int> pages)
    {
        var seen = new Dictionary<string, DocFont>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in pages)
            foreach (var o in doc.GetObjects(p))
                if (o.Kind == ObjKind.Text && o.Font.Length > 0 && !seen.ContainsKey(o.Font))
                {
                    var (e, how) = Match(o.Font);
                    seen[o.Font] = new DocFont(o.Font, e, how);
                }
        return seen.Values.OrderBy(d => d.PdfName).ToList();
    }

    /// <summary>True when every character can be written with the font (standard fonts only know Latin-1).</summary>
    public static bool Covers(FontEntry e, string text)
    {
        if (e.Key.StartsWith("std:")) return text.All(c => c < 256 || "€‚ƒ„…†‡ˆ‰Š‹ŒŽ‘’“”•–—˜™š›œžŸ".Contains(c));
        try
        {
            var tf = new Typeface(e.Wpf, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
            if (!tf.TryGetGlyphTypeface(out var gt)) return true;
            return text.Where(c => !char.IsWhiteSpace(c) && !char.IsSurrogate(c)).All(c => gt.CharacterToGlyphMap.ContainsKey(c));
        }
        catch { return true; }
    }
}
