using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PdfMarkupPro.Pdf;

public enum MarkKind { Highlight, Underline, StrikeOut, Squiggly, Pen, Highlighter, Rect, Ellipse, Line, Arrow, Cloud, Note, Stamp, Signature, TextBox, Picture, Icon }

/// <summary>One step of a vector outline (used for icons).</summary>
public enum PathVerb { Move, Line, Cubic, Close }
public readonly record struct PathOp(PathVerb Verb, double X1 = 0, double Y1 = 0, double X2 = 0, double Y2 = 0, double X3 = 0, double Y3 = 0);

public struct Pt { public double X, Y; public Pt(double x, double y) { X = x; Y = y; } }

/// <summary>A markup as the app sees it, in view space. Stored inside the annotation (in PDF space) so it can be
/// edited again later.</summary>
public sealed class Markup
{
    public MarkKind Kind;
    public List<List<Pt>> Strokes = [];   // pen, highlighter, line, arrow, drawn signature
    public VRect Rect;                     // shapes, cloud, note, stamp, text box, picture
    public List<VRect> Quads = [];         // text highlight / underline / strike-out / squiggly
    public uint Color = 0xFFE5484D;
    public uint Fill;                      // 0 = none
    public double Width = 2;
    public double Opacity = 1;
    public string Contents = "";           // the comment
    public string Author = "";
    public string Text = "";               // stamp / text box / typed signature
    public string SubText = "";            // second stamp line (date, name)
    public string FontKey = "";
    public double FontSize = 14;
    public ImageData? Image;               // picture stamp / picture signature (not stored back)
}

public sealed class AnnotInfo
{
    public int Index;
    public int Subtype;
    public string Type = "";
    public VRect Rect;
    public string Contents = "", Author = "", Date = "";
    public uint Argb;
    public Markup? Mine;                   // set when the app made it, so it can be rebuilt exactly
    public bool IsComment => Subtype is not (2 or 16 or 20);
}

public sealed partial class PdfDoc
{
    /// <summary>Turns a font key stored in a markup back into a font (set by the app).</summary>
    public static Func<string, PdfFontSpec?>? FontResolver { get; set; }

    /// <summary>Turns (icon font key, character) into a vector outline in em units, y down, plus its box (set by the app).</summary>
    public static Func<string, string, (List<PathOp> Ops, VRect Box)?>? GlyphResolver { get; set; }

    const string MarkKey = "DOrloMarkup";

    public static string TypeName(int subtype) => subtype switch
    {
        1 => "Note", 2 => "Link", 3 => "Text box", 4 => "Line", 5 => "Rectangle", 6 => "Ellipse", 7 => "Polygon", 8 => "Polyline",
        9 => "Highlight", 10 => "Underline", 11 => "Squiggly", 12 => "Strike-out", 13 => "Stamp", 14 => "Caret", 15 => "Drawing",
        16 => "Pop-up", 17 => "Attachment", 18 => "Sound", 19 => "Movie", 20 => "Form field", 21 => "Screen", 25 => "Watermark", 28 => "Redaction",
        _ => "Markup",
    };

    public static string KindName(MarkKind k) => k switch
    {
        MarkKind.StrikeOut => "Strike-out", MarkKind.Pen => "Drawing", MarkKind.Rect => "Rectangle", MarkKind.TextBox => "Text box",
        _ => k.ToString(),
    };

    // ── reading ─────────────────────────────────────────────────────────────

    public List<AnnotInfo> GetAnnots(int index)
    {
        lock (Pdfium.Lock)
        {
            var g = Geom(index);
            return WithPage(index, page =>
            {
                var list = new List<AnnotInfo>();
                int n = Native.FPDFPage_GetAnnotCount(page);
                for (int i = 0; i < n; i++)
                {
                    var an = Native.FPDFPage_GetAnnot(page, i);
                    try { list.Add(ReadAnnot(an, i, g)); }
                    finally { Native.FPDFPage_CloseAnnot(an); }
                }
                return list;
            });
        }
    }

