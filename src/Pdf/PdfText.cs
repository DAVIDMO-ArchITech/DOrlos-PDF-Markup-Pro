using System.Text;
using System.Text.RegularExpressions;

namespace PdfMarkupPro.Pdf;

public struct CharInfo
{
    public char C;
    public VRect Box;          // view space, loose box (full line height)
    public double OX, OY;      // origin, view space
    public double Size;        // font size as seen
    public bool Generated;     // a space or line break PDFium inserted
    public int Obj;            // index of the page object that drew it, -1 if inside a group
    public string Font;
    public uint Argb;
    public int Weight;
    public bool Italic;
}

public sealed class PageText
{
    public CharInfo[] Chars = [];
    public string Text = "";   // one char per CharInfo, line breaks as '\n'
}

public sealed record SearchHit(int Page, int Start, int Length, List<VRect> Rects, string Context);

public sealed partial class PdfDoc
{
    readonly Dictionary<int, PageText> textCache = [];

    public PageText GetText(int index)
    {
        lock (Pdfium.Lock)
        {
            if (textCache.TryGetValue(index, out var cached)) return cached;
            var g = Geom(index);
            var pt = WithPage(index, page => ReadText(page, g));
            textCache[index] = pt;
            return pt;
        }
    }

    static unsafe PageText ReadText(IntPtr page, PageGeom g)
    {
        var tp = Native.FPDFText_LoadPage(page);
        if (tp == IntPtr.Zero) return new PageText();
        try
        {
            // object handle → top-level index
            var objIndex = new Dictionary<IntPtr, int>();
            int nObj = Native.FPDFPage_CountObjects(page);
            for (int i = 0; i < nObj; i++) objIndex[Native.FPDFPage_GetObject(page, i)] = i;

            int n = Native.FPDFText_CountChars(tp);
            var chars = new CharInfo[n];
            var sb = new StringBuilder(n);
            var fontName = new byte[256];
            string lastFont = ""; IntPtr lastObj = (IntPtr)(-1);
            for (int i = 0; i < n; i++)
            {
                uint u = Native.FPDFText_GetUnicode(tp, i);
                char c = u is 0 or > 0xFFFF ? ' ' : (char)u;
                if (c == '\r') c = '\n';
                else if (c == '\u00A0') c = ' ';
                ref var ci = ref chars[i];
                ci.C = c;
                ci.Generated = Native.FPDFText_IsGenerated(tp, i) == 1;
                if (Native.FPDFText_GetLooseCharBox(tp, i, out var lb) != 0)
                    ci.Box = g.ToViewRect(lb.Left, lb.Bottom, lb.Right, lb.Top);
                if (Native.FPDFText_GetCharOrigin(tp, i, out var ox, out var oy) != 0)
                    (ci.OX, ci.OY) = g.ToView(ox, oy);
                ci.Size = Native.FPDFText_GetFontSize(tp, i);
                var obj = Native.FPDFText_GetTextObject(tp, i);
                ci.Obj = obj != IntPtr.Zero && objIndex.TryGetValue(obj, out var oi) ? oi : -1;
                if (obj != lastObj)
                {
                    fixed (byte* fb = fontName)
                    {
                        uint len = Native.FPDFText_GetFontInfo(tp, i, fb, (uint)fontName.Length, out var flags);
                        lastFont = len > 1 ? Encoding.UTF8.GetString(fontName, 0, (int)Math.Min(len - 1, (uint)fontName.Length)).TrimEnd('\0') : "";
                        ci.Italic = (flags & 64) != 0;
                    }
                    lastObj = obj;
                }
                else if (i > 0) ci.Italic = chars[i - 1].Italic;
                ci.Font = lastFont;
                ci.Weight = Native.FPDFText_GetFontWeight(tp, i);
                if (Native.FPDFText_GetFillColor(tp, i, out var r, out var gg, out var b, out var a) != 0)
                    ci.Argb = (a << 24) | (r << 16) | (gg << 8) | b;
                else ci.Argb = 0xFF000000;
                sb.Append(c == '\n' && i > 0 && chars[i - 1].C == '\n' ? '\n' : c);
            }
            return new PageText { Chars = chars, Text = sb.ToString() };
        }
        finally { Native.FPDFText_ClosePage(tp); }
    }

