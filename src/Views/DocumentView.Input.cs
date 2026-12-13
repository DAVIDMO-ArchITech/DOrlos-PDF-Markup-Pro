using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using PdfMarkupPro.Services;

namespace PdfMarkupPro.Views;

public sealed class AnnotSelection
{
    public int Page, Index;
    public required AnnotInfo Info;
    public VRect Rect => Info.Mine is { } m ? PdfDoc.Bounds(m) : Info.Rect;
    public bool CanResize => Info.Mine is { } m && m.Kind is not (MarkKind.Highlight or MarkKind.Underline or MarkKind.StrikeOut or MarkKind.Squiggly or MarkKind.Note);
}

public sealed class ObjSelection
{
    public int Page;
    public List<ObjInfo> Objs = [];
    public TextLine? Line;
    public VRect Bounds;
    public bool CanResize => Line == null && Objs.Count == 1 && Objs[0].Kind is ObjKind.Image or ObjKind.Path;
}

/// <summary>Where the style shown in the property bar applies.</summary>
public enum StyleTarget { Tool, Editor, Markup }

public sealed partial class DocumentView
{
    // ── tool state ──────────────────────────────────────────────────────────

    ToolKind tool = ToolKind.Select;
    public ToolKind Tool
    {
        get => tool;
        set
        {
            if (tool == value) return;
            _ = CommitEditor();
            dragMode = Drag.None;
            tool = value;
            if (value != ToolKind.Select) annotSel = null;
            if (value != ToolKind.Edit) objSel = null;
            UpdateCursor(null);
            RedrawOverlays();
            ToolChanged?.Invoke();
            SelectionChanged?.Invoke();
            _ = OnToolActivated();
        }
    }

    public string StampText { get; set; } = "APPROVED";
    public SavedSignature? Signature { get; set; }
    public (string Set, IconInfo Icon)? Icon { get; set; }
    public ImageData? Picture { get; set; }

    public static string StyleName(ToolKind t) => t switch
    {
        ToolKind.AddText => "AddText", ToolKind.Whiteout => "Whiteout",
        ToolKind.Rect or ToolKind.Ellipse or ToolKind.Line or ToolKind.Arrow or ToolKind.Cloud => "Shape",
        _ => t.ToString(),
    };

    public ToolStyle ToolStyle => Settings.Current.StyleFor(StyleName(tool));

    // ── selection state ─────────────────────────────────────────────────────

    AnnotSelection? annotSel;
    ObjSelection? objSel;
    (int Page, int Anchor, int Caret)? textSel;
    readonly Dictionary<int, List<VRect>> redactMarks = [];
    List<SearchHit> hits = [];
    int hitIndex = -1;

    public AnnotSelection? SelectedMarkup => annotSel;
    public ObjSelection? SelectedObjects => objSel;
    public bool HasTextSelection => textSel != null;
    public int RedactMarkCount => redactMarks.Values.Sum(l => l.Count);
    public bool Busy { get; private set; }

    readonly Dictionary<int, List<AnnotInfo>> annotCache = [];
    readonly Dictionary<int, List<TextLine>> lineCache = [];
    readonly Dictionary<int, List<ObjInfo>> objCache = [];

    List<AnnotInfo> Annots(int p) => annotCache.TryGetValue(p, out var a) ? a : annotCache[p] = Doc.GetAnnots(p);
    List<TextLine> Lines(int p) => lineCache.TryGetValue(p, out var a) ? a : lineCache[p] = Doc.GetTextLines(p);
    List<ObjInfo> Objects(int p) => objCache.TryGetValue(p, out var a) ? a : objCache[p] = Doc.GetObjects(p);

    void ClearCaches(IReadOnlyCollection<int>? pages)
    {
        if (pages == null) { annotCache.Clear(); lineCache.Clear(); objCache.Clear(); return; }
        foreach (var p in pages) { annotCache.Remove(p); lineCache.Remove(p); objCache.Remove(p); }
    }

    public void ClearSelection()
    {
        annotSel = null; objSel = null; textSel = null;
        RedrawOverlays();
        SelectionChanged?.Invoke();
    }

    // ── drag state ──────────────────────────────────────────────────────────

    enum Drag { None, Pan, Text, Area, Line, Stroke, MoveAnnot, ResizeAnnot, MoveObj, ResizeObj, Band, MaybeEditLine }
    Drag dragMode;
    int dragPage;
    Point dragStart, dragNow;          // points on the page
    Point panStart; Vector panOffset;
    List<Pt>? stroke;
    int handle = -1;                   // 0..7 resize handles
    bool moved;
    TextLine? pendingLine;

