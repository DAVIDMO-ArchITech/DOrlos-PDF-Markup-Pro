using System.Runtime.InteropServices;
using System.Text;

namespace PdfMarkupPro.Pdf;

public enum ObjKind { Unknown = 0, Text = 1, Path = 2, Image = 3, Shading = 4, Group = 5 }

/// <summary>One drawing on a page (text run, line art, picture…), in view space.</summary>
public sealed class ObjInfo
{
    public int Index;
    public ObjKind Kind;
    public VRect Bounds;
    // text only
    public string Text = "";
    public string Font = "";       // base font name as stored in the PDF (subset tag removed)
    public double Size;            // font size as seen on the page
    public double RawSize;         // the font size number in the PDF
    public uint Argb = 0xFF000000;
    public bool Bold, Italic, Embedded, Invisible;
    public Affine Matrix;          // PDF space
    public double OX, OY;          // baseline origin, view space
    public double DirX = 1, DirY;  // reading direction, view space
}

/// <summary>Text runs that sit on one baseline next to each other: what a person sees as one line.</summary>
public sealed class TextLine
{
    public List<ObjInfo> Objs = [];
    public VRect Bounds;
    public string Text = "";
    public ObjInfo First => Objs[0];
    public string Font => First.Font;
    public double Size => First.Size;
    public uint Argb => First.Argb;
    public bool Bold => First.Bold;
    public bool Italic => First.Italic;
}

/// <summary>A font to write new text with. Exactly one of Standard, Data or UseOriginal applies.</summary>
public sealed class PdfFontSpec
{
    public required string Key;            // cache key, unique per file and style
    public string? Standard;               // one of the 14 standard PDF fonts (nothing embedded)
    public Func<byte[]>? Data;             // TrueType/OpenType bytes to embed
    public bool UseOriginal;               // reuse the font of the text being replaced
    public bool FakeBold, FakeItalic;      // when the family has no real bold/italic file
    public PdfFontSpec? Fallback;          // used when UseOriginal turns out not to have the letters
}

public sealed class ImageData
{
    public required byte[] Bgra; public required int Width, Height;
    public byte[]? Jpeg;                   // original JPEG bytes, embedded as-is (small files)
}

public sealed class RedactResult { public int TextRemoved, ImagesCleared, ShapesRemoved, MarkupsRemoved, Skipped; }

public enum TextEditResult { KeptOriginalFont, Replaced, Covered }

/// <summary>Thrown (and the change rolled back) when an edit would have changed other content on the page.</summary>
public sealed class UnsafeEditException(int page = -1) : Exception("This change would have altered other content on the page.")
{
    public int Page { get; } = page;
}

public sealed partial class PdfDoc
{
    readonly Dictionary<string, IntPtr> fontCache = [];

    // ── reading objects ─────────────────────────────────────────────────────

    public List<ObjInfo> GetObjects(int index)
    {
        lock (Pdfium.Lock)
        {
            var g = Geom(index);
            return WithPage(index, page => ReadObjects(page, g));
        }
    }

    static unsafe List<ObjInfo> ReadObjects(IntPtr page, PageGeom g)
    {
        var list = new List<ObjInfo>();
        var tp = Native.FPDFText_LoadPage(page);
        try
        {
            int n = Native.FPDFPage_CountObjects(page);
            var buf = new char[512];
            var nameBuf = new byte[256];
            for (int i = 0; i < n; i++)
            {
                var obj = Native.FPDFPage_GetObject(page, i);
                var o = new ObjInfo { Index = i, Kind = (ObjKind)Native.FPDFPageObj_GetType(obj) };
                if (Native.FPDFPageObj_GetBounds(obj, out var l, out var b, out var r, out var t) != 0)
                    o.Bounds = g.ToViewRect(l, b, r, t);
                if (Native.FPDFPageObj_GetMatrix(obj, out var m) != 0) o.Matrix = Affine.From(m);
                if (o.Kind == ObjKind.Text)
                {
                    uint len = Native.FPDFTextObj_GetText(obj, tp, null, 0);
                    if (len > 2)
                    {
                        if (buf.Length < len / 2) buf = new char[len / 2];
                        fixed (char* p = buf) Native.FPDFTextObj_GetText(obj, tp, p, len);
                        o.Text = new string(buf, 0, (int)(len / 2) - 1).Replace('\u00A0', ' ');
                    }
                    Native.FPDFTextObj_GetFontSize(obj, out var fs);
                    o.RawSize = fs;
                    double vscale = Math.Sqrt(o.Matrix.C * o.Matrix.C + o.Matrix.D * o.Matrix.D);
                    o.Size = fs * (vscale > 0 ? vscale : 1);
                    if (Native.FPDFPageObj_GetFillColor(obj, out var cr, out var cg, out var cb, out var ca) != 0)
                        o.Argb = (ca << 24) | (cr << 16) | (cg << 8) | cb;
                    o.Invisible = Native.FPDFTextObj_GetTextRenderMode(obj) == 3;
                    var font = Native.FPDFTextObj_GetFont(obj);
                    if (font != IntPtr.Zero)
                    {
                        fixed (byte* nb = nameBuf)
                        {
                            nuint nl = 0;
                            try { nl = Native.FPDFFont_GetBaseFontName(font, nb, (nuint)nameBuf.Length); } catch (EntryPointNotFoundException) { }
                            if (nl > 1) o.Font = StripSubset(Encoding.UTF8.GetString(nameBuf, 0, (int)Math.Min(nl - 1, (nuint)nameBuf.Length)));
                        }
                        o.Embedded = Native.FPDFFont_GetIsEmbedded(font) == 1;
                        int flags = Native.FPDFFont_GetFlags(font);
                        int weight = Native.FPDFFont_GetWeight(font);
                        Native.FPDFFont_GetItalicAngle(font, out var ang);
                        var lower = o.Font.ToLowerInvariant();
                        o.Bold = weight >= 600 || lower.Contains("bold") || lower.Contains("black") || lower.Contains("heavy") || (flags & 0x40000) != 0;
                        o.Italic = ang != 0 || (flags & 64) != 0 || lower.Contains("italic") || lower.Contains("oblique");
                    }
                    (o.OX, o.OY) = g.ToView(o.Matrix.E, o.Matrix.F);
                    var d = g.PageToView.ApplyVector(o.Matrix.A, o.Matrix.B);
                    double dl = Math.Sqrt(d.X * d.X + d.Y * d.Y);
                    if (dl > 0) { o.DirX = d.X / dl; o.DirY = d.Y / dl; }
                }
                list.Add(o);
            }
        }
        finally { if (tp != IntPtr.Zero) Native.FPDFText_ClosePage(tp); }
        return list;
    }

