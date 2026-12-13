using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using PdfMarkupPro.Services;

namespace PdfMarkupPro.Views;

public enum ToolKind
{
    Select, Hand, Edit, AddText, Whiteout, Redact,
    Highlight, Underline, StrikeOut, Squiggly, Pen, Highlighter,
    Rect, Ellipse, Line, Arrow, Cloud, Note, TextBox, Stamp, Signature, Picture, Icon,
}

/// <summary>
/// Shows every page of one PDF in a scrolling column, renders them in the background at the current zoom,
/// and turns mouse and keyboard input into edits for the active tool.
/// </summary>
public sealed partial class DocumentView : Grid
{
    public const double Gap = 14, Margin0 = 24;

    public PdfDoc Doc { get; }
    readonly ScrollViewer scroll;
    readonly PagesPanel panel;
    readonly List<double> tops = [];
    readonly List<Size> sizes = [];           // page size in points (as displayed)
    readonly Dictionary<int, PageView> views = [];
    readonly SemaphoreSlim renderGate = new(1, 1);
    readonly DispatcherTimer detailTimer;
    int generation;
    double zoom = 1;

    public event Action? ZoomChanged, PageChanged, SelectionChanged, DocumentChanged, ToolChanged;
    public event Action<string>? Message;

    public DocumentView(PdfDoc doc)
    {
        Doc = doc;
        Focusable = true;
        FocusVisualStyle = null;
        SetResourceReference(BackgroundProperty, "DeskBrush");
        panel = new PagesPanel(this);
        scroll = new ScrollViewer
        {
            Content = panel, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            CanContentScroll = false, Focusable = false, PanningMode = PanningMode.Both,
        };
        Children.Add(scroll);
        scroll.ScrollChanged += (_, e) =>
        {
            UpdateVisible();
            if (e.VerticalChange != 0 || e.ViewportHeightChange != 0) UpdateCurrentPage();
            if (e.ViewportWidthChange != 0 && ZoomMode != "custom") FitZoom();
        };
        detailTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(120), DispatcherPriority.Background, (_, _) => { detailTimer!.Stop(); RequestRenders(); }, Dispatcher);
        doc.Changed += c => Dispatcher.InvokeAsync(() => OnDocChanged(c));
        Relayout();
        Loaded += (_, _) => FitZoom();
        SetupInput();
    }

    // ── layout ───────────────────────────────────────────────────────────────

    /// <summary>Device-independent pixels per PDF point at the current zoom.</summary>
    public double Scale => zoom * 96.0 / 72.0;
    public double Zoom => zoom;
    /// <summary>"width", "page" or "custom".</summary>
    public string ZoomMode { get; private set; } = Settings.Current.ZoomMode;
    public int PageCount => sizes.Count;
    public int CurrentPage { get; private set; }
    internal double ContentWidth => Math.Max(scroll.ViewportWidth, (sizes.Count == 0 ? 0 : sizes.Max(s => s.Width)) * Scale + 2 * Margin0);
    internal double ContentHeight => sizes.Count == 0 ? 0 : tops[^1] + sizes[^1].Height * Scale + Margin0;
    public Size PageSize(int i) => sizes[i];

    internal Rect PageRect(int i)
    {
        double w = sizes[i].Width * Scale, h = sizes[i].Height * Scale;
        return new Rect(Math.Max(Margin0, (ContentWidth - w) / 2), tops[i], w, h);
    }

    void Relayout()
    {
        sizes.Clear();
        for (int i = 0; i < Doc.PageCount; i++) { var g = Doc.Geom(i); sizes.Add(new Size(g.Width, g.Height)); }
        RecomputeTops();
    }

    void RecomputeTops()
    {
        tops.Clear();
        double y = Margin0;
        foreach (var s in sizes) { tops.Add(y); y += s.Height * Scale + Gap; }
        panel.InvalidateMeasure();
        panel.InvalidateArrange();
        UpdateVisible();
    }

    public void SetZoom(double z, Point? anchorInView = null, string mode = "custom")
    {
        z = Math.Clamp(z, 0.08, 64);
        ZoomMode = mode;
        if (mode != "custom") Settings.Current.ZoomMode = mode;
        if (Math.Abs(z - zoom) < 1e-4) { ZoomChanged?.Invoke(); return; }
        // keep the spot under the mouse (or the top of the current page) where it is
        var anchor = anchorInView ?? new Point(scroll.ViewportWidth / 2, 0);
        var docPt = new Point(scroll.HorizontalOffset + anchor.X, scroll.VerticalOffset + anchor.Y);
        int page = PageAtY(docPt.Y);
        Point? inPage = page >= 0 ? new Point((docPt.X - PageRect(page).X) / Scale, (docPt.Y - tops[page]) / Scale) : null;
        zoom = z;
        RecomputeTops();
        panel.UpdateLayout();
        if (page >= 0 && inPage is { } ip)
        {
            var r = PageRect(page);
            scroll.ScrollToHorizontalOffset(r.X + ip.X * Scale - anchor.X);
            scroll.ScrollToVerticalOffset(r.Y + ip.Y * Scale - anchor.Y);
        }
        ZoomChanged?.Invoke();
    }

    public void FitZoom()
    {
        if (sizes.Count == 0 || scroll.ViewportWidth <= 0) return;
        var s = sizes[Math.Clamp(CurrentPage, 0, sizes.Count - 1)];
        double availW = scroll.ViewportWidth - 2 * Margin0, availH = scroll.ViewportHeight - 2 * Gap;
        double byWidth = availW / (s.Width * 96 / 72), byPage = Math.Min(byWidth, availH / (s.Height * 96 / 72));
        if (ZoomMode == "width") SetZoom(Math.Min(byWidth, 4), null, "width");
        else if (ZoomMode == "page") { SetZoom(byPage, null, "page"); GoToPage(CurrentPage); }
    }

    public void ZoomBy(double factor, Point? anchor = null) => SetZoom(SnapZoom(zoom * factor, factor > 1), anchor);

    static double SnapZoom(double z, bool up)
    {
        double[] steps = [0.1, 0.25, 0.33, 0.5, 0.67, 0.75, 0.9, 1, 1.1, 1.25, 1.5, 1.75, 2, 2.5, 3, 4, 5, 6, 8, 12, 16, 24, 32, 64];
        return up ? steps.FirstOrDefault(s => s >= z - 0.01, z) : steps.LastOrDefault(s => s <= z + 0.01, z);
    }

    int PageAtY(double y)
    {
        if (tops.Count == 0) return -1;
        int lo = 0, hi = tops.Count - 1;
        while (lo < hi) { int mid = (lo + hi + 1) / 2; if (tops[mid] <= y) lo = mid; else hi = mid - 1; }
        return lo;
    }

    void UpdateCurrentPage()
    {
        int p = PageAtY(scroll.VerticalOffset + scroll.ViewportHeight * 0.35);
        if (p >= 0 && p != CurrentPage) { CurrentPage = p; PageChanged?.Invoke(); }
    }

    public void GoToPage(int index, double yPt = 0)
    {
        if (sizes.Count == 0) return;
        index = Math.Clamp(index, 0, sizes.Count - 1);
        scroll.ScrollToVerticalOffset(tops[index] - (yPt > 0 ? scroll.ViewportHeight / 3 : Gap) + yPt * Scale);
        CurrentPage = index;
        PageChanged?.Invoke();
    }

    /// <summary>Scrolls so a spot on a page is in view (used by search and the comments list).</summary>
    public void Reveal(int page, VRect r)
    {
        var pr = PageRect(page);
        double top = pr.Y + r.Y * Scale, left = pr.X + r.X * Scale;
        if (top < scroll.VerticalOffset + 40 || top + r.H * Scale > scroll.VerticalOffset + scroll.ViewportHeight - 40)
            scroll.ScrollToVerticalOffset(top - scroll.ViewportHeight / 3);
        if (left < scroll.HorizontalOffset || left + r.W * Scale > scroll.HorizontalOffset + scroll.ViewportWidth)
            scroll.ScrollToHorizontalOffset(left - scroll.ViewportWidth / 4);
    }

    public void ScrollPage(int dir) => scroll.ScrollToVerticalOffset(scroll.VerticalOffset + dir * scroll.ViewportHeight * 0.9);

    // ── visible pages and rendering ─────────────────────────────────────────

    void UpdateVisible()
    {
        if (tops.Count == 0) return;
        double y0 = scroll.VerticalOffset - scroll.ViewportHeight * 0.5, y1 = scroll.VerticalOffset + scroll.ViewportHeight * 1.5;
        int first = Math.Max(0, PageAtY(y0)), last = Math.Max(0, PageAtY(y1));
        foreach (var k in views.Keys.Where(k => k < first - 1 || k > last + 1).ToList())
        {
            panel.Children.Remove(views[k]);
            views.Remove(k);
        }
        for (int i = first; i <= last && i < sizes.Count; i++)
        {
            if (views.ContainsKey(i)) continue;
            var v = new PageView(this, i);
            views[i] = v;
            panel.Children.Insert(0, v);
        }
        panel.InvalidateArrange();
        detailTimer.Stop();
        detailTimer.Start();
        RequestRenders(onlyMissing: true);
    }

    void RequestRenders(bool onlyMissing = false)
    {
        double dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
        double target = Scale * dpi;
        var viewport = new Rect(scroll.HorizontalOffset, scroll.VerticalOffset, scroll.ViewportWidth, scroll.ViewportHeight);
        foreach (var v in views.Values.OrderBy(v => Math.Abs(v.Index - CurrentPage)))
        {
            var pr = PageRect(v.Index);
            bool onScreen = pr.IntersectsWith(viewport);
            // full page bitmap, capped so a huge zoom does not need gigabytes
            double full = Math.Min(target, Math.Sqrt(24e6 / Math.Max(1, sizes[v.Index].Width * sizes[v.Index].Height)));
            if (v.FullScale != full && !(onlyMissing && v.Full != null)) _ = RenderFull(v, full);
            // sharp detail for just the visible part when zoomed in past the cap
            if (full < target - 0.01 && onScreen && !onlyMissing)
            {
                var vis = Rect.Intersect(pr, viewport);
                vis.Inflate(scroll.ViewportWidth * 0.25, scroll.ViewportHeight * 0.25);
                vis = Rect.Intersect(vis, pr);
                var local = new Rect((vis.X - pr.X) / Scale, (vis.Y - pr.Y) / Scale, vis.Width / Scale, vis.Height / Scale);
                if (v.DetailScale != target || !v.DetailRect.Contains(local)) _ = RenderDetail(v, target, local);
            }
            else if (full >= target - 0.01 && v.Detail != null) { v.Detail = null; v.InvalidateVisual(); }
        }
    }

    async Task RenderFull(PageView v, double scale)
    {
        int gen = generation;
        v.FullScale = scale;
        await renderGate.WaitAsync();
        try
        {
            if (gen != generation || !views.ContainsValue(v)) { v.FullScale = 0; return; }
            int index = v.Index;
            var r = await Task.Run(() => Doc.Render(index, scale));
            if (gen != generation) { v.FullScale = 0; return; }
            v.Full = ToBitmap(r);
            v.InvalidateVisual();
        }
        catch { v.FullScale = 0; }
        finally { renderGate.Release(); }
    }

    async Task RenderDetail(PageView v, double scale, Rect localPt)
    {
        int gen = generation;
        v.DetailScale = scale; v.DetailRect = localPt;
        await renderGate.WaitAsync();
        try
        {
            if (gen != generation || !views.ContainsValue(v)) return;
            int index = v.Index;
            var region = ((int)(localPt.X * scale), (int)(localPt.Y * scale), (int)Math.Ceiling(localPt.Width * scale), (int)Math.Ceiling(localPt.Height * scale));
            var r = await Task.Run(() => Doc.Render(index, scale, region));
            if (gen != generation || v.DetailRect != localPt) return;
            v.Detail = ToBitmap(r);
            v.DetailRectShown = new Rect(region.Item1 / scale, region.Item2 / scale, r.Width / scale, r.Height / scale);
            v.InvalidateVisual();
        }
        catch { }
        finally { renderGate.Release(); }
    }

    internal static BitmapSource ToBitmap(RenderedPage r)
    {
        var b = BitmapSource.Create(r.Width, r.Height, 96, 96, PixelFormats.Bgra32, null, r.Pixels, r.Stride);
        b.Freeze();
        return b;
    }

    /// <summary>Re-renders pages after an edit. Old pictures stay until the new ones are ready, so nothing flickers.</summary>
    void OnDocChanged(DocChange c)
    {
        generation++;
        ClearCaches(c.Pages);
        if (c.Structural)
        {
            foreach (var v in views.Values) panel.Children.Remove(v);
            views.Clear();
            ClearSelection();
            Relayout();
            if (ZoomMode != "custom") FitZoom();
        }
        else
        {
            foreach (var p in c.Pages!) if (views.TryGetValue(p, out var v)) { v.FullScale = 0; v.DetailScale = 0; }
            RequestRenders();
        }
        DocumentChanged?.Invoke();
    }

    internal void RedrawOverlays()
    {
        foreach (var v in views.Values) v.InvalidateVisual();
    }

    internal void RedrawOverlay(int page)
    {
        if (views.TryGetValue(page, out var v)) v.InvalidateVisual();
    }

    void Say(string text) => Message?.Invoke(text);

    // ── the panel that holds page views and floating editors ────────────────

    internal sealed class PagesPanel(DocumentView owner) : Panel
    {
        public readonly Dictionary<UIElement, (int Page, VRect At)> Floating = [];

        protected override Size MeasureOverride(Size available)
        {
            foreach (UIElement c in Children) c.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            return new Size(owner.ContentWidth, owner.ContentHeight);
        }

        protected override Size ArrangeOverride(Size final)
        {
            foreach (UIElement c in Children)
            {
                if (c is PageView pv) c.Arrange(owner.PageRect(pv.Index));
                else if (Floating.TryGetValue(c, out var f) && f.Page < owner.PageCount)
                {
                    var pr = owner.PageRect(f.Page);
                    var s = owner.Scale;
                    c.Arrange(new Rect(pr.X + f.At.X * s, pr.Y + f.At.Y * s, Math.Max(c.DesiredSize.Width, f.At.W * s), Math.Max(c.DesiredSize.Height, f.At.H * s)));
                }
            }
            return final;
        }
    }

    /// <summary>One page: its rendered picture plus the overlays (selection, search hits, tool previews).</summary>
    internal sealed class PageView : FrameworkElement
    {
        readonly DocumentView owner;
        public readonly int Index;
        public BitmapSource? Full, Detail;
        public double FullScale, DetailScale;
        public Rect DetailRect, DetailRectShown;

        static readonly Brush Shadow1 = Frozen(new SolidColorBrush(Color.FromArgb(40, 0, 0, 0))), Shadow2 = Frozen(new SolidColorBrush(Color.FromArgb(18, 0, 0, 0)));
        static Brush Frozen(Brush b) { b.Freeze(); return b; }

        public PageView(DocumentView owner, int index)
        {
            this.owner = owner; Index = index;
            IsHitTestVisible = false;
        }

        protected override void OnRender(DrawingContext dc)
        {
            var size = new Rect(0, 0, ActualWidth, ActualHeight);
            dc.DrawRectangle(Shadow1, null, new Rect(-1, 0, ActualWidth + 2, ActualHeight + 2));
            dc.DrawRectangle(Shadow2, null, new Rect(-2, 1, ActualWidth + 4, ActualHeight + 4));
            dc.DrawRectangle(Brushes.White, null, size);
            if (Full != null)
            {
                RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);
                dc.DrawImage(Full, size);
            }
            if (Detail != null)
            {
                double s = owner.Scale;
                dc.DrawImage(Detail, new Rect(DetailRectShown.X * s, DetailRectShown.Y * s, DetailRectShown.Width * s, DetailRectShown.Height * s));
            }
            owner.DrawOverlay(dc, Index);
        }
    }
}