    void SetupInput()
    {
        panel.Background = Brushes.Transparent;
        panel.MouseLeftButtonDown += OnDown;
        panel.MouseMove += OnMove;
        panel.MouseLeftButtonUp += OnUp;
        panel.MouseRightButtonUp += OnRightUp;
        panel.MouseDown += (_, e) => { if (e.ChangedButton == MouseButton.Middle) { StartPan(e); e.Handled = true; } };
        panel.MouseUp += (_, e) => { if (e.ChangedButton == MouseButton.Middle && dragMode == Drag.Pan) { dragMode = Drag.None; panel.ReleaseMouseCapture(); } };
        scroll.PreviewMouseWheel += (_, e) =>
        {
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
            {
                ZoomBy(e.Delta > 0 ? 1.1 : 1 / 1.1, e.GetPosition(scroll));
                e.Handled = true;
            }
        };
        PreviewKeyDown += OnKey;
        PreviewKeyUp += (_, e) => { if (e.Key == Key.Space && spaceHeld) { spaceHeld = false; UpdateCursor(null); } };
    }

    bool spaceHeld;

    (int Page, Point Pt) HitPage(Point inPanel, int clampTo = -1)
    {
        if (clampTo >= 0 && clampTo < sizes.Count)
        {
            var r = PageRect(clampTo);
            return (clampTo, new Point(Math.Clamp((inPanel.X - r.X) / Scale, 0, sizes[clampTo].Width), Math.Clamp((inPanel.Y - r.Y) / Scale, 0, sizes[clampTo].Height)));
        }
        int p = PageAtY(inPanel.Y);
        if (p < 0) return (-1, default);
        var pr = PageRect(p);
        if (!pr.Contains(inPanel)) return (-1, default);
        return (p, new Point((inPanel.X - pr.X) / Scale, (inPanel.Y - pr.Y) / Scale));
    }

    bool InEditor(object? source)
    {
        if (editor == null || source is not DependencyObject d) return false;
        for (var x = d; x != null; x = x is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(x) : LogicalTreeHelper.GetParent(x))
            if (x == editor.Host) return true;
        return false;
    }

    void StartPan(MouseEventArgs e)
    {
        dragMode = Drag.Pan;
        panStart = e.GetPosition(scroll);
        panOffset = new Vector(scroll.HorizontalOffset, scroll.VerticalOffset);
        panel.CaptureMouse();
        panel.Cursor = Cursors.ScrollAll;
    }

    async void OnDown(object sender, MouseButtonEventArgs e)
    {
        if (Busy) return;
        if (InEditor(e.OriginalSource)) return;
        Focus();
        if (editor != null) { e.Handled = true; await CommitEditor(); return; }
        if (tool == ToolKind.Hand || spaceHeld) { StartPan(e); e.Handled = true; return; }

        var (page, pt) = HitPage(e.GetPosition(panel));
        if (page < 0) { ClearSelection(); return; }
        dragPage = page; dragStart = dragNow = pt; moved = false;
        double tol = 4 / Scale;

        switch (tool)
        {
            case ToolKind.Select:
            {
                if (annotSel is { } s && s.Page == page && s.CanResize && HandleAt(s.Rect, pt) is >= 0 and var h) { handle = h; dragMode = Drag.ResizeAnnot; break; }
                var hit = AnnotAt(page, pt);
                if (hit != null)
                {
                    annotSel = new AnnotSelection { Page = page, Index = hit.Index, Info = hit };
                    textSel = null;
                    SelectionChanged?.Invoke();
                    if (e.ClickCount == 2) { dragMode = Drag.None; await EditMarkupText(annotSel); return; }
                    dragMode = Drag.MoveAnnot;
                    break;
                }
                annotSel = null;
                int ci = Doc.CharAt(page, pt.X, pt.Y, 2);
                if (ci >= 0)
                {
                    if (e.ClickCount == 2) { SelectWord(page, ci); dragMode = Drag.None; break; }
                    if (e.ClickCount == 3) { SelectLine(page, ci); dragMode = Drag.None; break; }
                    textSel = (page, ci, ci);
                    dragMode = Drag.Text;
                }
                else { textSel = null; dragMode = Drag.None; }
                SelectionChanged?.Invoke();
                break;
            }
            case ToolKind.Edit:
            {
                if (objSel is { } o && o.Page == page)
                {
                    if (o.CanResize && HandleAt(o.Bounds, pt) is >= 0 and var h) { handle = h; dragMode = Drag.ResizeObj; break; }
                    if (o.Bounds.Inflate(tol).Contains(pt.X, pt.Y))
                    {
                        dragMode = o.Line != null ? Drag.MaybeEditLine : Drag.MoveObj;
                        pendingLine = o.Line;
                        break;
                    }
                }
                var line = LineAt(page, pt);
                if (line != null)
                {
                    objSel = new ObjSelection { Page = page, Objs = line.Objs, Line = line, Bounds = line.Bounds };
                    pendingLine = line;
                    dragMode = Drag.MaybeEditLine;
                    SelectionChanged?.Invoke();
                    break;
                }
                var obj = ObjectAt(page, pt);
                if (obj != null)
                {
                    objSel = new ObjSelection { Page = page, Objs = [obj], Bounds = obj.Bounds };
                    dragMode = Drag.MoveObj;
                    SelectionChanged?.Invoke();
                    break;
                }
                objSel = null;
                dragMode = Drag.Band;
                SelectionChanged?.Invoke();
                break;
            }
            case ToolKind.AddText:
                OpenNewTextEditor(page, pt);
                e.Handled = true;
                return;
            case ToolKind.Note:
                await AddNote(page, pt);
                return;
            case ToolKind.Highlight or ToolKind.Underline or ToolKind.StrikeOut or ToolKind.Squiggly or ToolKind.Redact:
            {
                int ci = Doc.CharAt(page, pt.X, pt.Y, 2);
                if (ci >= 0) { textSel = (page, ci, ci); dragMode = Drag.Text; }
                else dragMode = Drag.Area;
                break;
            }
            case ToolKind.Pen or ToolKind.Highlighter:
                stroke = [new Pt(pt.X, pt.Y)];
                dragMode = Drag.Stroke;
                break;
            case ToolKind.Line or ToolKind.Arrow:
                dragMode = Drag.Line;
                break;
            default:
                dragMode = Drag.Area;
                break;
        }
        if (dragMode != Drag.None) panel.CaptureMouse();
        RedrawOverlay(page);
        e.Handled = true;
    }