    public static string StripSubset(string name)
    {
        // "ABCDEF+Helvetica-Bold" → "Helvetica-Bold"
        if (name.Length > 7 && name[6] == '+' && name.Take(6).All(char.IsUpper)) return name[7..];
        return name;
    }

    /// <summary>Groups the text on a page into lines.</summary>
    public List<TextLine> GetTextLines(int index)
    {
        var objs = GetObjects(index).Where(o => o.Kind == ObjKind.Text && !o.Invisible && o.Text.Trim().Length > 0 && !o.Bounds.IsEmpty).ToList();
        var lines = new List<TextLine>();
        // horizontal runs (the usual case) are grouped by baseline; anything else stays on its own
        var horiz = objs.Where(o => Math.Abs(o.DirY) < 0.02 && o.DirX > 0).OrderBy(o => Math.Round(o.OY, 0)).ThenBy(o => o.Bounds.X).ToList();
        var open = new List<TextLine>();
        foreach (var o in horiz)
        {
            TextLine? target = null;
            foreach (var ln in open)
            {
                var last = ln.Objs[^1];
                double size = Math.Max(last.Size, o.Size);
                if (Math.Abs(last.OY - o.OY) > 0.3 * size) continue;
                if (o.Size / last.Size is < 0.6 or > 1.7) continue;
                double gap = o.Bounds.X - last.Bounds.Right;
                if (gap > 1.6 * size || o.Bounds.X < ln.Bounds.X - 1) continue;
                target = ln; break;
            }
            if (target == null)
            {
                target = new TextLine { Bounds = o.Bounds, Text = o.Text };
                target.Objs.Add(o);
                open.Add(target); lines.Add(target);
                continue;
            }
            var prev = target.Objs[^1];
            double g2 = o.Bounds.X - prev.Bounds.Right;
            if (g2 > 0.2 * o.Size && !target.Text.EndsWith(' ') && !o.Text.StartsWith(' ')) target.Text += " ";
            target.Text += o.Text;
            target.Objs.Add(o);
            target.Bounds = target.Bounds.Union(o.Bounds);
        }
        foreach (var o in objs.Except(horiz))
        {
            var ln = new TextLine { Bounds = o.Bounds, Text = o.Text };
            ln.Objs.Add(o);
            lines.Add(ln);
        }
        foreach (var ln in lines) ln.Text = ln.Text.TrimEnd();
        return lines.OrderBy(l => l.Bounds.Y).ThenBy(l => l.Bounds.X).ToList();
    }

    // ── fonts ───────────────────────────────────────────────────────────────

    unsafe IntPtr LoadFont(PdfFontSpec spec)
    {
        if (fontCache.TryGetValue(spec.Key, out var f)) return f;
        if (spec.Standard != null)
        {
            var nb = Pdfium.Bytes(spec.Standard);
            fixed (byte* p = nb) f = Native.FPDFText_LoadStandardFont(doc, p);
        }
        else if (spec.Data != null)
        {
            var bytes = spec.Data();
            fixed (byte* p = bytes) f = Native.FPDFText_LoadFont(doc, p, (uint)bytes.Length, 2 /* TrueType */, 1);
            if (f == IntPtr.Zero) fixed (byte* p = bytes) f = Native.FPDFText_LoadFont(doc, p, (uint)bytes.Length, 1 /* Type 1 / CFF */, 1);
        }
        if (f == IntPtr.Zero) throw new InvalidOperationException("That font could not be used in a PDF. Please pick another one.");
        fontCache[spec.Key] = f;
        return f;
    }

    unsafe IntPtr MakeText(IntPtr font, double size, string text, Affine rot, double ox, double oy, uint argb, PdfFontSpec spec)
    {
        var obj = Native.FPDFPageObj_CreateTextObj(doc, font, (float)size);
        if (obj == IntPtr.Zero) throw new InvalidOperationException("The text could not be created.");
        var t = text + "\0";
        fixed (char* p = t) Native.FPDFText_SetText(obj, p);
        var m = rot;
        if (spec.FakeItalic) m = new Affine(1, 0, 0.21, 1, 0, 0).Then(m);
        Native.FPDFPageObj_SetMatrix(obj, new Affine(m.A, m.B, m.C, m.D, ox, oy).ToFs());
        uint a = argb >> 24, r = (argb >> 16) & 255, g = (argb >> 8) & 255, b = argb & 255;
        Native.FPDFPageObj_SetFillColor(obj, r, g, b, a);
        if (spec.FakeBold)
        {
            Native.FPDFTextObj_SetTextRenderMode(obj, 2); // fill + stroke
            Native.FPDFPageObj_SetStrokeColor(obj, r, g, b, a);
            Native.FPDFPageObj_SetStrokeWidth(obj, (float)(size * 0.035));
        }
        return obj;
    }

    // ── editing text ────────────────────────────────────────────────────────

    /// <summary>Replaces the given lines with new text. Each new line goes on the baseline of the old line with the
    /// same number; extra lines continue below with the same spacing. Returns false when the PDF's own font could
    /// not draw the new text and the fallback font was used instead.</summary>
    public TextEditResult ReplaceText(int index, IReadOnlyList<TextLine> lines, IReadOnlyList<string> newLines, PdfFontSpec font, double size, uint argb)
    {
        try { return RewriteText(index, lines, newLines, font, size, argb) ? TextEditResult.KeptOriginalFont : TextEditResult.Replaced; }
        catch (UnsafeEditException)
        {
            // rewriting would have damaged other content on the page: cover the old text and write over it instead
            var cover = font.UseOriginal ? font.Fallback ?? new PdfFontSpec { Key = "std:Helvetica", Standard = "Helvetica" } : font;
            CoverAndWrite(index, lines, newLines, cover, size, argb);
            return TextEditResult.Covered;
        }
    }