    AnnotInfo ReadAnnot(IntPtr an, int i, PageGeom g)
    {
        var a = new AnnotInfo { Index = i, Subtype = Native.FPDFAnnot_GetSubtype(an) };
        a.Type = TypeName(a.Subtype);
        if (Native.FPDFAnnot_GetRect(an, out var r) != 0) a.Rect = g.ToViewRect(r.Left, r.Bottom, r.Right, r.Top);
        a.Contents = GetStr(an, "Contents");
        a.Author = GetStr(an, "T");
        a.Date = PrettyDate(GetStr(an, "M") is { Length: > 0 } m ? m : GetStr(an, "CreationDate"));
        if (Native.FPDFAnnot_GetColor(an, 0, out var cr, out var cg, out var cb, out var ca) != 0) a.Argb = (ca << 24) | (cr << 16) | (cg << 8) | cb;
        var json = GetStr(an, MarkKey);
        if (json.Length > 0)
        {
            try { a.Mine = FromStored(JsonSerializer.Deserialize<StoredMarkup>(json, JsonOpts)!, g); a.Mine.Contents = a.Contents; a.Mine.Author = a.Author; a.Type = KindName(a.Mine.Kind); }
            catch { a.Mine = null; }
        }
        return a;
    }

    static unsafe string GetStr(IntPtr an, string key)
    {
        var k = Pdfium.Bytes(key);
        fixed (byte* kp = k)
        {
            uint n = Native.FPDFAnnot_GetStringValue(an, kp, null, 0);
            if (n <= 2) return "";
            var buf = new char[n / 2];
            fixed (char* b = buf) Native.FPDFAnnot_GetStringValue(an, kp, b, n);
            return new string(buf).TrimEnd('\0');
        }
    }

    static unsafe void SetStr(IntPtr an, string key, string value)
    {
        var k = Pdfium.Bytes(key);
        var v = value + "\0";
        fixed (byte* kp = k) fixed (char* vp = v) Native.FPDFAnnot_SetStringValue(an, kp, vp);
    }

    static string PrettyDate(string pdfDate)
    {
        // D:YYYYMMDDHHmmSS...
        var s = pdfDate.StartsWith("D:") ? pdfDate[2..] : pdfDate;
        if (s.Length >= 12 && DateTime.TryParseExact(s[..12], "yyyyMMddHHmm", null, System.Globalization.DateTimeStyles.None, out var d))
            return d.ToString("yyyy-MM-dd HH:mm");
        if (s.Length >= 8 && DateTime.TryParseExact(s[..8], "yyyyMMdd", null, System.Globalization.DateTimeStyles.None, out var d2))
            return d2.ToString("yyyy-MM-dd");
        return pdfDate;
    }

    static string PdfNow() => "D:" + DateTime.Now.ToString("yyyyMMddHHmmss") + (TimeZoneInfo.Local.GetUtcOffset(DateTime.Now) is var o && o >= TimeSpan.Zero ? "+" : "-") + Math.Abs(TimeZoneInfo.Local.GetUtcOffset(DateTime.Now).Hours).ToString("00") + "'" + Math.Abs(TimeZoneInfo.Local.GetUtcOffset(DateTime.Now).Minutes).ToString("00") + "'";

    // ── adding ──────────────────────────────────────────────────────────────

    public int AddMarkup(int index, Markup m) => Edit("Add " + KindName(m.Kind).ToLowerInvariant(), [index], () =>
    {
        var g = Geom(index);
        var page = Native.FPDF_LoadPage(doc, index);
        try { return CreateAnnot(page, g, m); }
        finally { Native.FPDF_ClosePage(page); }
    });

    /// <summary>Replaces one of the app's own markups with an edited version (same comment, author and date).</summary>
    public int UpdateMarkup(int index, int annotIndex, Markup m, string label = "Change markup") => Edit(label, [index], () =>
    {
        var g = Geom(index);
        var page = Native.FPDF_LoadPage(doc, index);
        try
        {
            Native.FPDFPage_RemoveAnnot(page, annotIndex);
            return CreateAnnot(page, g, m);
        }
        finally { Native.FPDF_ClosePage(page); }
    });

    public void DeleteAnnots(int index, IReadOnlyCollection<int> annotIndices) => Edit(annotIndices.Count == 1 ? "Delete markup" : "Delete markups", [index], () =>
    {
        var page = Native.FPDF_LoadPage(doc, index);
        try { foreach (var i in annotIndices.OrderByDescending(x => x)) Native.FPDFPage_RemoveAnnot(page, i); }
        finally { Native.FPDF_ClosePage(page); }
    });

    public void SetAnnotContents(int index, int annotIndex, string text) => Edit("Edit comment", [index], () =>
    {
        var page = Native.FPDF_LoadPage(doc, index);
        try
        {
            var an = Native.FPDFPage_GetAnnot(page, annotIndex);
            SetStr(an, "Contents", text);
            SetStr(an, "M", PdfNow());
            Native.FPDFPage_CloseAnnot(an);
        }
        finally { Native.FPDF_ClosePage(page); }
    });

