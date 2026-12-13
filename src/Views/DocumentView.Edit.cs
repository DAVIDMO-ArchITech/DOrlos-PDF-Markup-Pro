using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using PdfMarkupPro.Services;

namespace PdfMarkupPro.Views;

public enum EditorMode { EditLine, NewText, MarkupText }

/// <summary>A text box floating over the page, styled like the text it edits.</summary>
public sealed class InlineEditor
{
    public required Border Host;
    public required TextBox Box;
    public EditorMode Mode;
    public int Page;
    public VRect At;
    public TextLine? Line;
    public AnnotSelection? Markup;
    public string Original = "";
    public FontEntry Font = FontCatalog.Default;
    public FontEntry Matched = FontCatalog.Default;
    public string MatchHow = "";
    public bool Bold, Italic;
    public double Size = 12;     // points
    public uint Argb = 0xFF000000;
    public bool StyleChanged;
}

public sealed partial class DocumentView
{
    InlineEditor? editor;
    public InlineEditor? Editor => editor;

    public StyleTarget Target => editor != null ? StyleTarget.Editor : annotSel?.Info.Mine != null ? StyleTarget.Markup : StyleTarget.Tool;

    // ── running edits ───────────────────────────────────────────────────────

    /// <summary>Runs an edit off the UI thread. Problems become a plain message; nothing is ever half-done
    /// because the engine rolls the document back on failure.</summary>
    async Task<bool> Run(Action edit)
    {
        var (ok, _) = await RunCore(() => { edit(); return true; });
        return ok;
    }

    async Task<T> Run<T>(Func<T> edit, T failed)
    {
        var (ok, r) = await RunCore(edit);
        return ok ? r! : failed;
    }

    async Task<(bool, T?)> RunCore<T>(Func<T> edit)
    {
        Busy = true;
        panel.Cursor = Cursors.Wait;
        try { return (true, await Task.Run(edit)); }
        catch (Exception ex)
        {
            Dialogs.Warn(Window.GetWindow(this), Friendly(ex));
            return (false, default);
        }
        finally { Busy = false; UpdateCursor(null); }
    }

    public Task<bool> RunEdit(Action edit) => Run(edit);

    static string Friendly(Exception ex) => ex switch
    {
        UnsafeEditException => "That change was stopped because it would have damaged other content on the page. Nothing was changed.",
        InvalidOperationException or ArgumentException => ex.Message,
        IOException => "The file could not be read or written: " + ex.Message,
        _ => "Something went wrong: " + ex.Message,
    };

    public void Say2(string text) => Say(text);

    /// <summary>Selects a markup (from the comments list).</summary>
    public void SelectMarkup(int page, int index)
    {
        if (tool != ToolKind.Select) Tool = ToolKind.Select;
        annotCache.Remove(page);
        var info = Annots(page).FirstOrDefault(a => a.Index == index);
        if (info == null) return;
        annotSel = new AnnotSelection { Page = page, Index = index, Info = info };
        textSel = null;
        RedrawOverlays();
        SelectionChanged?.Invoke();
    }

    public async Task EditComment(int page, int index)
    {
        SelectMarkup(page, index);
        if (annotSel != null) await EditMarkupText(annotSel);
    }

    public Task EditSelectedComment() => annotSel != null ? EditMarkupText(annotSel) : Task.CompletedTask;

    // ── markups ─────────────────────────────────────────────────────────────

    /// <summary>Adds a markup with the current tool's style, then selects it so it can be adjusted.</summary>
    async Task AddMarkup(int page, Markup m, bool select = true, string? styleTool = null)
    {
        var s = styleTool != null ? Settings.Current.StyleFor(styleTool) : ToolStyle;
        if (m.Color == 0xFFE5484D || m.Kind != MarkKind.Signature) m.Color = s.Color;
        if (m.Kind is MarkKind.Rect or MarkKind.Ellipse or MarkKind.Cloud or MarkKind.TextBox) m.Fill = s.Fill;
        if (m.Kind != MarkKind.Signature) m.Width = s.Width;
        m.Opacity = m.Kind is MarkKind.Highlight ? 1 : s.Opacity;
        if (m.Kind is MarkKind.TextBox) { m.FontKey = s.FontKey.Length > 0 ? FontCatalog.StyledKey(FontCatalog.Find(s.FontKey) ?? FontCatalog.Default, s.Bold, s.Italic) : m.FontKey; m.FontSize = s.FontSize; }
        m.Author = Settings.Current.Author;
        int idx = await Run(() => Doc.AddMarkup(page, m), -1);
        if (idx >= 0 && select && tool is not (ToolKind.Pen or ToolKind.Highlighter))
        {
            annotCache.Remove(page);
            var info = Annots(page).FirstOrDefault(a => a.Index == idx);
            if (info != null) annotSel = new AnnotSelection { Page = page, Index = idx, Info = info };
            SelectionChanged?.Invoke();
        }
    }