    void OnMove(object sender, MouseEventArgs e)
    {
        if (dragMode == Drag.Pan)
        {
            var p = e.GetPosition(scroll);
            scroll.ScrollToHorizontalOffset(panOffset.X - (p.X - panStart.X));
            scroll.ScrollToVerticalOffset(panOffset.Y - (p.Y - panStart.Y));
            return;
        }
        if (dragMode == Drag.None)
        {
            if (!Busy && editor == null) UpdateCursor(e);
            return;
        }
        var (_, pt) = HitPage(e.GetPosition(panel), dragPage);
        if (!moved && (pt - dragStart).Length * Scale < 3) return;
        moved = true;
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) pt = Constrain(dragStart, pt);
        dragNow = pt;
        switch (dragMode)
        {
            case Drag.Text when textSel is { } t:
            {
                int ci = Doc.CharAt(dragPage, pt.X, pt.Y, 6);
                if (ci >= 0) textSel = (t.Page, t.Anchor, ci);
                break;
            }
            case Drag.Stroke:
                if (stroke!.Count == 0 || Math.Abs(stroke[^1].X - pt.X) + Math.Abs(stroke[^1].Y - pt.Y) > 0.6 / Scale + 0.2) stroke.Add(new Pt(pt.X, pt.Y));
                break;
            case Drag.MaybeEditLine:
                dragMode = Drag.MoveObj;
                break;
        }
        RedrawOverlay(dragPage);
    }

    Point Constrain(Point a, Point b)
    {
        var d = b - a;
        if (tool is ToolKind.Line or ToolKind.Arrow)
        {
            // snap to 45° steps
            double ang = Math.Round(Math.Atan2(d.Y, d.X) / (Math.PI / 4)) * (Math.PI / 4), len = d.Length;
            return new Point(a.X + len * Math.Cos(ang), a.Y + len * Math.Sin(ang));
        }
        if (dragMode is Drag.Area or Drag.ResizeAnnot or Drag.ResizeObj)
        {
            double m = Math.Max(Math.Abs(d.X), Math.Abs(d.Y));
            return new Point(a.X + Math.Sign(d.X == 0 ? 1 : d.X) * m, a.Y + Math.Sign(d.Y == 0 ? 1 : d.Y) * m);
        }
        if (dragMode is Drag.MoveAnnot or Drag.MoveObj)
            return Math.Abs(d.X) > Math.Abs(d.Y) ? new Point(b.X, a.Y) : new Point(a.X, b.Y);
        return b;
    }

    async void OnUp(object sender, MouseButtonEventArgs e)
    {
        if (dragMode == Drag.Pan) { dragMode = Drag.None; panel.ReleaseMouseCapture(); UpdateCursor(e); return; }
        if (dragMode == Drag.None) return;
        var mode = dragMode;
        dragMode = Drag.None;
        panel.ReleaseMouseCapture();
        int page = dragPage;
        var a = dragStart; var b = dragNow;
        var rect = VRect.FromPoints(a.X, a.Y, b.X, b.Y);
        bool clicked = !moved;
        try
        {
            switch (mode)
            {
                case Drag.Text when tool == ToolKind.Select:
                    if (clicked) textSel = null;
                    SelectionChanged?.Invoke();
                    break;
                case Drag.Text or Drag.Area when tool is ToolKind.Highlight or ToolKind.Underline or ToolKind.StrikeOut or ToolKind.Squiggly:
                {
                    List<VRect> quads = mode == Drag.Text && textSel is { } t ? Doc.RangeRects(t.Page, t.Anchor, t.Caret) : clicked ? [] : [rect];
                    textSel = null;
                    if (quads.Count > 0) await AddMarkup(page, new Markup { Kind = Kind(tool), Quads = quads }, select: false);
                    break;
                }
                case Drag.Text or Drag.Area when tool == ToolKind.Redact:
                {
                    List<VRect> areas = mode == Drag.Text && textSel is { } t ? Doc.RangeRects(t.Page, t.Anchor, t.Caret).Select(r => r.Inflate(0.5)).ToList() : clicked ? [] : [rect];
                    textSel = null;
                    if (areas.Count > 0) AddRedactMarks(page, areas);
                    break;
                }
                case Drag.Stroke when stroke is { Count: > 0 }:
                {
                    var pts = Simplify(stroke, 0.35);
                    stroke = null;
                    await AddMarkup(page, new Markup { Kind = tool == ToolKind.Highlighter ? MarkKind.Highlighter : MarkKind.Pen, Strokes = [pts] }, select: false);
                    break;
                }
                case Drag.Line:
                {
                    if (clicked) b = new Point(a.X + 80, a.Y);
                    await AddMarkup(page, new Markup { Kind = tool == ToolKind.Arrow ? MarkKind.Arrow : MarkKind.Line, Strokes = [[new Pt(a.X, a.Y), new Pt(b.X, b.Y)]] });
                    break;
                }
                case Drag.Area:
                    await FinishArea(page, a, rect, clicked);
                    break;
                case Drag.MoveAnnot when annotSel is { } s && !clicked:
                {
                    var d = b - a;
                    var target = s.Rect;
                    await Run(() => Doc.MoveAnnot(s.Page, s.Index, d.X, d.Y));
                    Reselect(s.Page, new VRect(target.X + d.X, target.Y + d.Y, target.W, target.H));
                    break;
                }
                case Drag.ResizeAnnot when annotSel is { Info.Mine: { } m } s && !clicked:
                {
                    var from = PdfDoc.Bounds(m);
                    var to = Resized(from, handle, b);
                    if (to.W < 2 || to.H < 2) break;
                    PdfDoc.Reshape(m, from, to);
                    int idx = await Run(() => Doc.UpdateMarkup(s.Page, s.Index, m, "Resize markup"), -1);
                    if (idx >= 0) Reselect(s.Page, PdfDoc.Bounds(m));
                    break;
                }
                case Drag.MaybeEditLine when pendingLine != null:
                    OpenLineEditor(page, pendingLine, a);
                    break;
                case Drag.MoveObj when objSel is { } o && !clicked:
                {
                    var d = b - a;
                    var ids = o.Objs.Select(x => x.Index).ToList();
                    if (await Run(() => Doc.MoveObjects(o.Page, ids, d.X, d.Y)))
                    {
                        objSel = null;
                        Say("Moved. Ctrl+Z puts it back.");
                    }
                    break;
                }
                case Drag.ResizeObj when objSel is { } o && !clicked:
                {
                    var to = Resized(o.Bounds, handle, b);
                    if (to.W < 2 || to.H < 2) break;
                    if (await Run(() => Doc.ResizeObject(o.Page, o.Objs[0].Index, o.Bounds, to))) objSel = null;
                    break;
                }
                case Drag.Band when !clicked:
                {
                    var inside = Objects(page).Where(o => o.Bounds.Inside(rect) && !o.Invisible).ToList();
                    if (inside.Count > 0)
                    {
                        var box = inside.Skip(1).Aggregate(inside[0].Bounds, (r, o) => r.Union(o.Bounds));
                        objSel = new ObjSelection { Page = page, Objs = inside, Bounds = box };
                        Say($"{inside.Count} item(s) selected. Drag to move, Delete to remove.");
                    }
                    SelectionChanged?.Invoke();
                    break;
                }
            }
        }
        finally
        {
            RedrawOverlays();
        }
    }

    async Task FinishArea(int page, Point a, VRect rect, bool clicked)
    {
        var style = ToolStyle;
        VRect Around(double w, double h) => clicked ? new VRect(a.X - w / 2, a.Y - h / 2, w, h) : rect;
        switch (tool)
        {
            case ToolKind.Whiteout:
            {
                if (clicked) return;
                uint color = Settings.Current.WhiteoutMatchesBackground ? Doc.SampleBackground(page, rect) : style.Fill | 0xFF000000;
                if (await Run(() => Doc.AddRect(page, rect, color)))
                    Say("Covered. White-out hides what is under it; use Redact to remove text for good.");
                break;
            }
            case ToolKind.Rect or ToolKind.Ellipse or ToolKind.Cloud:
                await AddMarkup(page, new Markup { Kind = tool switch { ToolKind.Rect => MarkKind.Rect, ToolKind.Ellipse => MarkKind.Ellipse, _ => MarkKind.Cloud }, Rect = Around(90, 60) });
                break;
            case ToolKind.TextBox:
            {
                await AddMarkup(page, new Markup { Kind = MarkKind.TextBox, Rect = clicked ? new VRect(a.X, a.Y, 160, ToolStyle.FontSize * 1.25 + 8) : rect, Text = "" });
                if (annotSel?.Info.Mine is { } tb) OpenMarkupEditor(annotSel, tb);
                break;
            }
            case ToolKind.Stamp:
            {
                bool standard = Stamps.Standard.Contains(StampText);
                var sub = standard || Stamps.WithDate.Contains(StampText) ? $"{Settings.Current.Author} · {DateTime.Now:MMM d, yyyy}" : "";
                double w = Math.Max(110, StampText.Length * 13 + 30);
                await AddMarkup(page, new Markup { Kind = MarkKind.Stamp, Rect = Around(w, sub.Length > 0 ? 46 : 38), Text = StampText, SubText = sub, FontKey = "std:Helvetica|b" });
                break;
            }
            case ToolKind.Signature:
            {
                var sig = Signature ?? Dialogs.Signature(Window.GetWindow(this));
                if (sig == null) return;
                Signature = sig;
                double h = 44, w = Math.Clamp(h * sig.Aspect, 60, 320);
                var r = Around(w, h);
                if (!clicked && sig.Aspect > 0) r = new VRect(r.X, r.Y, r.W, r.W / sig.Aspect);
                await AddMarkup(page, Signatures.ToMarkup(sig, r));
                break;
            }
            case ToolKind.Picture:
            {
                var img = Picture ?? Dialogs.PickPicture(Window.GetWindow(this));
                if (img == null) return;
                Picture = img;
                double w = Math.Min(200, img.Width * 0.75), h = w * img.Height / img.Width;
                var r = clicked ? new VRect(a.X, a.Y, w, h) : FitAspect(rect, img.Width, img.Height);
                await AddPicture(page, r, img);
                break;
            }
            case ToolKind.Icon:
            {
                if (Icon is not { } ic) { Icon = Dialogs.PickIcon(Window.GetWindow(this)); if (Icon is not { } picked) return; ic = picked; }
                double s = Math.Max(8, style.FontSize);
                var r = clicked ? new VRect(a.X - s / 2, a.Y - s / 2, s, s) : rect;
                await AddMarkup(page, new Markup { Kind = MarkKind.Icon, Rect = r, Text = ic.Icon.Glyph, FontKey = "icon:" + ic.Set, Contents = ic.Icon.Name });
                break;
            }
        }
    }

    static VRect FitAspect(VRect r, int w, int h)
    {
        double s = Math.Min(r.W / w, r.H / h);
        return new VRect(r.X, r.Y, w * s, h * s);
    }

    static MarkKind Kind(ToolKind t) => t switch
    {
        ToolKind.Highlight => MarkKind.Highlight, ToolKind.Underline => MarkKind.Underline, ToolKind.StrikeOut => MarkKind.StrikeOut, _ => MarkKind.Squiggly,
    };

    /// <summary>Drops points that do not change the shape of a pen stroke (keeps files small).</summary>
    static List<Pt> Simplify(List<Pt> pts, double tol)
    {
        if (pts.Count < 3) return pts;
        var keep = new bool[pts.Count];
        keep[0] = keep[^1] = true;
        var stack = new Stack<(int, int)>();
        stack.Push((0, pts.Count - 1));
        while (stack.Count > 0)
        {
            var (s, e) = stack.Pop();
            double dmax = 0; int idx = -1;
            for (int i = s + 1; i < e; i++)
            {
                double dx = pts[e].X - pts[s].X, dy = pts[e].Y - pts[s].Y, len = Math.Sqrt(dx * dx + dy * dy);
                double d = len < 1e-9 ? Math.Sqrt(Math.Pow(pts[i].X - pts[s].X, 2) + Math.Pow(pts[i].Y - pts[s].Y, 2))
                    : Math.Abs(dy * pts[i].X - dx * pts[i].Y + pts[e].X * pts[s].Y - pts[e].Y * pts[s].X) / len;
                if (d > dmax) { dmax = d; idx = i; }
            }
            if (dmax > tol && idx > 0) { keep[idx] = true; stack.Push((s, idx)); stack.Push((idx, e)); }
        }
        return pts.Where((_, i) => keep[i]).ToList();
    }

    // ── hit testing ─────────────────────────────────────────────────────────

    AnnotInfo? AnnotAt(int page, Point pt)
    {
        double tol = 3 / Scale;
        var list = Annots(page);
        for (int i = list.Count - 1; i >= 0; i--)
        {
            var a = list[i];
            if (a.Subtype is 2 or 16 or 20) continue; // links, pop-ups and form fields are not markups
            var r = a.Mine is { } m ? PdfDoc.Bounds(m) : a.Rect;
            if (r.Inflate(tol).Contains(pt.X, pt.Y))
            {
                // drawings: only when near the ink, so text under a big drawing can still be selected
                if (a.Mine is { Kind: MarkKind.Pen or MarkKind.Highlighter or MarkKind.Line or MarkKind.Arrow } ink && !NearStroke(ink, pt, Math.Max(ink.Width, 4 / Scale) + tol)) continue;
                return a;
            }
        }
        return null;
    }

    static bool NearStroke(Markup m, Point p, double d)
    {
        foreach (var s in m.Kind == MarkKind.Arrow ? PdfDoc.ArrowStrokes(m) : m.Strokes)
            for (int i = 0; i < s.Count; i++)
            {
                var a = s[i]; var b = i + 1 < s.Count ? s[i + 1] : s[i];
                double dx = b.X - a.X, dy = b.Y - a.Y, l2 = dx * dx + dy * dy;
                double t = l2 < 1e-9 ? 0 : Math.Clamp(((p.X - a.X) * dx + (p.Y - a.Y) * dy) / l2, 0, 1);
                double qx = a.X + t * dx - p.X, qy = a.Y + t * dy - p.Y;
                if (qx * qx + qy * qy <= d * d) return true;
            }
        return false;
    }

    TextLine? LineAt(int page, Point pt) => Lines(page).Where(l => l.Bounds.Inflate(1.5).Contains(pt.X, pt.Y)).OrderBy(l => l.Bounds.W * l.Bounds.H).FirstOrDefault();

    ObjInfo? ObjectAt(int page, Point pt)
    {
        var pageArea = sizes[page].Width * sizes[page].Height;
        return Objects(page)
            .Where(o => o.Kind is ObjKind.Image or ObjKind.Path or ObjKind.Shading or ObjKind.Group && o.Bounds.Inflate(2 / Scale).Contains(pt.X, pt.Y)
                        && o.Bounds.W * o.Bounds.H < pageArea * 0.9) // never grab a full-page background by accident
            .OrderBy(o => o.Bounds.W * o.Bounds.H)
            .FirstOrDefault();
    }

    /// <summary>Which of the 8 resize handles (corners, then edge middles) is under a point, or −1.</summary>
    int HandleAt(VRect r, Point p)
    {
        double t = 6 / Scale;
        var hs = Handles(r);
        for (int i = 0; i < hs.Length; i++) if (Math.Abs(hs[i].X - p.X) <= t && Math.Abs(hs[i].Y - p.Y) <= t) return i;
        return -1;
    }

    static Point[] Handles(VRect r) =>
    [
        new(r.X, r.Y), new(r.Right, r.Y), new(r.Right, r.Bottom), new(r.X, r.Bottom),
        new(r.X + r.W / 2, r.Y), new(r.Right, r.Y + r.H / 2), new(r.X + r.W / 2, r.Bottom), new(r.X, r.Y + r.H / 2),
    ];

    static VRect Resized(VRect r, int h, Point p)
    {
        double l = r.X, t = r.Y, rt = r.Right, b = r.Bottom;
        switch (h)
        {
            case 0: l = p.X; t = p.Y; break;
            case 1: rt = p.X; t = p.Y; break;
            case 2: rt = p.X; b = p.Y; break;
            case 3: l = p.X; b = p.Y; break;
            case 4: t = p.Y; break;
            case 5: rt = p.X; break;
            case 6: b = p.Y; break;
            case 7: l = p.X; break;
        }
        return VRect.FromPoints(l, t, rt, b);
    }

    void Reselect(int page, VRect near)
    {
        annotCache.Remove(page);
        var list = Annots(page);
        AnnotInfo? best = null; double bestD = double.MaxValue;
        foreach (var a in list)
        {
            var r = a.Mine is { } m ? PdfDoc.Bounds(m) : a.Rect;
            double d = Math.Abs(r.X - near.X) + Math.Abs(r.Y - near.Y) + Math.Abs(r.W - near.W) + Math.Abs(r.H - near.H);
            if (d < bestD) { bestD = d; best = a; }
        }
        annotSel = best != null && bestD < 20 ? new AnnotSelection { Page = page, Index = best.Index, Info = best } : null;
        SelectionChanged?.Invoke();
        RedrawOverlay(page);
    }

    void SelectWord(int page, int ci)
    {
        var t = Doc.GetText(page).Text;
        int s = ci, e = ci;
        while (s > 0 && char.IsLetterOrDigit(t[s - 1])) s--;
        while (e < t.Length - 1 && char.IsLetterOrDigit(t[e + 1])) e++;
        textSel = (page, s, e);
        SelectionChanged?.Invoke();
    }

    void SelectLine(int page, int ci)
    {
        var t = Doc.GetText(page).Text;
        int s = ci, e = ci;
        while (s > 0 && t[s - 1] != '\n') s--;
        while (e < t.Length - 1 && t[e + 1] != '\n') e++;
        textSel = (page, s, e);
        SelectionChanged?.Invoke();
    }

    public string SelectedText => textSel is { } t ? Doc.RangeText(t.Page, t.Anchor, t.Caret) : "";

    public void SelectAllText()
    {
        int p = CurrentPage;
        var n = Doc.GetText(p).Chars.Length;
        if (n == 0) { Say("This page has no selectable text. Tools ▸ Make scanned pages searchable can add it."); return; }
        if (tool != ToolKind.Select) Tool = ToolKind.Select;
        textSel = (p, 0, n - 1);
        RedrawOverlay(p);
        SelectionChanged?.Invoke();
    }

    // ── cursor ──────────────────────────────────────────────────────────────

    void UpdateCursor(MouseEventArgs? e)
    {
        Cursor c = tool switch
        {
            ToolKind.Hand => Cursors.Hand,
            ToolKind.Select or ToolKind.Edit => Cursors.Arrow,
            ToolKind.AddText => Cursors.IBeam,
            ToolKind.Note or ToolKind.Stamp or ToolKind.Signature or ToolKind.Picture or ToolKind.Icon => Cursors.Hand,
            ToolKind.TextBox => Cursors.Cross,
            _ => Cursors.Cross,
        };
        if (spaceHeld) c = Cursors.ScrollAll;
        else if (e != null && tool is ToolKind.Select or ToolKind.Edit or ToolKind.Highlight or ToolKind.Underline or ToolKind.StrikeOut or ToolKind.Squiggly or ToolKind.Redact)
        {
            var (page, pt) = HitPage(e.GetPosition(panel));
            if (page >= 0)
            {
                if (tool == ToolKind.Select)
                {
                    if (annotSel is { } s && s.Page == page && s.CanResize && HandleAt(s.Rect, pt) is >= 0 and var h) c = h is 0 or 2 ? Cursors.SizeNWSE : h is 1 or 3 ? Cursors.SizeNESW : h is 4 or 6 ? Cursors.SizeNS : Cursors.SizeWE;
                    else if (AnnotAt(page, pt) != null) c = Cursors.SizeAll;
                    else if (Doc.CharAt(page, pt.X, pt.Y, 2) >= 0) c = Cursors.IBeam;
                }
                else if (tool == ToolKind.Edit)
                {
                    if (objSel is { } o && o.Page == page && o.CanResize && HandleAt(o.Bounds, pt) is >= 0 and var h) c = h is 0 or 2 ? Cursors.SizeNWSE : h is 1 or 3 ? Cursors.SizeNESW : h is 4 or 6 ? Cursors.SizeNS : Cursors.SizeWE;
                    else
                    {
                        var line = LineAt(page, pt);
                        var obj = line == null ? ObjectAt(page, pt) : null;
                        c = line != null ? Cursors.IBeam : obj != null ? Cursors.SizeAll : Cursors.Arrow;
                        var hov = line?.Bounds ?? obj?.Bounds;
                        if (hov != hover || page != hoverPage) { var old = hoverPage; hover = hov; hoverPage = page; RedrawOverlay(page); if (old != page) RedrawOverlay(old); }
                    }
                }
                else if (Doc.CharAt(page, pt.X, pt.Y, 2) >= 0) c = Cursors.IBeam;
            }
        }
        panel.Cursor = c;
    }

    VRect? hover;
    int hoverPage = -1;

    // ── keyboard ────────────────────────────────────────────────────────────

    async void OnKey(object sender, KeyEventArgs e)
    {
        if (editor != null)
        {
            if (e.Key == Key.Escape) { CloseEditor(); e.Handled = true; }
            else if (e.Key == Key.Enter && !Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) && editor.Mode != EditorMode.MarkupText) { e.Handled = true; await CommitEditor(); }
            return;
        }
        if (e.Key == Key.Space && !e.IsRepeat && Keyboard.FocusedElement is not TextBox) { spaceHeld = true; UpdateCursor(null); e.Handled = true; return; }
        switch (e.Key)
        {
            case Key.Escape:
                if (dragMode != Drag.None) { dragMode = Drag.None; stroke = null; panel.ReleaseMouseCapture(); RedrawOverlays(); }
                else if (annotSel != null || objSel != null || textSel != null) ClearSelection();
                else if (tool != ToolKind.Select) Tool = ToolKind.Select;
                e.Handled = true;
                break;
            case Key.Delete or Key.Back:
                await DeleteSelection();
                e.Handled = true;
                break;
            case Key.Enter when annotSel != null:
                await EditMarkupText(annotSel);
                e.Handled = true;
                break;
            case Key.Enter when objSel?.Line is { } l:
                OpenLineEditor(objSel.Page, l, new Point(l.Bounds.Right, l.Bounds.Y));
                e.Handled = true;
                break;
            case Key.PageDown: ScrollPage(1); e.Handled = true; break;
            case Key.PageUp: ScrollPage(-1); e.Handled = true; break;
            case Key.Home when Keyboard.Modifiers == ModifierKeys.Control: GoToPage(0); e.Handled = true; break;
            case Key.End when Keyboard.Modifiers == ModifierKeys.Control: GoToPage(PageCount - 1); e.Handled = true; break;
        }
    }

    public async Task DeleteSelection()
    {
        if (annotSel is { } s)
        {
            annotSel = null;
            await Run(() => Doc.DeleteAnnots(s.Page, [s.Index]));
            SelectionChanged?.Invoke();
        }
        else if (objSel is { } o)
        {
            objSel = null;
            var ids = o.Objs.Select(x => x.Index).ToList();
            bool removed = true;
            if (await Run(() => removed = Doc.DeleteObjects(o.Page, ids)))
                Say(removed ? "Deleted. Ctrl+Z brings it back." : "This page uses a font that can't be rewritten safely, so the item was covered with the background color instead.");
            SelectionChanged?.Invoke();
        }
        else if (RedactMarkCount > 0 && tool == ToolKind.Redact) ClearRedactMarks();
    }

    // ── context menu ────────────────────────────────────────────────────────

    void OnRightUp(object sender, MouseButtonEventArgs e)
    {
        if (Busy || editor != null) return;
        var (page, pt) = HitPage(e.GetPosition(panel));
        if (page < 0) return;
        var menu = new ContextMenu();
        MenuItem Item(string text, string icon, Action act, bool enabled = true)
        {
            var mi = new MenuItem { Header = text, IsEnabled = enabled, Icon = new TextBlock { Text = icon, FontFamily = (FontFamily)FindResource("IconFont"), FontSize = 14 } };
            mi.Click += (_, _) => act();
            menu.Items.Add(mi);
            return mi;
        }
        var hit = AnnotAt(page, pt);
        if (hit != null)
        {
            annotSel = new AnnotSelection { Page = page, Index = hit.Index, Info = hit };
            SelectionChanged?.Invoke();
            Item(hit.Mine?.Kind is MarkKind.TextBox ? "Edit text…" : "Edit comment…", "", () => _ = EditMarkupText(annotSel!));
            Item("Delete", "", () => _ = DeleteSelection());
            menu.Items.Add(new Separator());
        }
        if (HasTextSelection && textSel!.Value.Page == page)
        {
            Item("Copy text", "", () => CopySelection());
            Item("Highlight", "", () => _ = MarkSelection(MarkKind.Highlight));
            Item("Underline", "", () => _ = MarkSelection(MarkKind.Underline));
            Item("Strike out", "", () => _ = MarkSelection(MarkKind.StrikeOut));
            Item("Mark for redaction", "", () => MarkSelectionForRedaction());
            menu.Items.Add(new Separator());
        }
        Item("Add a note here", "", () => _ = AddNote(page, pt));
        Item("Add text here", "", () => { Tool = ToolKind.AddText; OpenNewTextEditor(page, pt); });
        menu.Items.Add(new Separator());
        Item("Turn page right", "", () => _ = Run(() => Doc.RotatePages([page], 1)));
        Item("Paste", "", () => _ = Paste(page, pt), Clipboard.ContainsImage() || Clipboard.ContainsText());
        RedrawOverlay(page);
        menu.PlacementTarget = panel;
        menu.IsOpen = true;
        e.Handled = true;
    }

    public void CopySelection()
    {
        var text = SelectedText;
        if (text.Length > 0) { try { Clipboard.SetText(text); Say("Copied."); } catch { } }
    }

    /// <summary>Paste a picture (as page content) or text (as a text box) at a spot.</summary>
    public async Task Paste(int page = -1, Point? at = null)
    {
        if (page < 0) page = CurrentPage;
        var pt = at ?? new Point(sizes[page].Width / 3, sizes[page].Height / 3);
        if (Clipboard.ContainsImage() && Images.FromClipboard() is { } img)
        {
            double w = Math.Min(sizes[page].Width * 0.6, img.Width * 0.75), h = w * img.Height / img.Width;
            await AddPicture(page, new VRect(pt.X, pt.Y, w, h), img);
        }
        else if (Clipboard.ContainsText())
        {
            Tool = ToolKind.AddText;
            OpenNewTextEditor(page, pt, Clipboard.GetText());
        }
    }

    public async Task MarkSelection(MarkKind kind)
    {
        if (textSel is not { } t) return;
        var quads = Doc.RangeRects(t.Page, t.Anchor, t.Caret);
        textSel = null;
        if (quads.Count > 0) await AddMarkup(t.Page, new Markup { Kind = kind, Quads = quads }, select: false, styleTool: kind.ToString());
    }

    public void MarkSelectionForRedaction()
    {
        if (textSel is not { } t) return;
        AddRedactMarks(t.Page, Doc.RangeRects(t.Page, t.Anchor, t.Caret).Select(r => r.Inflate(0.5)).ToList());
        textSel = null;
        RedrawOverlay(t.Page);
    }

    /// <summary>Text-markup tools act at once on text that is already selected (like Acrobat).</summary>
    async Task OnToolActivated()
    {
        if (HasTextSelection && tool is ToolKind.Highlight or ToolKind.Underline or ToolKind.StrikeOut or ToolKind.Squiggly)
            await MarkSelection(Kind(tool));
        else if (HasTextSelection && tool == ToolKind.Redact)
            MarkSelectionForRedaction();
        else if (tool == ToolKind.Picture && Picture == null)
        {
            Picture = Dialogs.PickPicture(Window.GetWindow(this));
            if (Picture == null) Tool = ToolKind.Select;
            else Say("Click on a page to place the picture, or drag to set its size.");
        }
        else if (tool == ToolKind.Signature && Signature == null)
        {
            Signature = Dialogs.Signature(Window.GetWindow(this));
            if (Signature == null) Tool = ToolKind.Select;
            else Say("Click where the signature goes, or drag to set its size.");
        }
        else if (tool == ToolKind.Icon && Icon == null)
        {
            Icon = Dialogs.PickIcon(Window.GetWindow(this));
            if (Icon == null) Tool = ToolKind.Select;
            else Say("Click to place the icon, or drag to set its size.");
        }
        else if (tool == ToolKind.Edit) Say("Click text to change it. Click a picture or shape to move, resize or delete it. Drag around things to pick several.");
        else if (tool == ToolKind.Redact) Say("Drag over text or an area to mark it. Nothing is removed until you press Apply redactions.");
    }
}