    /// <summary>Moves any markup, including ones made by other apps.</summary>
    public unsafe void MoveAnnot(int index, int annotIndex, double dx, double dy) => Edit("Move markup", [index], () =>
    {
        var g = Geom(index);
        var d = g.ViewToPage.ApplyVector(dx, dy);
        var page = Native.FPDF_LoadPage(doc, index);
        try
        {
            var an = Native.FPDFPage_GetAnnot(page, annotIndex);
            var info = ReadAnnot(an, annotIndex, g);
            if (info.Mine != null && info.Mine.Image == null)
            {
                Native.FPDFPage_CloseAnnot(an);
                var m = info.Mine;
                Translate(m, dx, dy);
                Native.FPDFPage_RemoveAnnot(page, annotIndex);
                CreateAnnot(page, g, m, keepDates: true);
                return;
            }
            Native.FPDFAnnot_GetRect(an, out var r);
            r.Left += (float)d.X; r.Right += (float)d.X; r.Top += (float)d.Y; r.Bottom += (float)d.Y;
            Native.FPDFAnnot_SetRect(an, r);
            nuint nq = Native.FPDFAnnot_CountAttachmentPoints(an);
            for (nuint q = 0; q < nq; q++)
            {
                Native.FPDFAnnot_GetAttachmentPoints(an, q, out var qp);
                qp.X1 += (float)d.X; qp.X2 += (float)d.X; qp.X3 += (float)d.X; qp.X4 += (float)d.X;
                qp.Y1 += (float)d.Y; qp.Y2 += (float)d.Y; qp.Y3 += (float)d.Y; qp.Y4 += (float)d.Y;
                Native.FPDFAnnot_SetAttachmentPoints(an, q, qp);
            }
            uint ni = Native.FPDFAnnot_GetInkListCount(an);
            if (ni > 0)
            {
                var strokes = new List<FsPointF[]>();
                for (uint s = 0; s < ni; s++)
                {
                    uint np = Native.FPDFAnnot_GetInkListPath(an, s, null, 0);
                    var pts = new FsPointF[np];
                    fixed (FsPointF* pp = pts) Native.FPDFAnnot_GetInkListPath(an, s, pp, np);
                    for (int k = 0; k < pts.Length; k++) { pts[k].X += (float)d.X; pts[k].Y += (float)d.Y; }
                    strokes.Add(pts);
                }
                Native.FPDFAnnot_RemoveInkList(an);
                foreach (var pts in strokes) fixed (FsPointF* pp = pts) Native.FPDFAnnot_AddInkStroke(an, pp, (nuint)pts.Length);
            }
            if (info.Mine != null)
            {
                // a picture lives only in the appearance: keep it, and keep the stored geometry in step
                Translate(info.Mine, dx, dy);
                SetStr(an, MarkKey, JsonSerializer.Serialize(ToStored(info.Mine, g), JsonOpts));
            }
            SetStr(an, "M", PdfNow());
            Native.FPDFPage_CloseAnnot(an);
        }
        finally { Native.FPDF_ClosePage(page); }
    });

    public static void Translate(Markup m, double dx, double dy)
    {
        foreach (var s in m.Strokes) for (int i = 0; i < s.Count; i++) s[i] = new Pt(s[i].X + dx, s[i].Y + dy);
        m.Rect = new VRect(m.Rect.X + dx, m.Rect.Y + dy, m.Rect.W, m.Rect.H);
        for (int i = 0; i < m.Quads.Count; i++) m.Quads[i] = new VRect(m.Quads[i].X + dx, m.Quads[i].Y + dy, m.Quads[i].W, m.Quads[i].H);
    }

    /// <summary>Maps a markup from one bounding box to another (used for resizing).</summary>
    public static void Reshape(Markup m, VRect from, VRect to)
    {
        double sx = from.W > 0 ? to.W / from.W : 1, sy = from.H > 0 ? to.H / from.H : 1;
        Pt P(Pt p) => new(to.X + (p.X - from.X) * sx, to.Y + (p.Y - from.Y) * sy);
        VRect R(VRect r) { var a = P(new Pt(r.X, r.Y)); var b = P(new Pt(r.Right, r.Bottom)); return VRect.FromPoints(a.X, a.Y, b.X, b.Y); }
        foreach (var s in m.Strokes) for (int i = 0; i < s.Count; i++) s[i] = P(s[i]);
        m.Rect = R(m.Rect);
        for (int i = 0; i < m.Quads.Count; i++) m.Quads[i] = R(m.Quads[i]);
    }