    bool RewriteText(int index, IReadOnlyList<TextLine> lines, IReadOnlyList<string> newLines, PdfFontSpec font, double size, uint argb)
        => Edit("Edit text", [index], () =>
    {
        var page = Native.FPDF_LoadPage(doc, index);
        Kept keep;
        bool result;
        try
        {
            var handles = lines.SelectMany(l => l.Objs).Select(o => Native.FPDFPage_GetObject(page, o.Index)).ToList();
            keep = Sig(page, [.. handles]);
            var first = lines[0].First;
            var origins = lines.Select(l => (l.First.Matrix.E, l.First.Matrix.F)).ToList();
            var m = first.Matrix;
            double vs = Math.Sqrt(m.C * m.C + m.D * m.D);
            var rot = vs > 0 ? new Affine(m.A / vs, m.B / vs, m.C / vs, m.D / vs, 0, 0) : new Affine(1, 0, 0, 1, 0, 0);

            List<IntPtr> Place(IntPtr fontHandle, PdfFontSpec spec, Affine r)
            {
                var made = new List<IntPtr>();
                var up = (X: r.C, Y: r.D);
                double lead = size * 1.2;
                if (origins.Count > 1)
                {
                    var (dx, dy) = (origins[0].E - origins[^1].E, origins[0].F - origins[^1].F);
                    lead = Math.Abs(dx * up.X + dy * up.Y) / (origins.Count - 1);
                    if (lead < size * 0.8) lead = size * 1.2;
                }
                for (int i = 0; i < newLines.Count; i++)
                {
                    if (newLines[i].Length == 0) continue;
                    var (ox, oy) = i < origins.Count ? origins[i] : (origins[^1].E - up.X * lead * (i - origins.Count + 1), origins[^1].F - up.Y * lead * (i - origins.Count + 1));
                    var obj = MakeText(fontHandle, size, newLines[i], r, ox, oy, argb, spec);
                    Native.FPDFPage_InsertObject(page, obj);
                    made.Add(obj);
                }
                return made;
            }

            bool original = font.UseOriginal;
            List<IntPtr> placed;
            if (original)
            {
                var fh = Native.FPDFTextObj_GetFont(Native.FPDFPage_GetObject(page, first.Index));
                placed = fh == IntPtr.Zero ? [] : Place(fh, font, rot);
                if (fh == IntPtr.Zero || !ReadsBack(page, placed, newLines))
                {
                    foreach (var h in placed) if (Native.FPDFPage_RemoveObject(page, h) != 0) Native.FPDFPageObj_Destroy(h);
                    original = false;
                    font = font.Fallback ?? new PdfFontSpec { Key = "std:Helvetica", Standard = "Helvetica" };
                }
            }
            if (!original)
            {
                // a new font: keep the direction of the original text, but not its horizontal squeeze
                var r2 = Math.Abs(rot.B) < 0.01 && Math.Abs(rot.C) < 0.01 ? new Affine(Math.Sign(rot.A), 0, 0, Math.Sign(rot.D), 0, 0) : rot;
                Place(LoadFont(font), font, r2);
            }
            foreach (var h in handles)
                if (Native.FPDFPage_RemoveObject(page, h) != 0) Native.FPDFPageObj_Destroy(h);
            Native.FPDFPage_GenerateContent(page);
            result = original;
        }
        finally { Native.FPDF_ClosePage(page); }
        Verify(index, keep, newLines);
        return result;
    });

    /// <summary>The safe way to change text: paint over the old line in the page's own background colour, then
    /// write the new text on the same baselines. Nothing else on the page is rewritten.</summary>
    void CoverAndWrite(int index, IReadOnlyList<TextLine> lines, IReadOnlyList<string> newLines, PdfFontSpec font, double size, uint argb)
        => Edit("Edit text", [index], () =>
    {
        var g = Geom(index);
        var boxes = lines.Select(l => l.Bounds.Inflate(0.6)).ToList();
        var bg = boxes.Select(b => SampleBackground(index, b)).ToList();
        var page = Native.FPDF_LoadPage(doc, index);
        try
        {
            for (int i = 0; i < boxes.Count; i++) InsertRect(page, g, boxes[i], bg[i]);
            var f = LoadFont(font);
            var first = lines[0].First;
            var m = first.Matrix;
            double vs = Math.Sqrt(m.C * m.C + m.D * m.D);
            var rot = vs > 0 ? new Affine(m.A / vs, m.B / vs, m.C / vs, m.D / vs, 0, 0) : new Affine(1, 0, 0, 1, 0, 0);
            if (Math.Abs(rot.B) < 0.01 && Math.Abs(rot.C) < 0.01) rot = new Affine(Math.Sign(rot.A), 0, 0, Math.Sign(rot.D), 0, 0);
            var origins = lines.Select(l => (l.First.Matrix.E, l.First.Matrix.F)).ToList();
            double lead = origins.Count > 1 ? Math.Abs((origins[0].F - origins[^1].F) * rot.D + (origins[0].E - origins[^1].E) * rot.C) / (origins.Count - 1) : size * 1.2;
            if (lead < size * 0.8) lead = size * 1.2;
            for (int i = 0; i < newLines.Count; i++)
            {
                if (newLines[i].Length == 0) continue;
                var (ox, oy) = i < origins.Count ? origins[i] : (origins[^1].E - rot.C * lead * (i - origins.Count + 1), origins[^1].F - rot.D * lead * (i - origins.Count + 1));
                Native.FPDFPage_InsertObject(page, MakeText(f, size, newLines[i], rot, ox, oy, argb, font));
            }
            Native.FPDFPage_GenerateContent(page);
        }
        finally { Native.FPDF_ClosePage(page); }
    });

