using System.Printing;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace PdfMarkupPro.Views;

/// <summary>Prints pages as sharp pictures rendered for the printer, one PDF page per sheet, fitted and centred.</summary>
public sealed class PdfPaginator(PdfDoc doc, List<int> pages, Size sheet, double dpi, bool markups) : DocumentPaginator
{
    public override bool IsPageCountValid => true;
    public override int PageCount => pages.Count;
    public override Size PageSize { get; set; } = sheet;
    public override IDocumentPaginatorSource? Source => null;

    public override DocumentPage GetPage(int pageNumber)
    {
        int index = pages[pageNumber];
        var g = doc.Geom(index);
        // turn landscape pages to fit a portrait sheet (and the other way round)
        bool turn = (g.Width > g.Height) != (PageSize.Width > PageSize.Height);
        double pw = turn ? g.Height : g.Width, ph = turn ? g.Width : g.Height;
        double margin = 0;
        double fit = Math.Min((PageSize.Width - 2 * margin) / (pw * 96 / 72), (PageSize.Height - 2 * margin) / (ph * 96 / 72));
        double scale = Math.Min(dpi / 72.0, 6000 / Math.Max(g.Width, g.Height));
        var r = doc.Render(index, scale, annotations: markups, printing: true);
        var bmp = DocumentView.ToBitmap(r);
        double w = g.Width * 96 / 72 * fit, h = g.Height * 96 / 72 * fit;
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            if (turn)
            {
                dc.PushTransform(new TranslateTransform((PageSize.Width + h) / 2, (PageSize.Height - w) / 2));
                dc.PushTransform(new RotateTransform(90));
                dc.DrawImage(bmp, new Rect(0, 0, w, h));
                dc.Pop(); dc.Pop();
            }
            else dc.DrawImage(bmp, new Rect((PageSize.Width - w) / 2, (PageSize.Height - h) / 2, w, h));
        }
        return new DocumentPage(visual, PageSize, new Rect(PageSize), new Rect(PageSize));
    }

    /// <summary>Shows the Windows print dialog, then prints.</summary>
    public static void Print(Window owner, PdfDoc doc, int currentPage, string name)
    {
        var dlg = new PrintDialog { UserPageRangeEnabled = true, CurrentPageEnabled = true, MinPage = 1, MaxPage = (uint)doc.PageCount, PageRange = new PageRange(1, doc.PageCount) };
        if (dlg.ShowDialog() != true) return;
        var pages = dlg.PageRangeSelection switch
        {
            PageRangeSelection.CurrentPage => [currentPage],
            PageRangeSelection.UserPages => Enumerable.Range(dlg.PageRange.PageFrom - 1, Math.Max(1, dlg.PageRange.PageTo - dlg.PageRange.PageFrom + 1)).Where(p => p >= 0 && p < doc.PageCount).ToList(),
            _ => Enumerable.Range(0, doc.PageCount).ToList(),
        };
        var size = new Size(dlg.PrintableAreaWidth, dlg.PrintableAreaHeight);
        double dpi = Math.Clamp(dlg.PrintTicket?.PageResolution?.X ?? 300, 150, 600);
        try { dlg.PrintDocument(new PdfPaginator(doc, pages, size, dpi, true), name); }
        catch (Exception ex) { Dialogs.Warn(owner, "Printing failed: " + ex.Message); }
    }
}