    /// <summary>The box a markup covers, in view space.</summary>
    public static VRect Bounds(Markup m)
    {
        VRect? b = null;
        foreach (var s in m.Strokes) foreach (var p in s) b = b is { } r ? r.Union(new VRect(p.X, p.Y, 0, 0)) : new VRect(p.X, p.Y, 0, 0);
        foreach (var q in m.Quads) b = b is { } r ? r.Union(q) : q;
        if (m.Kind is MarkKind.Rect or MarkKind.Ellipse or MarkKind.Cloud or MarkKind.Note or MarkKind.Stamp or MarkKind.TextBox or MarkKind.Picture or MarkKind.Icon
            || (m.Kind == MarkKind.Signature && m.Strokes.Count == 0)) b = b is { } r ? r.Union(m.Rect) : m.Rect;
        return (b ?? m.Rect).Inflate(m.Kind is MarkKind.Pen or MarkKind.Highlighter or MarkKind.Line or MarkKind.Arrow or MarkKind.Signature ? m.Width / 2 + 0.5 : 0);
    }

    unsafe int CreateAnnot(IntPtr page, PageGeom g, Markup m, bool keepDates = false)
    {
        int subtype = m.Kind switch
        {
            MarkKind.Highlight => 9, MarkKind.Underline => 10, MarkKind.Squiggly => 11, MarkKind.StrikeOut => 12,
            MarkKind.Rect => 5, MarkKind.Ellipse => 6, MarkKind.Note => 1,
            MarkKind.Stamp or MarkKind.TextBox or MarkKind.Picture or MarkKind.Icon => 13,
            MarkKind.Signature => m.Strokes.Count > 0 ? 15 : 13,
            _ => 15, // pen, highlighter, line, arrow, cloud: drawings
        };
        var an = Native.FPDFPage_CreateAnnot(page, subtype);
        if (an == IntPtr.Zero) throw new InvalidOperationException("The markup could not be added.");
        try
        {
            uint alpha = (uint)Math.Clamp(Math.Round(m.Opacity * 255), 0, 255);
            uint c = m.Color;
            Native.FPDFAnnot_SetColor(an, 0, (c >> 16) & 255, (c >> 8) & 255, c & 255, alpha);
            Native.FPDFAnnot_SetFlags(an, 4 /* print */);
            SetStr(an, "T", m.Author);
            SetStr(an, "Contents", m.Contents);
            SetStr(an, "Subj", KindName(m.Kind));
            SetStr(an, "NM", Guid.NewGuid().ToString());
            if (!keepDates) SetStr(an, "CreationDate", PdfNow());
            SetStr(an, "M", PdfNow());

            FsRectF PageRect(VRect r) { var (l, b, rr, t) = g.ToPageRect(r); return new FsRectF { Left = (float)l, Bottom = (float)b, Right = (float)rr, Top = (float)t }; }

            switch (m.Kind)
            {
                case MarkKind.Highlight or MarkKind.Underline or MarkKind.StrikeOut or MarkKind.Squiggly:
                {
                    VRect? all = null;
                    foreach (var q in m.Quads)
                    {
                        // corners: upper-left, upper-right, lower-left, lower-right (as seen)
                        var ul = g.ToPage(q.X, q.Y); var ur = g.ToPage(q.Right, q.Y); var ll = g.ToPage(q.X, q.Bottom); var lr = g.ToPage(q.Right, q.Bottom);
                        var qp = new FsQuadPointsF { X1 = (float)ul.X, Y1 = (float)ul.Y, X2 = (float)ur.X, Y2 = (float)ur.Y, X3 = (float)ll.X, Y3 = (float)ll.Y, X4 = (float)lr.X, Y4 = (float)lr.Y };
                        Native.FPDFAnnot_AppendAttachmentPoints(an, qp);
                        all = all is { } a ? a.Union(q) : q;
                    }
                    if (all is { } box) Native.FPDFAnnot_SetRect(an, PageRect(box.Inflate(1)));
                    break;
                }
                case MarkKind.Rect or MarkKind.Ellipse:
                    Native.FPDFAnnot_SetRect(an, PageRect(m.Rect.Inflate(m.Width / 2)));
                    Native.FPDFAnnot_SetBorder(an, 0, 0, (float)m.Width);
                    if (m.Fill >> 24 > 0) Native.FPDFAnnot_SetColor(an, 1, (m.Fill >> 16) & 255, (m.Fill >> 8) & 255, m.Fill & 255, alpha);
                    break;
                case MarkKind.Note:
                    Native.FPDFAnnot_SetRect(an, PageRect(new VRect(m.Rect.X, m.Rect.Y, 20, 20)));
                    break;
                case MarkKind.Pen or MarkKind.Highlighter or MarkKind.Line or MarkKind.Arrow or MarkKind.Cloud or MarkKind.Signature when subtype == 15:
                {
                    var strokes = m.Kind switch
                    {
                        MarkKind.Arrow => ArrowStrokes(m),
                        MarkKind.Cloud => [CloudStroke(m.Rect, Math.Max(6, m.Width * 3.5))],
                        _ => m.Strokes,
                    };
                    VRect? all = null;
                    foreach (var s in strokes.Where(s => s.Count > 0))
                    {
                        var pts = s.Select(p => { var q = g.ToPage(p.X, p.Y); return new FsPointF((float)q.X, (float)q.Y); }).ToArray();
                        if (pts.Length == 1) pts = [pts[0], new FsPointF(pts[0].X + 0.01f, pts[0].Y)];
                        fixed (FsPointF* pp = pts) Native.FPDFAnnot_AddInkStroke(an, pp, (nuint)pts.Length);
                        foreach (var p in s) all = all is { } a ? a.Union(new VRect(p.X, p.Y, 0, 0)) : new VRect(p.X, p.Y, 0, 0);
                    }
                    if (all is { } box) Native.FPDFAnnot_SetRect(an, PageRect(box.Inflate(m.Width / 2 + 1)));
                    Native.FPDFAnnot_SetBorder(an, 0, 0, (float)m.Width);
                    break;
                }
                case MarkKind.Stamp or MarkKind.TextBox or MarkKind.Picture or MarkKind.Signature or MarkKind.Icon:
                    Native.FPDFAnnot_SetRect(an, PageRect(m.Rect));
                    foreach (var obj in AppearanceObjects(page, g, m)) Native.FPDFAnnot_AppendObject(an, obj);
                    break;
            }

            SetStr(an, MarkKey, JsonSerializer.Serialize(ToStored(m, g), JsonOpts));
            // let PDFium draw the standard appearance now, so it is saved with the file
            TouchRender(page);
            return Native.FPDFPage_GetAnnotIndex(page, an);
        }
        finally { Native.FPDFPage_CloseAnnot(an); }
    }