    /// <summary>The most common colour around the edge of an area (what the page looks like behind it).</summary>
    public uint SampleBackground(int index, VRect area)
    {
        var g = Geom(index);
        const double scale = 2;
        var outer = area.Inflate(2);
        int x0 = Math.Max(0, (int)(outer.X * scale)), y0 = Math.Max(0, (int)(outer.Y * scale));
        int x1 = Math.Min((int)(g.Width * scale), (int)Math.Ceiling(outer.Right * scale)), y1 = Math.Min((int)(g.Height * scale), (int)Math.Ceiling(outer.Bottom * scale));
        if (x1 - x0 < 2 || y1 - y0 < 2) return 0xFFFFFFFF;
        var r = Render(index, scale, (x0, y0, x1 - x0, y1 - y0), annotations: false);
        var counts = new Dictionary<uint, int>();
        void Add(int x, int y)
        {
            int i = y * r.Stride + x * 4;
            uint c = 0xFF000000u | ((uint)(r.Pixels[i + 2] & 0xF8) << 16) | ((uint)(r.Pixels[i + 1] & 0xF8) << 8) | (uint)(r.Pixels[i] & 0xF8);
            counts[c] = counts.GetValueOrDefault(c) + 1;
        }
        for (int x = 0; x < r.Width; x++) { Add(x, 0); Add(x, r.Height - 1); }
        for (int y = 0; y < r.Height; y++) { Add(0, y); Add(r.Width - 1, y); }
        var best = counts.OrderByDescending(kv => kv.Value).First().Key;
        // undo the quantising: pure white stays pure white
        return best == 0xFFF8F8F8 ? 0xFFFFFFFF : best | 0x00070707;
    }

    // ── keeping the rest of the page safe ───────────────────────────────────

    sealed record SigItem(int Kind, string Text, float L, float B, float R, float T);
    sealed class Kept(List<SigItem> items) { public List<SigItem> Items { get; } = items; }

    /// <summary>A description of every object on the page except the ones being changed.</summary>
    static unsafe Kept Sig(IntPtr page, HashSet<IntPtr> exclude)
    {
        var items = new List<SigItem>();
        var tp = Native.FPDFText_LoadPage(page);
        try
        {
            int n = Native.FPDFPage_CountObjects(page);
            var buf = new char[256];
            for (int i = 0; i < n; i++)
            {
                var obj = Native.FPDFPage_GetObject(page, i);
                if (exclude.Contains(obj)) continue;
                int kind = Native.FPDFPageObj_GetType(obj);
                Native.FPDFPageObj_GetBounds(obj, out var l, out var b, out var r, out var t);
                string text = "";
                if (kind == 1 && tp != IntPtr.Zero)
                {
                    uint len = Native.FPDFTextObj_GetText(obj, tp, null, 0);
                    if (len > 2)
                    {
                        if (buf.Length < len / 2) buf = new char[len / 2];
                        fixed (char* p = buf) Native.FPDFTextObj_GetText(obj, tp, p, len);
                        text = new string(buf, 0, (int)len / 2 - 1);
                    }
                }
                // spaces depend on the neighbours PDFium sees, so they are not part of the comparison
                items.Add(new SigItem(kind, new string(text.Where(ch => !char.IsWhiteSpace(ch)).ToArray()), l, b, r, t));
            }
        }
        finally { if (tp != IntPtr.Zero) Native.FPDFText_ClosePage(tp); }
        return new Kept(items);
    }

    /// <summary>Reloads the page from what was just written and checks that everything that should have stayed is
    /// still there (and the new text, if any). Throws so the edit is rolled back when it is not.</summary>
    /// <summary>What the last safety check found (for diagnostics).</summary>
    public static string LastVerifyProblem { get; private set; } = "";

    void Verify(int index, Kept keep, IReadOnlyList<string>? newLines = null)
    {
        LastVerifyProblem = "";
        var page = Native.FPDF_LoadPage(doc, index);
        try
        {
            var now = Sig(page, []);
            var pool = now.Items.GroupBy(i => (i.Kind, i.Text)).ToDictionary(g => g.Key, g => g.ToList());
            foreach (var it in keep.Items)
            {
                if (!pool.TryGetValue((it.Kind, it.Text), out var cands)) { LastVerifyProblem = $"missing {it} | now: " + string.Join(" ; ", now.Items.Where(x => x.Kind == 1).Select(x => "[" + x.Text + "]")); throw new UnsafeEditException(index); }
                int k = cands.FindIndex(c => Math.Abs(c.L - it.L) < 1.5 && Math.Abs(c.B - it.B) < 1.5 && Math.Abs(c.R - it.R) < 1.5 && Math.Abs(c.T - it.T) < 1.5);
                if (k < 0) { LastVerifyProblem = $"moved {it} → {string.Join("; ", cands)}"; throw new UnsafeEditException(index); }
                cands.RemoveAt(k);
            }
            if (newLines != null)
            {
                var all = string.Concat(now.Items.Where(i => i.Kind == 1).Select(i => i.Text));
                foreach (var ln in newLines.Where(l => l.Trim().Length > 0))
                    if (!all.Contains(new string(ln.Where(ch => !char.IsWhiteSpace(ch)).ToArray()))) { LastVerifyProblem = "new text not found: " + ln; throw new UnsafeEditException(index); }
            }
        }
        finally { Native.FPDF_ClosePage(page); }
    }

    /// <summary>True when the new text objects read back as the text that was asked for (the font had the letters).</summary>
    static unsafe bool ReadsBack(IntPtr page, List<IntPtr> objs, IReadOnlyList<string> lines)
    {
        var want = lines.Where(l => l.Length > 0).ToList();
        if (objs.Count != want.Count) return false;
        var tp = Native.FPDFText_LoadPage(page);
        if (tp == IntPtr.Zero) return false;
        try
        {
            for (int i = 0; i < objs.Count; i++)
            {
                var b = new char[want[i].Length * 2 + 16];
                uint n;
                fixed (char* p = b) n = Native.FPDFTextObj_GetText(objs[i], tp, p, (uint)(b.Length * 2));
                var got = n > 2 ? new string(b, 0, (int)n / 2 - 1).Replace('\u00A0', ' ') : "";
                if (!string.Equals(Norm(got), Norm(want[i]), StringComparison.Ordinal)) return false;
                if (Native.FPDFPageObj_GetBounds(objs[i], out var l, out _, out var r, out _) == 0 || (r - l < 0.1 && want[i].Trim().Length > 0)) return false;
            }
            return true;
        }
        finally { Native.FPDFText_ClosePage(tp); }
        static string Norm(string s) => s.Replace(" ", "").Trim();
    }