    /// <summary>The character under a point (view space), or −1. tolerance in points.</summary>
    public int CharAt(int page, double x, double y, double tolerance = 0)
    {
        var t = GetText(page);
        int best = -1; double bestD = double.MaxValue;
        for (int i = 0; i < t.Chars.Length; i++)
        {
            var c = t.Chars[i];
            if (c.Box.IsEmpty) continue;
            if (c.Box.Contains(x, y)) return i;
            if (tolerance <= 0) continue;
            double dx = x < c.Box.X ? c.Box.X - x : x > c.Box.Right ? x - c.Box.Right : 0;
            double dy = y < c.Box.Y ? c.Box.Y - y : y > c.Box.Bottom ? y - c.Box.Bottom : 0;
            double d = dx * dx + dy * dy;
            if (d < bestD && d <= tolerance * tolerance) { bestD = d; best = i; }
        }
        return best;
    }

    /// <summary>Rectangles covering chars start..end (inclusive), merged per line.</summary>
    public List<VRect> RangeRects(int page, int start, int end)
    {
        var t = GetText(page);
        var list = new List<VRect>();
        if (start > end) (start, end) = (end, start);
        start = Math.Max(0, start); end = Math.Min(t.Chars.Length - 1, end);
        VRect? cur = null;
        for (int i = start; i <= end; i++)
        {
            var c = t.Chars[i];
            if (c.Box.IsEmpty || c.C == '\n') continue;
            if (cur is { } r && SameLine(r, c.Box)) cur = r.Union(c.Box);
            else { if (cur is { } done) list.Add(done); cur = c.Box; }
        }
        if (cur is { } last) list.Add(last);
        return list;
    }

    static bool SameLine(VRect a, VRect b)
    {
        double overlap = Math.Min(a.Bottom, b.Bottom) - Math.Max(a.Y, b.Y);
        return overlap > 0.5 * Math.Min(a.H, b.H) && b.X >= a.X - 2 && b.X - a.Right < Math.Max(a.H, b.H) * 3;
    }

    public string RangeText(int page, int start, int end)
    {
        var t = GetText(page);
        if (start > end) (start, end) = (end, start);
        start = Math.Max(0, start); end = Math.Min(t.Chars.Length - 1, end);
        if (end < start) return "";
        return t.Text.Substring(start, end - start + 1).Replace("\n", Environment.NewLine);
    }

    /// <summary>Finds text on every page. Line breaks in the PDF count as spaces.</summary>
    public List<SearchHit> Search(string query, bool matchCase, bool wholeWord, bool regex, int maxHits = 5000)
    {
        var hits = new List<SearchHit>();
        if (string.IsNullOrWhiteSpace(query)) return hits;
        string pattern = regex ? query : Regex.Escape(query).Replace("\\ ", "\\s+");
        if (wholeWord) pattern = $@"(?<![\p{{L}}\p{{N}}]){pattern}(?![\p{{L}}\p{{N}}])";
        Regex re;
        try { re = new Regex(pattern, (matchCase ? RegexOptions.None : RegexOptions.IgnoreCase) | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2)); }
        catch (ArgumentException) { return hits; }
        for (int p = 0; p < PageCount && hits.Count < maxHits; p++)
        {
            var t = GetText(p);
            var flat = t.Text.Replace('\n', ' ');
            foreach (Match m in re.Matches(flat))
            {
                if (m.Length == 0) continue;
                int s = Math.Max(0, m.Index - 30), e = Math.Min(flat.Length, m.Index + m.Length + 30);
                var ctx = (s > 0 ? "…" : "") + flat[s..e].Trim() + (e < flat.Length ? "…" : "");
                hits.Add(new SearchHit(p, m.Index, m.Length, RangeRects(p, m.Index, m.Index + m.Length - 1), ctx));
                if (hits.Count >= maxHits) break;
            }
        }
        return hits;
    }

    /// <summary>All the characters each font is used for in this document (pages read so far plus the given page).
    /// Used to decide whether an edit can keep the PDF's own font.</summary>
    public Dictionary<string, HashSet<char>> CharsByFont(IEnumerable<int> pages)
    {
        var map = new Dictionary<string, HashSet<char>>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in pages)
            foreach (var c in GetText(p).Chars)
            {
                if (c.Generated || string.IsNullOrEmpty(c.Font)) continue;
                if (!map.TryGetValue(c.Font, out var set)) map[c.Font] = set = [];
                set.Add(c.C);
            }
        return map;
    }
}
