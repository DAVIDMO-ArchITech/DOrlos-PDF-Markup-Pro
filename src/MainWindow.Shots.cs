using PdfMarkupPro.Services;
using PdfMarkupPro.Views;

namespace PdfMarkupPro;

public partial class MainWindow
{
    public IEnumerable<DocumentTab> OpenDocs() => tabs.ToList();

    /// <summary>The steps behind the README screenshots (run with --shots). Markups are added to the open copy only.</summary>
    public async Task ShotsScript(string outDir)
    {
        if (active is not { } tab) return;
        var v = tab.View; var d = tab.Doc;
        void Shot(string name) => Screenshots.Capture(this, Path.Combine(outDir, name));
        VRect First(string text) { var h = d.Search(text, false, false, false); return h.Count > 0 ? h[0].Rects[0] : new VRect(72, 72, 100, 14); }
        string author = Settings.Current.Author = "Reviewer"; // never the PC's user name in public screenshots

        var inv = First("Invoice");
        d.AddMarkup(0, new Markup { Kind = MarkKind.Highlight, Quads = [inv], Color = 0xFFFFD60A, Author = author });
        var total = First("Total due");
        d.AddMarkup(0, new Markup { Kind = MarkKind.Underline, Quads = d.Search("Total due", false, false, false)[0].Rects, Color = 0xFF2563EB, Author = author });
        d.AddMarkup(0, new Markup { Kind = MarkKind.Arrow, Strokes = [[new Pt(total.Right + 120, total.Y - 30), new Pt(total.Right + 12, total.Y + total.H / 2)]], Color = 0xFFDC2F3C, Width = 2.5, Author = author });
        d.AddMarkup(0, new Markup { Kind = MarkKind.Note, Rect = new VRect(total.Right + 126, total.Y - 44, 20, 20), Color = 0xFFFFD60A, Contents = "Check the due date with accounting.", Author = author });
        d.AddMarkup(0, new Markup { Kind = MarkKind.Stamp, Rect = new VRect(390, 640, 170, 50), Text = "APPROVED", SubText = $"{author} · {DateTime.Now:MMM d, yyyy}", Color = 0xFF16A34A, Width = 2, FontKey = "std:Helvetica|b", Author = author });
        d.AddMarkup(0, new Markup { Kind = MarkKind.Signature, Rect = new VRect(80, 655, 170, 44), Text = "Jane Example", FontKey = "b:Great Vibes", Color = 0xFF1E3A8A, Author = author });
        var icons = IconCatalog.Get("fontawesome-solid");
        foreach (var (name, x, col) in new[] { ("print", 300.0, 0xFF2563EBu), ("laptop", 330.0, 0xFF16A34Au), ("user-tie", 360.0, 0xFFDC2F3Cu) })
            if (icons?.Icons.FirstOrDefault(i => i.Name == name) is { } ic)
                d.AddMarkup(0, new Markup { Kind = MarkKind.Icon, Rect = new VRect(x, 662, 22, 22), Text = ic.Glyph, FontKey = "icon:fontawesome-solid", Color = col, Author = author, Contents = name });
        d.AddMarkup(0, new Markup { Kind = MarkKind.Cloud, Rect = new VRect(380, 360, 170, 110), Color = 0xFFDC2F3C, Width = 2, Author = author });
        await Screenshots.Settle(1500);
        v.Tool = ToolKind.Highlight;
        v.SetZoom(v.Zoom, null, "page"); v.FitZoom();
        await Screenshots.Settle(1500);
        Shot("markup.png");
        v.SetZoom(v.Zoom, null, "width"); v.FitZoom();

        tab.Side.Show("comments");
        v.SelectMarkup(0, d.GetAnnots(0).Count - 1);
        await Screenshots.Settle(1200);
        Shot("comments.png");

        tab.Side.Show("fonts");
        v.Tool = ToolKind.Edit;
        await Screenshots.Settle(1500);
        Shot("edit.png");

        v.Tool = ToolKind.Redact;
        var hits = d.Search("555-0100", false, false, false).Concat(d.Search("jane@example.com", false, false, false)).ToList();
        foreach (var g in hits.GroupBy(h => h.Page)) v.AddRedactMarks(g.Key, g.SelectMany(h => h.Rects).Select(r => r.Inflate(0.5)).ToList());
        tab.Side.Show("pages");
        await Screenshots.Settle(1200);
        Shot("redact.png");
    }
}