    /// <summary>Adds new text. (x, y) is the first baseline's start in view space.</summary>
    public void AddText(int index, double x, double y, IReadOnlyList<string> lines, PdfFontSpec font, double size, uint argb, double lineHeight)
        => Edit("Add text", [index], () =>
    {
        var g = Geom(index);
        var page = Native.FPDF_LoadPage(doc, index);
        Kept keep;
        try
        {
            keep = Sig(page, []);
            var f = LoadFont(font);
            var r = g.RightDir; var u = g.UpDir;
            var rot = new Affine(r.X, r.Y, u.X, u.Y, 0, 0);
            for (int i = 0; i < lines.Count; i++)
            {
                if (lines[i].Length == 0) continue;
                var (px, py) = g.ToPage(x, y + i * lineHeight);
                Native.FPDFPage_InsertObject(page, MakeText(f, size, lines[i], rot, px, py, argb, font));
            }
            Native.FPDFPage_GenerateContent(page);
        }
        finally { Native.FPDF_ClosePage(page); }
        Verify(index, keep, lines);
    });

    /// <summary>Puts invisible text over words found by OCR so a scanned page can be searched, selected and copied.
    /// Boxes are in view space; each word is stretched to its box.</summary>
    public void AddInvisibleText(int index, IReadOnlyList<(string Text, VRect Box)> words, PdfFontSpec font)
        => Edit("Make page searchable", [index], () =>
    {
        var g = Geom(index);
        var page = Native.FPDF_LoadPage(doc, index);
        Kept keep;
        try
        {
            keep = Sig(page, []);
            var f = LoadFont(font);
            var r = g.RightDir; var u = g.UpDir;
            var rot = new Affine(r.X, r.Y, u.X, u.Y, 0, 0);
            foreach (var (text, box) in words)
            {
                if (string.IsNullOrWhiteSpace(text) || box.W <= 0 || box.H <= 0) continue;
                double size = box.H * 0.82;
                var probe = MakeText(f, size, text, rot, 0, 0, 0xFF000000, font);
                Native.FPDFPageObj_GetBounds(probe, out var l, out var b, out var rr, out var t);
                Native.FPDFPageObj_Destroy(probe);
                double w = g.ToViewRect(l, b, rr, t).W;
                double k = w > 0.01 ? box.W / w : 1;
                var (px, py) = g.ToPage(box.X, box.Bottom - box.H * 0.2);
                var obj = MakeText(f, size, text, new Affine(r.X * k, r.Y * k, u.X, u.Y, 0, 0), px, py, 0xFF000000, font);
                Native.FPDFTextObj_SetTextRenderMode(obj, 3); // invisible: searchable, not drawn
                Native.FPDFPage_InsertObject(page, obj);
            }
            Native.FPDFPage_GenerateContent(page);
        }
        finally { Native.FPDF_ClosePage(page); }
        Verify(index, keep);
    });

    // ── shapes, pictures, moving ────────────────────────────────────────────

    /// <summary>A filled rectangle drawn into the page itself (white-out). It covers; it does not remove.</summary>
    public void AddRect(int index, VRect rect, uint fillArgb, string label = "White-out")
        => Edit(label, [index], () =>
    {
        var g = Geom(index);
        var page = Native.FPDF_LoadPage(doc, index);
        Kept keep;
        try { keep = Sig(page, []); InsertRect(page, g, rect, fillArgb); Native.FPDFPage_GenerateContent(page); }
        finally { Native.FPDF_ClosePage(page); }
        Verify(index, keep);
    });

    static void InsertRect(IntPtr page, PageGeom g, VRect rect, uint argb)
    {
        var (l, b, r, t) = g.ToPageRect(rect);
        var obj = Native.FPDFPageObj_CreateNewRect((float)l, (float)b, (float)(r - l), (float)(t - b));
        Native.FPDFPageObj_SetFillColor(obj, (argb >> 16) & 255, (argb >> 8) & 255, argb & 255, argb >> 24);
        Native.FPDFPath_SetDrawMode(obj, 1, 0);
        Native.FPDFPage_InsertObject(page, obj);
    }

    [ThreadStatic] static byte[]? jpegSource;