    static void TouchRender(IntPtr page)
    {
        var bmp = Native.FPDFBitmap_Create(1, 1, 1);
        Native.FPDF_RenderPageBitmap(bmp, page, 0, 0, 1, 1, 0, Pdfium.RenderAnnot);
        Native.FPDFBitmap_Destroy(bmp);
    }

    public static List<List<Pt>> ArrowStrokes(Markup m)
    {
        if (m.Strokes.Count == 0 || m.Strokes[0].Count < 2) return m.Strokes;
        var a = m.Strokes[0][0]; var b = m.Strokes[0][^1];
        double ang = Math.Atan2(b.Y - a.Y, b.X - a.X), len = Math.Max(9, m.Width * 4.5), spread = 0.47;
        var h1 = new Pt(b.X - len * Math.Cos(ang - spread), b.Y - len * Math.Sin(ang - spread));
        var h2 = new Pt(b.X - len * Math.Cos(ang + spread), b.Y - len * Math.Sin(ang + spread));
        return [[a, b], [h1, b, h2]];
    }

    /// <summary>A scalloped outline around a rectangle (Bluebeam-style revision cloud).</summary>
    public static List<Pt> CloudStroke(VRect r, double bump)
    {
        var pts = new List<Pt>();
        var corners = new[] { new Pt(r.X, r.Y), new Pt(r.Right, r.Y), new Pt(r.Right, r.Bottom), new Pt(r.X, r.Bottom), new Pt(r.X, r.Y) };
        double cx = r.X + r.W / 2, cy = r.Y + r.H / 2;
        for (int e = 0; e < 4; e++)
        {
            var a = corners[e]; var b = corners[e + 1];
            double len = Math.Sqrt((b.X - a.X) * (b.X - a.X) + (b.Y - a.Y) * (b.Y - a.Y));
            int n = Math.Max(1, (int)Math.Round(len / (bump * 2)));
            for (int i = 0; i < n; i++)
            {
                var s = new Pt(a.X + (b.X - a.X) * i / n, a.Y + (b.Y - a.Y) * i / n);
                var t = new Pt(a.X + (b.X - a.X) * (i + 1) / n, a.Y + (b.Y - a.Y) * (i + 1) / n);
                var mid = new Pt((s.X + t.X) / 2, (s.Y + t.Y) / 2);
                double rad = Math.Sqrt((t.X - s.X) * (t.X - s.X) + (t.Y - s.Y) * (t.Y - s.Y)) / 2;
                double baseAng = Math.Atan2(s.Y - mid.Y, s.X - mid.X);
                // bulge away from the centre of the rectangle
                double nx = -(t.Y - s.Y), ny = t.X - s.X;
                bool outward = nx * (mid.X - cx) + ny * (mid.Y - cy) > 0;
                for (int k = 0; k <= 10; k++)
                {
                    double ang = baseAng + (outward ? 1 : -1) * Math.PI * k / 10;
                    pts.Add(new Pt(mid.X + rad * Math.Cos(ang), mid.Y + rad * Math.Sin(ang)));
                }
            }
        }
        return pts;
    }