    async Task AddNote(int page, Point pt)
    {
        var text = Dialogs.EditComment(Window.GetWindow(this), "New note", "");
        if (text == null) return;
        var s = Settings.Current.StyleFor("Note");
        await Run(() => Doc.AddMarkup(page, new Markup { Kind = MarkKind.Note, Rect = new VRect(pt.X - 10, pt.Y - 10, 20, 20), Color = s.Color, Contents = text, Author = Settings.Current.Author }));
    }

    /// <summary>Puts a picture into the page itself; if the page can't be rewritten safely it goes in as a markup instead.</summary>
    async Task AddPicture(int page, VRect r, ImageData img)
    {
        try
        {
            Busy = true;
            await Task.Run(() => Doc.AddImage(page, r, img));
            Say("Picture added. Use Edit (E) to move or resize it.");
        }
        catch (UnsafeEditException)
        {
            await AddMarkup(page, new Markup { Kind = MarkKind.Picture, Rect = r, Image = img, Contents = "Picture" });
            Say("Picture added as a markup (this page can't be rewritten safely). Use Select (V) to move it.");
        }
        catch (Exception ex) { Dialogs.Warn(Window.GetWindow(this), Friendly(ex)); }
        finally { Busy = false; UpdateCursor(null); }
    }

    /// <summary>Double-click on a markup: edit its words (text box) or its comment (anything else).</summary>
    async Task EditMarkupText(AnnotSelection s)
    {
        if (s.Info.Mine is { Kind: MarkKind.TextBox } m)
        {
            OpenMarkupEditor(s, m);
            return;
        }
        var text = Dialogs.EditComment(Window.GetWindow(this), s.Info.Type + (s.Info.Author.Length > 0 ? " by " + s.Info.Author : ""), s.Info.Contents);
        if (text == null || text == s.Info.Contents) return;
        await Run(() => Doc.SetAnnotContents(s.Page, s.Index, text));
        Reselect(s.Page, s.Rect);
    }

    // ── inline text editing ─────────────────────────────────────────────────