    [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    static unsafe int JpegBlock(IntPtr param, uint position, byte* buf, uint size)
    {
        var src = jpegSource!;
        if (position + size > src.Length) return 0;
        new ReadOnlySpan<byte>(src, (int)position, (int)size).CopyTo(new Span<byte>(buf, (int)size));
        return 1;
    }

    /// <summary>Adds a picture to the page, filling the view rect.</summary>
    public unsafe void AddImage(int index, VRect rect, ImageData img)
        => Edit("Add picture", [index], () =>
    {
        var g = Geom(index);
        var page = Native.FPDF_LoadPage(doc, index);
        Kept keep;
        try
        {
            keep = Sig(page, []);
            var obj = Native.FPDFPageObj_NewImageObj(doc);
            bool ok = false;
            if (img.Jpeg != null)
            {
                jpegSource = img.Jpeg;
                var fa = new FpdfFileAccess { FileLen = (uint)img.Jpeg.Length, GetBlock = &JpegBlock };
                var pg = page;
                ok = Native.FPDFImageObj_LoadJpegFileInline(&pg, 1, obj, &fa) != 0;
                jpegSource = null;
            }
            if (!ok)
            {
                fixed (byte* px = img.Bgra)
                {
                    var bmp = Native.FPDFBitmap_CreateEx(img.Width, img.Height, 4, (IntPtr)px, img.Width * 4);
                    var pg = page;
                    ok = Native.FPDFImageObj_SetBitmap(&pg, 1, obj, bmp) != 0;
                    Native.FPDFBitmap_Destroy(bmp);
                }
            }
            if (!ok) { Native.FPDFPageObj_Destroy(obj); throw new InvalidOperationException("The picture could not be added."); }
            var o = g.ToPage(rect.X, rect.Bottom);
            var xa = g.ViewToPage.ApplyVector(rect.W, 0);
            var ya = g.ViewToPage.ApplyVector(0, -rect.H);
            Native.FPDFImageObj_SetMatrix(obj, xa.X, xa.Y, ya.X, ya.Y, o.X, o.Y);
            Native.FPDFPage_InsertObject(page, obj);
            Native.FPDFPage_GenerateContent(page);
        }
        finally { Native.FPDF_ClosePage(page); }
        Verify(index, keep);
    });

    const string CantMove = "This item can't be moved or resized without changing other things on this page, so it was left as it is. You can cover it with white-out and add it again.";

    public void MoveObjects(int index, IReadOnlyCollection<int> objs, double dx, double dy)
    {
        try { MoveObjectsCore(index, objs, dx, dy); }
        catch (UnsafeEditException) { throw new InvalidOperationException(CantMove); }
    }

    void MoveObjectsCore(int index, IReadOnlyCollection<int> objs, double dx, double dy)
        => Edit(objs.Count == 1 ? "Move" : "Move items", [index], () =>
    {
        var g = Geom(index);
        var d = g.ViewToPage.ApplyVector(dx, dy);
        var page = Native.FPDF_LoadPage(doc, index);
        Kept keep;
        try
        {
            var handles = objs.Select(i => Native.FPDFPage_GetObject(page, i)).ToList();
            keep = Sig(page, [.. handles]);
            foreach (var h in handles) Native.FPDFPageObj_Transform(h, 1, 0, 0, 1, d.X, d.Y);
            Native.FPDFPage_GenerateContent(page);
        }
        finally { Native.FPDF_ClosePage(page); }
        Verify(index, keep);
    });

    /// <summary>Stretches an object so its bounds go from one view rect to another.</summary>
    public void ResizeObject(int index, int obj, VRect from, VRect to)
    {
        try { ResizeObjectCore(index, obj, from, to); }
        catch (UnsafeEditException) { throw new InvalidOperationException(CantMove); }
    }

    void ResizeObjectCore(int index, int obj, VRect from, VRect to)
        => Edit("Resize", [index], () =>
    {
        if (from.W <= 0 || from.H <= 0) return;
        var g = Geom(index);
        double sx = to.W / from.W, sy = to.H / from.H;
        var tv = new Affine(sx, 0, 0, sy, to.X - from.X * sx, to.Y - from.Y * sy);
        var m = g.PageToView.Then(tv).Then(g.ViewToPage);
        var page = Native.FPDF_LoadPage(doc, index);
        Kept keep;
        try
        {
            var h = Native.FPDFPage_GetObject(page, obj);
            keep = Sig(page, [h]);
            Native.FPDFPageObj_Transform(h, m.A, m.B, m.C, m.D, m.E, m.F);
            Native.FPDFPage_GenerateContent(page);
        }
        finally { Native.FPDF_ClosePage(page); }
        Verify(index, keep);
    });

    /// <summary>Deletes items. When removing them would disturb the rest of the page, they are covered with the
    /// page's background colour instead (returns false then).</summary>
    public bool DeleteObjects(int index, IReadOnlyCollection<int> objs)
    {
        try { DeleteObjectsCore(index, objs); return true; }
        catch (UnsafeEditException)
        {
            var boxes = GetObjects(index).Where(o => objs.Contains(o.Index)).Select(o => o.Bounds.Inflate(0.6)).ToList();
            Edit(objs.Count == 1 ? "Delete" : "Delete items", [index], () =>
            {
                var g = Geom(index);
                var colors = boxes.Select(b => SampleBackground(index, b)).ToList();
                var page = Native.FPDF_LoadPage(doc, index);
                try { for (int i = 0; i < boxes.Count; i++) InsertRect(page, g, boxes[i], colors[i]); Native.FPDFPage_GenerateContent(page); }
                finally { Native.FPDF_ClosePage(page); }
            });
            return false;
        }
    }

    void DeleteObjectsCore(int index, IReadOnlyCollection<int> objs)
        => Edit(objs.Count == 1 ? "Delete" : "Delete items", [index], () =>
    {
        var page = Native.FPDF_LoadPage(doc, index);
        Kept keep;
        try
        {
            var handles = objs.Select(i => Native.FPDFPage_GetObject(page, i)).ToList();
            keep = Sig(page, [.. handles]);
            foreach (var h in handles) if (Native.FPDFPage_RemoveObject(page, h) != 0) Native.FPDFPageObj_Destroy(h);
            Native.FPDFPage_GenerateContent(page);
        }
        finally { Native.FPDF_ClosePage(page); }
        Verify(index, keep);
    });

    // ── redaction ───────────────────────────────────────────────────────────

    /// <summary>Removes everything under the areas for good: text characters, the covered parts of pictures, shapes
    /// and markups. Then draws a box over each area.</summary>
    /// <summary>Throws <see cref="UnsafeEditException"/> (with nothing changed) when a page can't be rewritten
    /// without losing other content; the app then offers <see cref="RedactAsPicture"/> for those pages.</summary>
    public RedactResult Redact(IReadOnlyDictionary<int, List<VRect>> areas, uint boxArgb)
        => Edit("Redact", areas.Keys.ToList(), () =>
    {
        var res = new RedactResult();
        foreach (var (index, rects) in areas)
        {
            if (rects.Count == 0) continue;
            var g = Geom(index);
            var page = Native.FPDF_LoadPage(doc, index);
            List<SigItem> expect;
            try { expect = RedactPage(page, g, rects, boxArgb, res); }
            finally { Native.FPDF_ClosePage(page); }
            Verify(index, new Kept(expect));
            if (res.Skipped > 0) throw new UnsafeEditException(index);
        }
        return res;
    });

    /// <summary>Redaction for pages that can't be rewritten safely: the page becomes a picture (with the areas
    /// blacked out in the picture itself), so nothing under them survives. Text on that page can no longer be
    /// selected afterwards.</summary>
    public unsafe void RedactAsPicture(IReadOnlyDictionary<int, List<VRect>> areas, uint boxArgb, double dpi = 200)
        => Edit("Redact", areas.Keys.ToList(), () =>
    {
        foreach (var (index, rects) in areas)
        {
            var g = Geom(index);
            double scale = dpi / 72;
            var img = Render(index, scale, annotations: false, printing: true);
            uint b = boxArgb;
            foreach (var r in rects)
            {
                int x0 = Math.Max(0, (int)Math.Floor(r.X * scale)), y0 = Math.Max(0, (int)Math.Floor(r.Y * scale));
                int x1 = Math.Min(img.Width, (int)Math.Ceiling(r.Right * scale)), y1 = Math.Min(img.Height, (int)Math.Ceiling(r.Bottom * scale));
                for (int y = y0; y < y1; y++) for (int x = x0; x < x1; x++)
                {
                    int i = y * img.Stride + x * 4;
                    img.Pixels[i] = (byte)(b & 255); img.Pixels[i + 1] = (byte)((b >> 8) & 255); img.Pixels[i + 2] = (byte)((b >> 16) & 255); img.Pixels[i + 3] = 255;
                }
            }
            var page = Native.FPDF_LoadPage(doc, index);
            try
            {
                for (int i = Native.FPDFPage_CountObjects(page) - 1; i >= 0; i--)
                {
                    var o = Native.FPDFPage_GetObject(page, i);
                    if (Native.FPDFPage_RemoveObject(page, o) != 0) Native.FPDFPageObj_Destroy(o);
                }
                for (int i = Native.FPDFPage_GetAnnotCount(page) - 1; i >= 0; i--)
                {
                    var an = Native.FPDFPage_GetAnnot(page, i);
                    bool hit = Native.FPDFAnnot_GetRect(an, out var ar) != 0 && rects.Any(a => a.Intersects(g.ToViewRect(ar.Left, ar.Bottom, ar.Right, ar.Top)));
                    Native.FPDFPage_CloseAnnot(an);
                    if (hit) Native.FPDFPage_RemoveAnnot(page, i);
                }
                var obj = Native.FPDFPageObj_NewImageObj(doc);
                fixed (byte* px = img.Pixels)
                {
                    var bmp = Native.FPDFBitmap_CreateEx(img.Width, img.Height, 4, (IntPtr)px, img.Stride);
                    var pg = page;
                    Native.FPDFImageObj_SetBitmap(&pg, 1, obj, bmp);
                    Native.FPDFBitmap_Destroy(bmp);
                }
                var o0 = g.ToPage(0, g.Height);
                var xa = g.ViewToPage.ApplyVector(g.Width, 0);
                var ya = g.ViewToPage.ApplyVector(0, -g.Height);
                Native.FPDFImageObj_SetMatrix(obj, xa.X, xa.Y, ya.X, ya.Y, o0.X, o0.Y);
                Native.FPDFPage_InsertObject(page, obj);
                Native.FPDFPage_GenerateContent(page);
            }
            finally { Native.FPDF_ClosePage(page); }
        }
    });

    unsafe List<SigItem> RedactPage(IntPtr page, PageGeom g, List<VRect> rects, uint boxArgb, RedactResult res)
    {
        bool Hit(VRect r) => rects.Any(a => a.Intersects(r));
        bool Covered(double x, double y) => rects.Any(a => a.Contains(x, y));

        // 1. text, character by character
        var tp = Native.FPDFText_LoadPage(page);
        var byObj = new Dictionary<IntPtr, List<(int Ch, bool Hit)>>();
        int nc = Native.FPDFText_CountChars(tp);
        for (int i = 0; i < nc; i++)
        {
            if (Native.FPDFText_IsGenerated(tp, i) == 1) continue;
            var obj = Native.FPDFText_GetTextObject(tp, i);
            if (obj == IntPtr.Zero) continue;
            bool hit = false;
            if (Native.FPDFText_GetCharBox(tp, i, out var l, out var r, out var b, out var t) != 0)
            {
                var vb = g.ToViewRect(l, b, r, t);
                hit = Covered(vb.X + vb.W / 2, vb.Y + vb.H / 2) || (vb.IsEmpty && rects.Any(a => a.Intersects(vb.Inflate(0.5))));
            }
            if (!byObj.TryGetValue(obj, out var list)) byObj[obj] = list = [];
            list.Add((i, hit));
        }
        var topLevel = new HashSet<IntPtr>();
        int nObj = Native.FPDFPage_CountObjects(page);
        for (int i = 0; i < nObj; i++) topLevel.Add(Native.FPDFPage_GetObject(page, i));

        var remove = new List<IntPtr>();
        var add = new List<IntPtr>();
        foreach (var (obj, chars) in byObj)
        {
            if (!chars.Any(c => c.Hit)) continue;
            if (!topLevel.Contains(obj)) { res.Skipped++; continue; }
            res.TextRemoved += chars.Count(c => c.Hit);
            // keep the runs of characters that were not hit, each as its own text object at its own origin
            var font = Native.FPDFTextObj_GetFont(obj);
            Native.FPDFTextObj_GetFontSize(obj, out var fs);
            Native.FPDFPageObj_GetMatrix(obj, out var fm);
            Native.FPDFPageObj_GetFillColor(obj, out var cr, out var cg, out var cb, out var ca);
            int mode = Native.FPDFTextObj_GetTextRenderMode(obj);
            var run = new StringBuilder(); int runStart = -1;
            void Flush()
            {
                if (run.Length > 0 && runStart >= 0 && run.ToString().Trim().Length > 0)
                {
                    Native.FPDFText_GetCharOrigin(tp, runStart, out var ox, out var oy);
                    var nobj = Native.FPDFPageObj_CreateTextObj(doc, font, fs);
                    var s = run + "\0";
                    fixed (char* p = s) Native.FPDFText_SetText(nobj, p);
                    var nm = fm; nm.E = (float)ox; nm.F = (float)oy;
                    Native.FPDFPageObj_SetMatrix(nobj, nm);
                    Native.FPDFPageObj_SetFillColor(nobj, cr, cg, cb, ca);
                    Native.FPDFTextObj_SetTextRenderMode(nobj, mode);
                    add.Add(nobj);
                }
                run.Clear(); runStart = -1;
            }
            foreach (var (ch, hit) in chars)
            {
                if (hit) { Flush(); continue; }
                if (runStart < 0) runStart = ch;
                uint u = Native.FPDFText_GetUnicode(tp, ch);
                run.Append(u is > 0 and <= 0xFFFF ? (char)u : ' ');
            }
            Flush();
            remove.Add(obj);
        }
        Native.FPDFText_ClosePage(tp);

        // 2. pictures, shapes and shadings
        for (int i = 0; i < nObj; i++)
        {
            var obj = Native.FPDFPage_GetObject(page, i);
            int type = Native.FPDFPageObj_GetType(obj);
            if (type == 1 || remove.Contains(obj)) continue;
            if (Native.FPDFPageObj_GetBounds(obj, out var l, out var b, out var r, out var t) == 0) continue;
            var vb = g.ToViewRect(l, b, r, t);
            if (!Hit(vb)) continue;
            bool inside = rects.Any(a => vb.Inside(a));
            if (type == 3)
            {
                if (inside) { remove.Add(obj); res.ImagesCleared++; }
                else if (ClearImageParts(page, obj, g, rects)) res.ImagesCleared++;
            }
            else if (inside) { remove.Add(obj); if (type is 2 or 4) res.ShapesRemoved++; }
            else if (type == 5) res.Skipped++;
        }
        var changed = new HashSet<IntPtr>(remove);
        for (int i = 0; i < nObj; i++) { var o = Native.FPDFPage_GetObject(page, i); if (Native.FPDFPageObj_GetType(o) == 3 && !changed.Contains(o) && rects.Any(a => ObjHit(o, g, a))) changed.Add(o); }
        var keep = Sig(page, changed);
        foreach (var h in remove) if (Native.FPDFPage_RemoveObject(page, h) != 0) Native.FPDFPageObj_Destroy(h);
        foreach (var h in add) Native.FPDFPage_InsertObject(page, h);

        // 3. markups over the area
        for (int i = Native.FPDFPage_GetAnnotCount(page) - 1; i >= 0; i--)
        {
            var an = Native.FPDFPage_GetAnnot(page, i);
            bool hit = Native.FPDFAnnot_GetRect(an, out var ar) != 0 && Hit(g.ToViewRect(ar.Left, ar.Bottom, ar.Right, ar.Top));
            int sub = Native.FPDFAnnot_GetSubtype(an);
            Native.FPDFPage_CloseAnnot(an);
            if (hit && sub != 20 /* keep form fields' structure */) { Native.FPDFPage_RemoveAnnot(page, i); res.MarkupsRemoved++; }
        }

        // 4. the boxes
        foreach (var r in rects) InsertRect(page, g, r, boxArgb);
        Native.FPDFPage_GenerateContent(page);
        return keep.Items;
    }

    static bool ObjHit(IntPtr o, PageGeom g, VRect a)
        => Native.FPDFPageObj_GetBounds(o, out var l, out var b, out var r, out var t) != 0 && a.Intersects(g.ToViewRect(l, b, r, t));

    /// <summary>Paints over the covered pixels of a picture (the pixels are replaced, not hidden).</summary>
    static unsafe bool ClearImageParts(IntPtr page, IntPtr obj, PageGeom g, List<VRect> rects)
    {
        var bmp = Native.FPDFImageObj_GetBitmap(obj);
        if (bmp == IntPtr.Zero) return false;
        try
        {
            int w = Native.FPDFBitmap_GetWidth(bmp), h = Native.FPDFBitmap_GetHeight(bmp), stride = Native.FPDFBitmap_GetStride(bmp);
            int fmt = Native.FPDFBitmap_GetFormat(bmp);
            int bpp = fmt switch { 1 => 1, 2 => 3, _ => 4 };
            var buf = (byte*)Native.FPDFBitmap_GetBuffer(bmp);
            Native.FPDFPageObj_GetMatrix(obj, out var fm);
            var inv = Affine.From(fm).Inverse();
            bool any = false;
            foreach (var r in rects)
            {
                // the area's corners in the picture's own unit square
                var pts = new[] { (r.X, r.Y), (r.Right, r.Y), (r.X, r.Bottom), (r.Right, r.Bottom) }
                    .Select(v => { var p = g.ToPage(v.Item1, v.Item2); return inv.Apply(p.X, p.Y); }).ToList();
                int x0 = (int)Math.Floor(pts.Min(p => p.X) * w), x1 = (int)Math.Ceiling(pts.Max(p => p.X) * w);
                int y0 = (int)Math.Floor((1 - pts.Max(p => p.Y)) * h), y1 = (int)Math.Ceiling((1 - pts.Min(p => p.Y)) * h);
                x0 = Math.Clamp(x0, 0, w); x1 = Math.Clamp(x1, 0, w); y0 = Math.Clamp(y0, 0, h); y1 = Math.Clamp(y1, 0, h);
                for (int y = y0; y < y1; y++)
                    for (int x = x0; x < x1; x++)
                    {
                        var px = buf + y * stride + x * bpp;
                        for (int k = 0; k < Math.Min(bpp, 3); k++) px[k] = 0;
                        if (bpp == 4) px[3] = 255;
                        any = true;
                    }
            }
            if (!any) return false;
            var pg = page;
            return Native.FPDFImageObj_SetBitmap(&pg, 1, obj, bmp) != 0;
        }
        finally { Native.FPDFBitmap_Destroy(bmp); }
    }
}