    /// <summary>The drawing of a stamp, text box, typed signature or picture, as page objects in PDF space.</summary>
    unsafe List<IntPtr> AppearanceObjects(IntPtr page, PageGeom g, Markup m)
    {
        var objs = new List<IntPtr>();
        uint c = m.Color, a = (uint)Math.Clamp(Math.Round(m.Opacity * 255), 0, 255);
        var r = m.Rect;
        var right = g.RightDir; var up = g.UpDir;
        var rot = new Affine(right.X, right.Y, up.X, up.Y, 0, 0);

        IntPtr RectPath(VRect vr, double radius, uint stroke, uint fill, double width)
        {
            // rounded rectangle, drawn in view space and mapped to the page
            var path = IntPtr.Zero;
            double rr = Math.Min(radius, Math.Min(vr.W, vr.H) / 2), k = 0.5523 * rr;
            (float, float) P(double x, double y) { var p = g.ToPage(x, y); return ((float)p.X, (float)p.Y); }
            var s = P(vr.X + rr, vr.Y);
            path = Native.FPDFPageObj_CreateNewPath(s.Item1, s.Item2);
            void L(double x, double y) { var p = P(x, y); Native.FPDFPath_LineTo(path, p.Item1, p.Item2); }
            void C(double x1, double y1, double x2, double y2, double x3, double y3) { var p1 = P(x1, y1); var p2 = P(x2, y2); var p3 = P(x3, y3); Native.FPDFPath_BezierTo(path, p1.Item1, p1.Item2, p2.Item1, p2.Item2, p3.Item1, p3.Item2); }
            L(vr.Right - rr, vr.Y); C(vr.Right - rr + k, vr.Y, vr.Right, vr.Y + rr - k, vr.Right, vr.Y + rr);
            L(vr.Right, vr.Bottom - rr); C(vr.Right, vr.Bottom - rr + k, vr.Right - rr + k, vr.Bottom, vr.Right - rr, vr.Bottom);
            L(vr.X + rr, vr.Bottom); C(vr.X + rr - k, vr.Bottom, vr.X, vr.Bottom - rr + k, vr.X, vr.Bottom - rr);
            L(vr.X, vr.Y + rr); C(vr.X, vr.Y + rr - k, vr.X + rr - k, vr.Y, vr.X + rr, vr.Y);
            Native.FPDFPath_Close(path);
            bool hasFill = fill >> 24 > 0, hasStroke = width > 0 && stroke >> 24 > 0;
            if (hasFill) Native.FPDFPageObj_SetFillColor(path, (fill >> 16) & 255, (fill >> 8) & 255, fill & 255, (fill >> 24) * a / 255);
            if (hasStroke) { Native.FPDFPageObj_SetStrokeColor(path, (stroke >> 16) & 255, (stroke >> 8) & 255, stroke & 255, a); Native.FPDFPageObj_SetStrokeWidth(path, (float)width); }
            Native.FPDFPath_SetDrawMode(path, hasFill ? 1 : 0, hasStroke ? 1 : 0);
            return path;
        }

        IntPtr Text(string text, double size, PdfFontSpec font, double vx, double vy)
        {
            var f = LoadFont(font);
            var p = g.ToPage(vx, vy);
            return MakeText(f, size, text, rot, p.X, p.Y, (a << 24) | (c & 0xFFFFFF), font);
        }

        // measures a line by making it and asking for its box
        double Width(string text, double size, PdfFontSpec font)
        {
            var t = Text(text, size, font, 0, 0);
            Native.FPDFPageObj_GetBounds(t, out var l, out var b, out var rr, out var tt);
            Native.FPDFPageObj_Destroy(t);
            var v = g.ToViewRect(l, b, rr, tt);
            return v.W;
        }

        PdfFontSpec FontFor(string key, string fallback) => (key.Length > 0 ? FontResolver?.Invoke(key) : null) ?? FontResolver?.Invoke(fallback) ?? new PdfFontSpec { Key = "std:Helvetica-Bold", Standard = "Helvetica-Bold" };

        switch (m.Kind)
        {
            case MarkKind.Stamp:
            {
                var font = FontFor(m.FontKey, "std:Helvetica-Bold");
                double pad = Math.Max(3, r.H * 0.08);
                objs.Add(RectPath(r.Inflate(-1.5), Math.Min(8, r.H * 0.18), c, m.Fill, Math.Max(1.5, r.H * 0.05)));
                bool two = m.SubText.Length > 0;
                double mainH = two ? r.H * 0.5 : r.H * 0.62;
                double size = mainH;
                double w = Width(m.Text, size, font);
                if (w > r.W - 2 * pad) size *= (r.W - 2 * pad) / w;
                w = Width(m.Text, size, font);
                double baseY = two ? r.Y + pad + size * 0.85 : r.Y + (r.H + size * 0.7) / 2;
                objs.Add(Text(m.Text, size, font, r.X + (r.W - w) / 2, baseY));
                if (two)
                {
                    var sf = FontFor("", "std:Helvetica");
                    double ss = Math.Min(r.H * 0.22, size * 0.5);
                    double sw = Width(m.SubText, ss, sf);
                    if (sw > r.W - 2 * pad) { ss *= (r.W - 2 * pad) / sw; sw = Width(m.SubText, ss, sf); }
                    objs.Add(Text(m.SubText, ss, sf, r.X + (r.W - sw) / 2, r.Bottom - pad - ss * 0.2));
                }
                break;
            }
            case MarkKind.TextBox:
            {
                var font = FontFor(m.FontKey, "std:Helvetica");
                if (m.Fill >> 24 > 0 || m.Width > 0) objs.Add(RectPath(r, 0, c, m.Fill, m.Width));
                double y = r.Y + 3 + m.FontSize * 0.9;
                foreach (var line in m.Text.Replace("\r", "").Split('\n'))
                {
                    if (line.Length > 0) objs.Add(Text(line, m.FontSize, font, r.X + 4, y));
                    y += m.FontSize * 1.25;
                }
                break;
            }
            case MarkKind.Signature when m.Image == null:
            {
                var font = FontFor(m.FontKey, "std:Times-Italic");
                double size = r.H * 0.7;
                double w = Width(m.Text, size, font);
                if (w > r.W) size *= r.W / w;
                w = Width(m.Text, size, font);
                objs.Add(Text(m.Text, size, font, r.X + (r.W - w) / 2, r.Y + r.H * 0.72));
                break;
            }
            case MarkKind.Icon:
            {
                if (GlyphResolver?.Invoke(m.FontKey, m.Text) is not { } glyph || glyph.Box.IsEmpty) break;
                // fit the outline into the box, keeping its shape, centred
                double s = Math.Min(r.W / glyph.Box.W, r.H / glyph.Box.H);
                double ox = r.X + (r.W - glyph.Box.W * s) / 2 - glyph.Box.X * s, oy = r.Y + (r.H - glyph.Box.H * s) / 2 - glyph.Box.Y * s;
                (float, float) P(double x, double y) { var p = g.ToPage(ox + x * s, oy + y * s); return ((float)p.X, (float)p.Y); }
                var path = IntPtr.Zero;
                foreach (var op in glyph.Ops)
                {
                    var p1 = P(op.X1, op.Y1);
                    if (path == IntPtr.Zero) path = Native.FPDFPageObj_CreateNewPath(p1.Item1, p1.Item2);
                    switch (op.Verb)
                    {
                        case PathVerb.Move: Native.FPDFPath_MoveTo(path, p1.Item1, p1.Item2); break;
                        case PathVerb.Line: Native.FPDFPath_LineTo(path, p1.Item1, p1.Item2); break;
                        case PathVerb.Cubic: { var p2 = P(op.X2, op.Y2); var p3 = P(op.X3, op.Y3); Native.FPDFPath_BezierTo(path, p1.Item1, p1.Item2, p2.Item1, p2.Item2, p3.Item1, p3.Item2); break; }
                        case PathVerb.Close: Native.FPDFPath_Close(path); break;
                    }
                }
                if (path == IntPtr.Zero) break;
                Native.FPDFPageObj_SetFillColor(path, (c >> 16) & 255, (c >> 8) & 255, c & 255, a);
                Native.FPDFPath_SetDrawMode(path, 2 /* non-zero winding */, 0);
                objs.Add(path);
                break;
            }
            case MarkKind.Picture or MarkKind.Signature:
            {
                if (m.Image is not { } img) break;
                var obj = Native.FPDFPageObj_NewImageObj(doc);
                fixed (byte* px = img.Bgra)
                {
                    var bmp = Native.FPDFBitmap_CreateEx(img.Width, img.Height, 4, (IntPtr)px, img.Width * 4);
                    var pg = page;
                    Native.FPDFImageObj_SetBitmap(&pg, 1, obj, bmp);
                    Native.FPDFBitmap_Destroy(bmp);
                }
                var o = g.ToPage(r.X, r.Bottom);
                var xa = g.ViewToPage.ApplyVector(r.W, 0);
                var ya = g.ViewToPage.ApplyVector(0, -r.H);
                Native.FPDFImageObj_SetMatrix(obj, xa.X, xa.Y, ya.X, ya.Y, o.X, o.Y);
                objs.Add(obj);
                break;
            }
        }
        return objs;
    }