    InlineEditor MakeEditor(int page, VRect at, EditorMode mode, string text, FontEntry font, bool bold, bool italic, double size, uint argb, Brush background)
    {
        var box = new TextBox
        {
            Text = text, AcceptsReturn = true, AcceptsTab = false, TextWrapping = TextWrapping.NoWrap,
            BorderThickness = new Thickness(0), Padding = new Thickness(0), Margin = new Thickness(0),
            Background = background, MinWidth = 20, VerticalContentAlignment = VerticalAlignment.Top,
            Style = null,
        };
        box.Resources.Add(typeof(TextBox), null);
        var host = new Border
        {
            Child = box, BorderThickness = new Thickness(1.5), BorderBrush = (Brush)FindResource("BrandBrush"),
            Background = background, Padding = new Thickness(2, 0, 2, 0), Margin = new Thickness(-3.5, -1.5, 0, 0),
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 8, ShadowDepth = 1, Opacity = 0.25 },
        };
        var ed = new InlineEditor { Host = host, Box = box, Mode = mode, Page = page, At = at, Original = text, Font = font, Bold = bold, Italic = italic, Size = size, Argb = argb };
        editor = ed;
        ApplyEditorLook();
        panel.Floating[host] = (page, at);
        panel.Children.Add(host);
        Panel.SetZIndex(host, 10);
        box.TextChanged += (_, _) => panel.InvalidateMeasure();
        Dispatcher.InvokeAsync(() => { box.Focus(); Keyboard.Focus(box); }, System.Windows.Threading.DispatcherPriority.Input);
        SelectionChanged?.Invoke();
        return ed;
    }

    void ApplyEditorLook()
    {
        if (editor is not { } ed) return;
        ed.Box.FontFamily = ed.Font.Wpf;
        ed.Box.FontWeight = ed.Bold ? FontWeights.Bold : FontWeights.Normal;
        ed.Box.FontStyle = ed.Italic ? FontStyles.Italic : FontStyles.Normal;
        ed.Box.FontSize = Math.Max(1, ed.Size * Scale);
        var c = ed.Argb;
        ed.Box.Foreground = new SolidColorBrush(Color.FromArgb(255, (byte)(c >> 16), (byte)(c >> 8), (byte)c));
        ed.Box.CaretBrush = ed.Box.Foreground;
        panel.InvalidateMeasure();
    }

    void OpenLineEditor(int page, TextLine line, Point clickAt)
    {
        var (match, how) = FontCatalog.Match(line.Font);
        var bg = Doc.SampleBackground(page, line.Bounds);
        var brush = new SolidColorBrush(Color.FromArgb(255, (byte)(bg >> 16), (byte)(bg >> 8), (byte)bg));
        // a little taller than the glyph box so descenders and accents are not cut
        var at = new VRect(line.Bounds.X, line.Bounds.Y - line.Size * 0.1, line.Bounds.W, line.Bounds.H + line.Size * 0.2);
        var ed = MakeEditor(page, at, EditorMode.EditLine, line.Text, match, line.Bold, line.Italic, line.Size, line.Argb, brush);
        ed.Line = line; ed.Matched = match; ed.MatchHow = how;
        // put the caret near the click
        int ci = Doc.CharAt(page, clickAt.X, clickAt.Y, 2);
        var text = Doc.GetText(page);
        int caret = line.Text.Length;
        if (ci >= 0)
        {
            var pre = text.Text[..ci];
            var lastLineStart = pre.LastIndexOf('\n') + 1;
            var before = pre[lastLineStart..];
            int idx = line.Text.IndexOf(before.TrimStart(), StringComparison.Ordinal);
            caret = idx >= 0 ? Math.Min(line.Text.Length, idx + before.TrimStart().Length) : caret;
        }
        Dispatcher.InvokeAsync(() => ed.Box.CaretIndex = caret, System.Windows.Threading.DispatcherPriority.Input);
        Say($"Editing text. Font in the PDF: {PdfDoc.StripSubset(line.Font)}. If it can't be reused, {match.Name} is used ({how}). Enter = done, Shift+Enter = new line, Esc = cancel.");
    }

    void OpenNewTextEditor(int page, Point pt, string text = "")
    {
        var s = Settings.Current.StyleFor("AddText");
        var font = FontCatalog.Find(s.FontKey) ?? FontCatalog.Default;
        if (font.IsIconSet) font = FontCatalog.Default;
        var at = new VRect(pt.X, pt.Y - s.FontSize * 0.6, 4, s.FontSize * 1.25);
        MakeEditor(page, at, EditorMode.NewText, text, font, s.Bold, s.Italic, s.FontSize, s.Color, Brushes.Transparent);
        Say("Type your text. Enter = done, Shift+Enter = new line, Esc = cancel.");
    }

    void OpenMarkupEditor(AnnotSelection s, Markup m)
    {
        var font = FontCatalog.Find(m.FontKey) ?? FontCatalog.Default;
        var parts = m.FontKey.Split('|');
        bool b = parts.Length > 1 && parts[1].Contains('b'), i = parts.Length > 1 && parts[1].Contains('i');
        var fill = m.Fill >> 24 > 0 ? new SolidColorBrush(Color.FromArgb(255, (byte)(m.Fill >> 16), (byte)(m.Fill >> 8), (byte)m.Fill)) : Brushes.White;
        var ed = MakeEditor(s.Page, new VRect(m.Rect.X + 3, m.Rect.Y + 1, m.Rect.W - 6, m.Rect.H - 2), EditorMode.MarkupText, m.Text, font, b, i, m.FontSize, m.Color, fill);
        ed.Markup = s;
        ed.Box.TextWrapping = TextWrapping.NoWrap;
        Say("Editing the text box. Click outside to finish, Esc to cancel.");
    }

    public void CloseEditor()
    {
        if (editor is not { } ed) return;
        panel.Floating.Remove(ed.Host);
        panel.Children.Remove(ed.Host);
        editor = null;
        Focus();
        SelectionChanged?.Invoke();
    }

    /// <summary>Finishes inline editing: rewrites the line, adds the new text, or updates the text box.</summary>
    public async Task CommitEditor()
    {
        if (editor is not { } ed) return;
        var text = ed.Box.Text.Replace("\r\n", "\n").Replace('\r', '\n');
        CloseEditor();
        bool changed = text != ed.Original || ed.StyleChanged;
        if (!changed) return;
        var lines = text.Split('\n');
        int page = ed.Page;

        // fonts that can't write these letters (e.g. standard fonts and non-Latin text) fall back to Arial
        var font = ed.Font;
        if (!FontCatalog.Covers(font, text) && FontCatalog.Find("sys:Arial") is { } arial && font != arial)
        {
            Say($"{font.Name} has no shapes for some of these letters, so Arial was used.");
            font = arial;
        }

        switch (ed.Mode)
        {
            case EditorMode.EditLine when ed.Line is { } line:
            {
                PdfFontSpec spec = ed.StyleChanged && font != ed.Matched
                    ? FontCatalog.Spec(font, ed.Bold, ed.Italic)
                    : new PdfFontSpec { Key = "orig", UseOriginal = !ed.StyleChanged || (ed.Bold == line.Bold && ed.Italic == line.Italic), Fallback = FontCatalog.Spec(font, ed.Bold, ed.Italic) };
                if (!spec.UseOriginal && spec.Fallback != null) spec = spec.Fallback;
                var result = await Run(() => Doc.ReplaceText(page, [line], lines, spec, ed.Size, ed.Argb), (TextEditResult)(-1));
                Say(result switch
                {
                    TextEditResult.KeptOriginalFont => "Text changed, in the PDF's own font.",
                    TextEditResult.Replaced => $"Text changed. The PDF's font couldn't draw it, so {font.Name} was used ({ed.MatchHow}).",
                    TextEditResult.Covered => $"Text changed. This page uses a font that can't be rewritten safely, so the old words were covered and the new ones written on top in {font.Name}.",
                    _ => "",
                });
                break;
            }
            case EditorMode.NewText:
            {
                if (string.IsNullOrWhiteSpace(text)) return;
                var spec = FontCatalog.Spec(font, ed.Bold, ed.Italic);
                double baseline = ed.At.Y + ed.Size * font.Wpf.Baseline;
                double lineH = ed.Size * Math.Max(1.15, font.Wpf.LineSpacing);
                try
                {
                    Busy = true;
                    await Task.Run(() => Doc.AddText(page, ed.At.X, baseline, lines, spec, ed.Size, ed.Argb, lineH));
                    Say("Text added. Use Edit (E) to change it later.");
                }
                catch (UnsafeEditException)
                {
                    // the page can't take new content safely: add the words as a borderless text box instead
                    double w = lines.Max(l => l.Length) * ed.Size * 0.6 + 10, h = lines.Length * lineH + 6;
                    await AddMarkup(page, new Markup { Kind = MarkKind.TextBox, Rect = new VRect(ed.At.X - 4, ed.At.Y - 3, w, h), Text = text, Width = 0, Fill = 0 }, styleTool: "AddText");
                    Say("Text added as a text box (this page can't be rewritten safely).");
                }
                catch (Exception ex) { Dialogs.Warn(Window.GetWindow(this), Friendly(ex)); }
                finally { Busy = false; UpdateCursor(null); }
                break;
            }
            case EditorMode.MarkupText when ed.Markup is { Info.Mine: { } m } s:
            {
                m.Text = text;
                m.FontKey = FontCatalog.StyledKey(font, ed.Bold, ed.Italic);
                m.FontSize = ed.Size;
                m.Color = ed.Argb;
                // grow the box to fit the words
                var ft = new FormattedText(text.Length == 0 ? " " : text, System.Globalization.CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                    new Typeface(font.Wpf, ed.Italic ? FontStyles.Italic : FontStyles.Normal, ed.Bold ? FontWeights.Bold : FontWeights.Normal, FontStretches.Normal), ed.Size, Brushes.Black, 1);
                m.Rect = new VRect(m.Rect.X, m.Rect.Y, Math.Max(m.Rect.W, ft.WidthIncludingTrailingWhitespace + 10), Math.Max(m.Rect.H, ft.Height + 8));
                int idx = await Run(() => Doc.UpdateMarkup(s.Page, s.Index, m, "Edit text box"), -1);
                if (idx >= 0) Reselect(s.Page, PdfDoc.Bounds(m));
                break;
            }
        }
    }

    // ── style from the property bar ─────────────────────────────────────────

    /// <summary>The style the property bar should show right now.</summary>
    public ToolStyle CurrentStyle
    {
        get
        {
            if (editor is { } ed) return new ToolStyle { Color = ed.Argb, FontKey = ed.Font.Key, FontSize = Math.Round(ed.Size, 1), Bold = ed.Bold, Italic = ed.Italic };
            if (annotSel?.Info.Mine is { } m)
            {
                var parts = m.FontKey.Split('|');
                return new ToolStyle
                {
                    Color = m.Color, Fill = m.Fill, Width = m.Width, Opacity = m.Opacity, FontKey = parts[0], FontSize = m.FontSize,
                    Bold = parts.Length > 1 && parts[1].Contains('b'), Italic = parts.Length > 1 && parts[1].Contains('i'),
                };
            }
            return ToolStyle;
        }
    }

    /// <summary>Applies a change from the property bar to whatever is active: the text being edited,
    /// the selected markup, or the tool's own style for next time.</summary>
    public async Task ApplyStyle(ToolStyle s)
    {
        if (editor is { } ed)
        {
            var font = FontCatalog.Find(s.FontKey) ?? ed.Font;
            if (font.IsIconSet) font = ed.Font;
            ed.StyleChanged |= font != ed.Font || s.Bold != ed.Bold || s.Italic != ed.Italic || Math.Abs(s.FontSize - ed.Size) > 0.05 || s.Color != ed.Argb;
            ed.Font = font; ed.Bold = s.Bold; ed.Italic = s.Italic; ed.Size = Math.Clamp(s.FontSize, 1, 500); ed.Argb = s.Color | 0xFF000000;
            ApplyEditorLook();
            ed.Box.Focus();
            return;
        }
        if (annotSel is { Info.Mine: { } m } sel)
        {
            m.Color = s.Color; m.Fill = s.Fill; m.Width = s.Width; m.Opacity = s.Opacity;
            if (m.Kind is MarkKind.TextBox && FontCatalog.Find(s.FontKey) is { IsIconSet: false } f) { m.FontKey = FontCatalog.StyledKey(f, s.Bold, s.Italic); m.FontSize = s.FontSize; }
            if (m.Kind is MarkKind.Icon && Math.Abs(s.FontSize - m.Rect.H) > 0.5) m.Rect = new VRect(m.Rect.X, m.Rect.Y, s.FontSize, s.FontSize);
            int idx = await Run(() => Doc.UpdateMarkup(sel.Page, sel.Index, m, "Change style"), -1);
            if (idx >= 0) Reselect(sel.Page, PdfDoc.Bounds(m));
            // remember it for the next one too
            var key = m.Kind switch { MarkKind.Rect or MarkKind.Ellipse or MarkKind.Line or MarkKind.Arrow or MarkKind.Cloud => "Shape", MarkKind.Pen => "Pen", var k => k.ToString() };
            Settings.Current.Styles[key] = s.Clone();
            return;
        }
        Settings.Current.Styles[StyleName(tool)] = s.Clone();
    }

    // ── redaction ───────────────────────────────────────────────────────────

    public void AddRedactMarks(int page, List<VRect> areas)
    {
        if (!redactMarks.TryGetValue(page, out var list)) redactMarks[page] = list = [];
        list.AddRange(areas);
        RedrawOverlay(page);
        SelectionChanged?.Invoke();
        Say($"{RedactMarkCount} area(s) marked for redaction. Press Apply redactions to remove them for good.");
    }

    public void ClearRedactMarks()
    {
        var pages = redactMarks.Keys.ToList();
        redactMarks.Clear();
        foreach (var p in pages) RedrawOverlay(p);
        SelectionChanged?.Invoke();
    }

    /// <summary>Removes everything under the marked areas for good. Pages whose fonts can't be rewritten safely
    /// are offered the picture method instead (the page becomes an image with the boxes burned in).</summary>
    public async Task ApplyRedactions()
    {
        if (RedactMarkCount == 0) { Say("Nothing is marked. Drag over text or areas with the Redact tool first."); return; }
        var owner = Window.GetWindow(this);
        if (Settings.Current.ConfirmRedactions && !Dialogs.Confirm(owner, "Apply redactions",
                $"Remove everything under {RedactMarkCount} marked area(s) on {redactMarks.Count} page(s)?\n\nText, pictures and drawings there are deleted from the file, not just hidden. You can still undo until you save.",
                "Redact"))
            return;
        var ok = redactMarks.Where(kv => kv.Value.Count > 0).ToDictionary(kv => kv.Key, kv => kv.Value);
        var picture = new Dictionary<int, List<VRect>>();
        uint box = Settings.Current.StyleFor("Redact").Color | 0xFF000000;
        Busy = true;
        panel.Cursor = Cursors.Wait;
        try
        {
            RedactResult? result = null;
            while (ok.Count > 0)
            {
                try { result = await Task.Run(() => Doc.Redact(ok, box)); break; }
                catch (UnsafeEditException ex) when (ex.Page >= 0 && ok.ContainsKey(ex.Page))
                {
                    picture[ex.Page] = ok[ex.Page];
                    ok.Remove(ex.Page);
                }
            }
            if (picture.Count > 0)
            {
                var pages = string.Join(", ", picture.Keys.Order().Select(p => p + 1));
                if (Dialogs.Confirm(owner, "Some pages need the safe method",
                        $"Page(s) {pages} use fonts that can't be rewritten without risk. To redact them safely, those pages will be turned into pictures with the areas blacked out. Text on those pages will no longer be selectable (you can run OCR afterwards).",
                        "Redact as pictures"))
                {
                    await Task.Run(() => Doc.RedactAsPicture(picture, box));
                    foreach (var p in picture.Keys) redactMarks.Remove(p);
                }
            }
            foreach (var p in ok.Keys) redactMarks.Remove(p);
            if (result != null)
                Say($"Redacted: {result.TextRemoved} letters, {result.ImagesCleared} picture(s) cleared, {result.ShapesRemoved} shape(s) and {result.MarkupsRemoved} markup(s) removed. Save to make it final.");
        }
        catch (Exception ex) { Dialogs.Warn(owner, Friendly(ex)); }
        finally
        {
            Busy = false;
            UpdateCursor(null);
            RedrawOverlays();
            SelectionChanged?.Invoke();
        }
    }

    // ── search hits ─────────────────────────────────────────────────────────

    public void SetSearchHits(List<SearchHit> list, int current)
    {
        var old = hits.Select(h => h.Page).Distinct().ToList();
        hits = list;
        hitIndex = current;
        foreach (var p in old.Concat(list.Select(h => h.Page)).Distinct()) RedrawOverlay(p);
        if (current >= 0 && current < list.Count && list[current].Rects.Count > 0) Reveal(list[current].Page, list[current].Rects[0]);
    }

    // ── overlay drawing ─────────────────────────────────────────────────────

    static Brush Fz(Brush b) { b.Freeze(); return b; }
    static Pen Fz(Pen p) { p.Freeze(); return p; }
    static readonly Brush HitBrush = Fz(new SolidColorBrush(Color.FromArgb(90, 255, 200, 0)));
    static readonly Brush HitNowBrush = Fz(new SolidColorBrush(Color.FromArgb(140, 255, 120, 0)));
    static readonly Brush TextSelBrush = Fz(new SolidColorBrush(Color.FromArgb(80, 37, 99, 235)));
    static readonly Brush RedactFill = Fz(new SolidColorBrush(Color.FromArgb(60, 0, 0, 0)));
    static readonly Pen RedactPen = Fz(new Pen(new SolidColorBrush(Color.FromRgb(229, 72, 77)), 1.5) { DashStyle = DashStyles.Dash });
    static readonly Pen SelPen = Fz(new Pen(new SolidColorBrush(Color.FromRgb(37, 99, 235)), 1.5) { DashStyle = new DashStyle([4, 2], 0) });
    static readonly Pen SolidSel = Fz(new Pen(new SolidColorBrush(Color.FromRgb(37, 99, 235)), 1.5));
    static readonly Pen HoverPen = Fz(new Pen(new SolidColorBrush(Color.FromArgb(150, 37, 99, 235)), 1));
    static readonly Brush HandleFill = Fz(Brushes.White);

    internal void DrawOverlay(DrawingContext dc, int page)
    {
        double s = Scale;
        Rect R(VRect v) => new(v.X * s, v.Y * s, v.W * s, v.H * s);

        for (int i = 0; i < hits.Count; i++)
            if (hits[i].Page == page)
                foreach (var r in hits[i].Rects) dc.DrawRectangle(i == hitIndex ? HitNowBrush : HitBrush, null, R(r));

        if (redactMarks.TryGetValue(page, out var marks))
            foreach (var r in marks) dc.DrawRectangle(RedactFill, RedactPen, R(r));

        if (textSel is { } t && t.Page == page)
            foreach (var r in Doc.RangeRects(page, t.Anchor, t.Caret)) dc.DrawRectangle(TextSelBrush, null, R(r));

        if (tool == ToolKind.Edit && hover is { } hv && hoverPage == page && editor == null && (objSel == null || objSel.Bounds != hv))
            dc.DrawRectangle(null, HoverPen, R(hv.Inflate(1.5)));

        if (annotSel is { } a && a.Page == page) DrawSelection(dc, a.Rect, a.CanResize && tool == ToolKind.Select);
        if (objSel is { } o && o.Page == page && editor == null) DrawSelection(dc, o.Bounds, o.CanResize);

        if (dragPage != page || dragMode == Drag.None || !moved) return;
        var style = ToolStyle;
        var c = style.Color;
        var col = Color.FromArgb(255, (byte)(c >> 16), (byte)(c >> 8), (byte)c);
        var pen = new Pen(new SolidColorBrush(col), Math.Max(1, style.Width * s));
        var a0 = dragStart; var b0 = dragNow;
        var rect = R(VRect.FromPoints(a0.X, a0.Y, b0.X, b0.Y));
        switch (dragMode)
        {
            case Drag.Area or Drag.Band:
                if (tool == ToolKind.Whiteout) dc.DrawRectangle(Brushes.White, new Pen(Brushes.Gray, 1) { DashStyle = DashStyles.Dash }, rect);
                else if (tool == ToolKind.Redact) dc.DrawRectangle(RedactFill, RedactPen, rect);
                else if (tool == ToolKind.Ellipse) dc.DrawEllipse(null, pen, new Point(rect.X + rect.Width / 2, rect.Y + rect.Height / 2), rect.Width / 2, rect.Height / 2);
                else if (tool is ToolKind.Highlight) dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(110, col.R, col.G, col.B)), null, rect);
                else if (dragMode == Drag.Band || tool is ToolKind.TextBox or ToolKind.Stamp or ToolKind.Signature or ToolKind.Picture or ToolKind.Icon) dc.DrawRectangle(null, SelPen, rect);
                else dc.DrawRectangle(null, pen, rect);
                break;
            case Drag.Line:
                dc.DrawLine(pen, new Point(a0.X * s, a0.Y * s), new Point(b0.X * s, b0.Y * s));
                break;
            case Drag.Stroke when stroke is { Count: > 1 }:
            {
                var geo = new StreamGeometry();
                using (var g = geo.Open())
                {
                    g.BeginFigure(new Point(stroke[0].X * s, stroke[0].Y * s), false, false);
                    g.PolyLineTo(stroke.Skip(1).Select(p => new Point(p.X * s, p.Y * s)).ToList(), true, true);
                }
                var sp = new Pen(new SolidColorBrush(Color.FromArgb((byte)(style.Opacity * 255), col.R, col.G, col.B)), Math.Max(1, style.Width * s)) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
                dc.DrawGeometry(null, sp, geo);
                break;
            }
            case Drag.MoveAnnot when annotSel is { } sel:
            {
                var d = b0 - a0;
                var r = sel.Rect;
                dc.DrawRectangle(null, SolidSel, R(new VRect(r.X + d.X, r.Y + d.Y, r.W, r.H)));
                break;
            }
            case Drag.MoveObj when objSel is { } os:
            {
                var d = b0 - a0;
                foreach (var ob in os.Objs) dc.DrawRectangle(null, SolidSel, R(new VRect(ob.Bounds.X + d.X, ob.Bounds.Y + d.Y, ob.Bounds.W, ob.Bounds.H)));
                break;
            }
            case Drag.ResizeAnnot when annotSel is { } sel:
                dc.DrawRectangle(null, SolidSel, R(Resized(sel.Rect, handle, b0)));
                break;
            case Drag.ResizeObj when objSel is { } os:
                dc.DrawRectangle(null, SolidSel, R(Resized(os.Bounds, handle, b0)));
                break;
        }
    }

    void DrawSelection(DrawingContext dc, VRect r, bool handles)
    {
        double s = Scale;
        var rr = new Rect(r.X * s - 2, r.Y * s - 2, r.W * s + 4, r.H * s + 4);
        dc.DrawRectangle(null, SelPen, rr);
        if (!handles) return;
        foreach (var h in Handles(r))
            dc.DrawRectangle(HandleFill, SolidSel, new Rect(h.X * s - 4, h.Y * s - 4, 8, 8));
    }
}