    // ── storage format (PDF space, so it survives page turns) ───────────────

    static readonly JsonSerializerOptions JsonOpts = new() { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault };

    sealed class StoredMarkup
    {
        public string k { get; set; } = "";
        public List<double[]>? s { get; set; }
        public double[]? r { get; set; }
        public List<double[]>? q { get; set; }
        public uint c { get; set; }
        public uint f { get; set; }
        public double w { get; set; }
        public double o { get; set; } = 1;
        public string? t { get; set; }
        public string? st { get; set; }
        public string? fk { get; set; }
        public double fs { get; set; }
        public bool img { get; set; }
    }

    static StoredMarkup ToStored(Markup m, PageGeom g)
    {
        double[] R(VRect v) { var (l, b, r, t) = g.ToPageRect(v); return [Math.Round(l, 2), Math.Round(b, 2), Math.Round(r, 2), Math.Round(t, 2)]; }
        return new StoredMarkup
        {
            k = m.Kind.ToString(),
            s = m.Strokes.Count == 0 ? null : m.Strokes.Select(st => st.SelectMany(p => { var q = g.ToPage(p.X, p.Y); return new[] { Math.Round(q.X, 2), Math.Round(q.Y, 2) }; }).ToArray()).ToList(),
            r = m.Rect.IsEmpty && m.Rect.X == 0 ? null : R(m.Rect),
            q = m.Quads.Count == 0 ? null : m.Quads.Select(R).ToList(),
            c = m.Color, f = m.Fill, w = m.Width, o = m.Opacity,
            t = m.Text.Length == 0 ? null : m.Text, st = m.SubText.Length == 0 ? null : m.SubText,
            fk = m.FontKey.Length == 0 ? null : m.FontKey, fs = m.FontSize, img = m.Image != null,
        };
    }

    static Markup FromStored(StoredMarkup s, PageGeom g)
    {
        VRect R(double[] a) => g.ToViewRect(a[0], a[1], a[2], a[3]);
        var m = new Markup
        {
            Kind = Enum.Parse<MarkKind>(s.k), Color = s.c, Fill = s.f, Width = s.w, Opacity = s.o,
            Text = s.t ?? "", SubText = s.st ?? "", FontKey = s.fk ?? "", FontSize = s.fs,
        };
        if (s.s != null) m.Strokes = s.s.Select(a => Enumerable.Range(0, a.Length / 2).Select(i => { var v = g.ToView(a[2 * i], a[2 * i + 1]); return new Pt(v.X, v.Y); }).ToList()).ToList();
        if (s.r != null) m.Rect = R(s.r);
        if (s.q != null) m.Quads = s.q.Select(R).ToList();
        if (s.img) m.Image = new ImageData { Bgra = [], Width = 0, Height = 0 }; // marker: picture is in the appearance only
        return m;
    }
}
