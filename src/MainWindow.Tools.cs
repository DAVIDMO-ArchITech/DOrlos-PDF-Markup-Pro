using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using PdfMarkupPro.Services;
using PdfMarkupPro.Views;

namespace PdfMarkupPro;

public partial class MainWindow
{
    static readonly (ToolKind Tool, string Icon, string Name, string Key, string Tip)[] ToolDefs =
    [
        (ToolKind.Select, "", "Select", "V", "Select markups and text. Double-click a markup to edit its comment."),
        (ToolKind.Hand, "", "Hand", "H", "Move the page around (or hold Space with any tool)."),
        (default, "", "", "", ""),
        (ToolKind.Edit, "", "Edit text & pictures", "E", "Click text to change it. Move, resize or delete pictures and shapes."),
        (ToolKind.AddText, "", "Add text", "T", "Click anywhere and type."),
        (ToolKind.Whiteout, "", "White-out", "W", "Drag to cover something with the page color."),
        (ToolKind.Redact, "", "Redact", "X", "Mark text or areas, then Apply to remove them for good."),
        (default, "", "", "", ""),
        (ToolKind.Highlight, "", "Highlight", "Y", "Drag over text (or an area of a scan)."),
        (ToolKind.Underline, "", "Underline", "U", "Drag over text."),
        (ToolKind.StrikeOut, "", "Strike out", "K", "Drag over text."),
        (ToolKind.Pen, "", "Pen", "P", "Draw freehand."),
        (ToolKind.Highlighter, "", "Highlighter marker", "M", "Draw a see-through marker stroke."),
        (ToolKind.Rect, "", "Rectangle", "R", "Drag a box. Shift for a square."),
        (ToolKind.Ellipse, "", "Ellipse", "O", "Drag an ellipse. Shift for a circle."),
        (ToolKind.Line, "", "Line", "L", "Drag a line. Shift for 45° steps."),
        (ToolKind.Arrow, "", "Arrow", "A", "Drag an arrow."),
        (ToolKind.Cloud, "", "Cloud", "C", "Drag a revision cloud around something."),
        (ToolKind.Note, "", "Note", "N", "Click to add a sticky note."),
        (ToolKind.TextBox, "", "Text box", "B", "Drag a box and type a comment into it."),
        (default, "", "", "", ""),
        (ToolKind.Stamp, "", "Stamp", "S", "Approved, Draft, Confidential, Sign here and your own."),
        (ToolKind.Signature, "", "Signature", "G", "Type, draw or use a picture of your signature."),
        (ToolKind.Picture, "", "Picture", "I", "Place a picture on the page."),
        (ToolKind.Icon, "", "Icon", "Q", "Thousands of icons: office, devices, hardware, people, arrows, symbols…"),
    ];

    readonly Dictionary<ToolKind, ToggleButton> toolButtons = [];

    void BuildToolButtons()
    {
        foreach (var d in ToolDefs)
        {
            if (d.Name.Length == 0) { ToolButtons.Children.Add(new Border().Also(b => b.SetResourceReference(StyleProperty, "ToolSep"))); continue; }
            var b = new ToggleButton
            {
                Content = new TextBlock { Text = d.Icon, FontFamily = (FontFamily)FindResource("IconFont"), FontSize = 17 },
                ToolTip = new ToolTip { Content = new StackPanel { Children = { new TextBlock { Text = $"{d.Name}  ({d.Key})", FontWeight = FontWeights.SemiBold }, new TextBlock { Text = d.Tip, Opacity = 0.8, MaxWidth = 280, TextWrapping = TextWrapping.Wrap } } } },
            };
            b.SetResourceReference(StyleProperty, "ToolButton");
            var tool = d.Tool;
            b.Click += (_, _) =>
            {
                if (View is { } v)
                {
                    // clicking the active picture/signature/icon tool again lets you choose a new one
                    if (v.Tool == tool && tool == ToolKind.Picture) v.Picture = null;
                    if (v.Tool == tool && tool == ToolKind.Signature) v.Signature = null;
                    if (v.Tool == tool && tool == ToolKind.Icon) v.Icon = null;
                    if (v.Tool == tool && tool is ToolKind.Picture or ToolKind.Signature or ToolKind.Icon) { v.Tool = ToolKind.Select; }
                    v.Tool = tool;
                    v.Focus();
                }
                SyncToolButtons();
            };
            toolButtons[tool] = b;
            ToolButtons.Children.Add(b);
        }
        SyncToolButtons();
    }

    void SyncToolButtons()
    {
        var t = View?.Tool ?? ToolKind.Select;
        foreach (var (k, b) in toolButtons) b.IsChecked = k == t && View != null;
    }

    static string ToolTitle(ToolKind t) => ToolDefs.FirstOrDefault(d => d.Tool == t && d.Name.Length > 0).Name ?? t.ToString();
    static string ToolIcon(ToolKind t) => ToolDefs.FirstOrDefault(d => d.Tool == t && d.Name.Length > 0).Icon ?? "";

    // ── property bar ────────────────────────────────────────────────────────

    static readonly (uint Argb, string Name)[] Palette =
    [
        (0xFF000000, "Black"), (0xFF1E3A8A, "Navy"), (0xFF2563EB, "Blue"), (0xFF0EA5E9, "Sky"), (0xFF16A34A, "Green"), (0xFFFFD60A, "Yellow"),
        (0xFFF97316, "Orange"), (0xFFE5484D, "Red"), (0xFFEC4899, "Pink"), (0xFF7C5CFC, "Purple"), (0xFF6B7280, "Gray"), (0xFFFFFFFF, "White"),
    ];

    static string ColorName(uint c) => Palette.FirstOrDefault(p => (p.Argb & 0xFFFFFF) == (c & 0xFFFFFF)).Name ?? $"#{c & 0xFFFFFF:X6}";
    static SolidColorBrush Brush(uint c) => new(Color.FromArgb(255, (byte)(c >> 16), (byte)(c >> 8), (byte)c));

    bool building;

    void UpdatePropBar()
    {
        building = true;
        try { BuildPropBar(); }
        finally { building = false; }
    }

    void BuildPropBar()
    {
        PropBar.Children.Clear();
        if (View is not { } v)
        {
            PropIcon.Text = "";
            PropName.Text = "Open a PDF to start";
            return;
        }
        var style = v.CurrentStyle;
        var target = v.Target;

        // what is being styled
        if (target == StyleTarget.Editor)
        {
            PropIcon.Text = "";
            PropName.Text = v.Editor!.Mode == EditorMode.EditLine ? "Editing text" : v.Editor.Mode == EditorMode.NewText ? "New text" : "Text box";
            AddFont(style, v);
            AddSize(style, v, "Font size");
            AddBoldItalic(style, v);
            AddColor(style, v);
            if (v.Editor.Mode == EditorMode.EditLine)
                AddNote($"PDF font: {PdfDoc.StripSubset(v.Editor.Line!.Font)}. Stand-in: {v.Editor.Matched.Name} ({v.Editor.MatchHow}).");
            AddButton("Done", "", async () => await v.CommitEditor(), primary: true);
            return;
        }
        if (target == StyleTarget.Markup && v.SelectedMarkup is { Info.Mine: { } m } sel)
        {
            PropIcon.Text = "";
            PropName.Text = PdfDoc.KindName(m.Kind);
            switch (m.Kind)
            {
                case MarkKind.Highlight or MarkKind.Underline or MarkKind.StrikeOut or MarkKind.Squiggly or MarkKind.Note:
                    AddColor(style, v); break;
                case MarkKind.Pen or MarkKind.Highlighter or MarkKind.Line or MarkKind.Arrow:
                    AddColor(style, v); AddWidth(style, v); AddOpacity(style, v); break;
                case MarkKind.Rect or MarkKind.Ellipse or MarkKind.Cloud:
                    AddColor(style, v); AddFill(style, v); AddWidth(style, v); AddOpacity(style, v); break;
                case MarkKind.TextBox:
                    AddFont(style, v); AddSize(style, v, "Font size"); AddBoldItalic(style, v); AddColor(style, v); AddFill(style, v); AddWidth(style, v, "Border"); break;
                case MarkKind.Stamp:
                    AddColor(style, v); AddOpacity(style, v); break;
                case MarkKind.Icon:
                    style.FontSize = Math.Round(m.Rect.H); AddSize(style, v, "Size"); AddColor(style, v); AddOpacity(style, v); break;
                case MarkKind.Signature:
                    AddColor(style, v); break;
                default:
                    AddOpacity(style, v); break;
            }
            AddButton("Comment…", "", async () => await v.EditSelectedComment());
            AddButton("Delete", "", async () => await v.DeleteSelection());
            return;
        }
        if (v.SelectedMarkup is { } other)
        {
            PropIcon.Text = "";
            PropName.Text = other.Info.Type + (other.Info.Author.Length > 0 ? " by " + other.Info.Author : "");
            AddNote("Made in another app: you can move it, comment on it or delete it.");
            AddButton("Comment…", "", async () => await v.EditSelectedComment());
            AddButton("Delete", "", async () => await v.DeleteSelection());
            return;
        }

        PropIcon.Text = ToolIcon(v.Tool);
        PropName.Text = ToolTitle(v.Tool);
        switch (v.Tool)
        {
            case ToolKind.Select:
                if (v.HasTextSelection)
                {
                    AddButton("Copy", "", () => { v.CopySelection(); return Task.CompletedTask; });
                    AddButton("Highlight", "", () => v.MarkSelection(MarkKind.Highlight));
                    AddButton("Underline", "", () => v.MarkSelection(MarkKind.Underline));
                    AddButton("Strike out", "", () => v.MarkSelection(MarkKind.StrikeOut));
                    AddButton("Redact", "", () => { v.MarkSelectionForRedaction(); v.Tool = ToolKind.Redact; return Task.CompletedTask; });
                }
                else AddNote("Click a markup to change or move it. Drag over text to copy, highlight or redact it.");
                break;
            case ToolKind.Hand:
                AddNote("Drag to move around. Ctrl + mouse wheel zooms.");
                break;
            case ToolKind.Edit:
                if (v.SelectedObjects is { } os)
                {
                    if (os.Line != null) AddButton("Edit this text", "", () => { v.Focus(); var k = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(v)!, 0, Key.Enter) { RoutedEvent = Keyboard.PreviewKeyDownEvent }; v.RaiseEvent(k); return Task.CompletedTask; });
                    AddButton("Delete", "", () => v.DeleteSelection());
                    AddNote(os.Line != null ? "Drag to move the line." : os.CanResize ? "Drag to move, drag a corner to resize." : $"{os.Objs.Count} item(s). Drag to move.");
                }
                else AddNote("Click text to change it. Click a picture or shape to move, resize or delete it. Drag around several things to pick them all.");
                break;
            case ToolKind.AddText:
                AddFont(style, v); AddSize(style, v, "Font size"); AddBoldItalic(style, v); AddColor(style, v);
                break;
            case ToolKind.Whiteout:
            {
                var match = new CheckBox { Content = "Match the page color", IsChecked = Settings.Current.WhiteoutMatchesBackground, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
                match.Click += (_, _) => { Settings.Current.WhiteoutMatchesBackground = match.IsChecked == true; UpdatePropBar(); };
                PropBar.Children.Add(match);
                if (!Settings.Current.WhiteoutMatchesBackground) { style.Color = style.Fill == 0 ? 0xFFFFFFFF : style.Fill; AddColor(style, v, fillToo: true); }
                AddNote("Covers what's under it. To remove text for good, use Redact.");
                break;
            }
            case ToolKind.Redact:
            {
                int n = v.RedactMarkCount;
                PropBar.Children.Add(new TextBlock { Text = n == 0 ? "Nothing marked yet." : $"{n} area(s) marked", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0), FontWeight = n > 0 ? FontWeights.SemiBold : FontWeights.Normal });
                AddButton("Apply redactions", "", () => v.ApplyRedactions(), primary: true, enabled: n > 0);
                AddButton("Find & redact…", "", () => { FindRedact_Click(this, new RoutedEventArgs()); return Task.CompletedTask; });
                AddButton("Clear marks", "", () => { v.ClearRedactMarks(); return Task.CompletedTask; }, enabled: n > 0);
                AddLabel("Box color");
                AddColor(style, v, compact: true);
                break;
            }
            case ToolKind.Highlight or ToolKind.Underline or ToolKind.StrikeOut or ToolKind.Squiggly or ToolKind.Note:
                AddColor(style, v);
                break;
            case ToolKind.Pen or ToolKind.Highlighter or ToolKind.Line or ToolKind.Arrow:
                AddColor(style, v); AddWidth(style, v); AddOpacity(style, v);
                break;
            case ToolKind.Rect or ToolKind.Ellipse or ToolKind.Cloud:
                AddColor(style, v); AddFill(style, v); AddWidth(style, v); AddOpacity(style, v);
                break;
            case ToolKind.TextBox:
                AddFont(style, v); AddSize(style, v, "Font size"); AddColor(style, v); AddFill(style, v); AddWidth(style, v, "Border");
                break;
            case ToolKind.Stamp:
            {
                var combo = new ComboBox { MinWidth = 170, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
                foreach (var st in Stamps.All) combo.Items.Add(st);
                combo.Items.Add("Make my own…");
                combo.SelectedItem = Stamps.All.Contains(v.StampText) ? v.StampText : null;
                if (combo.SelectedItem == null) { combo.Items.Insert(0, v.StampText); combo.SelectedIndex = 0; }
                combo.SelectionChanged += (_, _) =>
                {
                    if (building || combo.SelectedItem is not string s) return;
                    if (s == "Make my own…")
                    {
                        var txt = Dialogs.Input(this, "Your stamp", "Words on the stamp:", "");
                        if (string.IsNullOrWhiteSpace(txt)) { UpdatePropBar(); return; }
                        s = txt.Trim().ToUpperInvariant();
                        if (!Settings.Current.CustomStamps.Contains(s)) { Settings.Current.CustomStamps.Add(s); Settings.Current.Save(); }
                    }
                    v.StampText = s;
                    var ts = Settings.Current.StyleFor("Stamp");
                    ts.Color = Stamps.ColorFor(s);
                    UpdatePropBar();
                };
                PropBar.Children.Add(combo);
                AddColor(style, v); AddOpacity(style, v);
                AddNote("Click to place. Your name and today's date go under the word.");
                break;
            }
            case ToolKind.Signature:
                if (v.Signature is { } sig) PropBar.Children.Add(new Border { Child = Dialogs.Preview(sig, 26), Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center });
                AddButton(v.Signature == null ? "Choose…" : "Change…", "", () => { var s = Dialogs.Signature(this); if (s != null) v.Signature = s; UpdatePropBar(); return Task.CompletedTask; });
                AddNote("Click where it goes, or drag to set its size.");
                break;
            case ToolKind.Picture:
                AddButton(v.Picture == null ? "Choose picture…" : "Another picture…", "", () => { var p = Dialogs.PickPicture(this); if (p != null) v.Picture = p; UpdatePropBar(); return Task.CompletedTask; });
                if (v.Picture is { } pic) AddNote($"{pic.Width} × {pic.Height} px. Click to place, or drag to size it. Pictures can also be pasted (Ctrl+V).");
                break;
            case ToolKind.Icon:
                if (v.Icon is { } ic && IconCatalog.Get(ic.Set) is { } set)
                    PropBar.Children.Add(new TextBlock { Text = ic.Icon.Glyph, FontFamily = set.Family, FontSize = 22, Foreground = Brush(style.Color), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0), ToolTip = ic.Icon.Name });
                AddButton(v.Icon == null ? "Pick an icon…" : "Change…", "", () => { var p = Dialogs.PickIcon(this, v.Icon?.Set); if (p != null) v.Icon = p; UpdatePropBar(); return Task.CompletedTask; });
                AddSize(style, v, "Size");
                AddColor(style, v); AddOpacity(style, v);
                break;
        }
    }

    // ── property bar controls ───────────────────────────────────────────────

    void AddLabel(string text) => PropBar.Children.Add(new TextBlock { Text = text }.Also(t => t.SetResourceReference(StyleProperty, "BarLabel")));

    void AddNote(string text) => PropBar.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 6, 0), TextWrapping = TextWrapping.Wrap, MaxWidth = 620 }
        .Also(t => t.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorTertiaryBrush")));

    void AddButton(string text, string icon, Func<Task> act, bool primary = false, bool enabled = true)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal };
        sp.Children.Add(new TextBlock { Text = icon, FontFamily = (FontFamily)FindResource("IconFont"), FontSize = 13, VerticalAlignment = VerticalAlignment.Center }.Also(t => { if (primary) t.Foreground = Brushes.White; }));
        sp.Children.Add(new TextBlock { Text = text, Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
        var b = new Button { Content = sp, Margin = new Thickness(0, 0, 6, 0), IsEnabled = enabled, Padding = new Thickness(10, 5, 10, 5) };
        b.SetResourceReference(StyleProperty, primary ? "PrimaryButton" : "SubtleButton");
        if (primary) b.Padding = new Thickness(12, 6, 12, 6);
        b.Click += async (_, _) => { await act(); UpdatePropBar(); UpdateUi(); };
        PropBar.Children.Add(b);
    }

    async Task Apply(DocumentView v, ToolStyle s)
    {
        if (building) return;
        await v.ApplyStyle(s);
        Settings.Current.Save();
        UpdatePropBar();
    }

    void AddColor(ToolStyle style, DocumentView v, bool compact = false, bool fillToo = false)
    {
        if (!compact) AddLabel("Color");
        var group = "c" + Guid.NewGuid().ToString("N")[..6];
        var current = style.Color & 0xFFFFFF;
        var colors = Palette.Select(p => p.Argb).ToList();
        foreach (var rc in Settings.Current.RecentColors) if (!colors.Any(c => (c & 0xFFFFFF) == (rc & 0xFFFFFF))) colors.Add(rc);
        if (!colors.Any(c => (c & 0xFFFFFF) == current)) colors.Add(style.Color | 0xFF000000);
        var wrap = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        foreach (var c in compact ? colors.Take(4) : colors)
        {
            var rb = new RadioButton { GroupName = group, Background = Brush(c), ToolTip = ColorName(c), IsChecked = (c & 0xFFFFFF) == current };
            rb.SetResourceReference(StyleProperty, "Swatch");
            var col = c;
            rb.Checked += async (_, _) =>
            {
                var s = style.Clone();
                s.Color = col | 0xFF000000;
                if (fillToo) s.Fill = s.Color;
                await Apply(v, s);
            };
            wrap.Children.Add(rb);
        }
        var more = new Button { Content = "…", ToolTip = "Any color (hex code)", Padding = new Thickness(6, 0, 6, 0), Margin = new Thickness(2, 0, 0, 0) };
        more.SetResourceReference(StyleProperty, "SubtleButton");
        more.Click += async (_, _) =>
        {
            var hex = Dialogs.Input(this, "Color", "Hex color, like #1E88E5:", $"#{style.Color & 0xFFFFFF:X6}");
            if (hex == null) return;
            hex = hex.Trim().TrimStart('#');
            if (hex.Length == 3) hex = string.Concat(hex.Select(ch => $"{ch}{ch}"));
            if (hex.Length != 6 || !uint.TryParse(hex, System.Globalization.NumberStyles.HexNumber, null, out var rgb)) { Dialogs.Warn(this, "That isn't a color code."); return; }
            Settings.Current.UseColor(rgb | 0xFF000000);
            var s = style.Clone();
            s.Color = rgb | 0xFF000000;
            if (fillToo) s.Fill = s.Color;
            await Apply(v, s);
        };
        wrap.Children.Add(more);
        PropBar.Children.Add(wrap);
    }

    void AddFill(ToolStyle style, DocumentView v)
    {
        AddLabel("Fill");
        var combo = new ComboBox { MinWidth = 96, VerticalAlignment = VerticalAlignment.Center };
        combo.Items.Add(new ComboBoxItem { Content = "None", Tag = 0u });
        foreach (var (c, name) in Palette)
        {
            var sp = new StackPanel { Orientation = Orientation.Horizontal };
            sp.Children.Add(new Border { Width = 14, Height = 14, CornerRadius = new CornerRadius(3), Background = Brush(c), BorderBrush = Brushes.Gray, BorderThickness = new Thickness(0.5), Margin = new Thickness(0, 0, 6, 0) });
            sp.Children.Add(new TextBlock { Text = name });
            combo.Items.Add(new ComboBoxItem { Content = sp, Tag = c });
        }
        combo.SelectedItem = combo.Items.Cast<ComboBoxItem>().FirstOrDefault(i => (uint)i.Tag! == style.Fill) ?? combo.Items[0];
        combo.SelectionChanged += async (_, _) =>
        {
            if (combo.SelectedItem is not ComboBoxItem { Tag: uint c }) return;
            var s = style.Clone();
            s.Fill = c;
            await Apply(v, s);
        };
        PropBar.Children.Add(combo);
    }

    void AddWidth(ToolStyle style, DocumentView v, string label = "Width")
    {
        AddLabel(label);
        var combo = new ComboBox { Width = 76, VerticalAlignment = VerticalAlignment.Center, IsEditable = true };
        double[] widths = label == "Border" ? [0, 0.5, 1, 1.5, 2, 3, 4] : [0.5, 1, 1.5, 2, 3, 4, 6, 8, 12, 16, 24];
        foreach (var w in widths) combo.Items.Add(w == 0 ? "none" : $"{w} pt");
        combo.Text = style.Width == 0 ? "none" : $"{style.Width} pt";
        async void Commit()
        {
            var t = combo.Text.Replace("pt", "").Trim();
            double w = t == "none" ? 0 : double.TryParse(t, out var x) ? x : style.Width;
            if (Math.Abs(w - style.Width) < 0.01) return;
            var s = style.Clone();
            s.Width = Math.Clamp(w, 0, 72);
            await Apply(v, s);
        }
        combo.SelectionChanged += (_, _) => { if (combo.SelectedItem is string sel) { combo.Text = sel; Commit(); } };
        combo.KeyDown += (_, e) => { if (e.Key == Key.Enter) Commit(); };
        PropBar.Children.Add(combo);
    }

    void AddOpacity(ToolStyle style, DocumentView v)
    {
        AddLabel("Opacity");
        var slider = new Slider { Minimum = 10, Maximum = 100, Width = 90, Value = style.Opacity * 100, VerticalAlignment = VerticalAlignment.Center, IsSnapToTickEnabled = true, TickFrequency = 5, ToolTip = $"{style.Opacity:P0}" };
        slider.PreviewMouseUp += async (_, _) => { var s = style.Clone(); s.Opacity = slider.Value / 100; await Apply(v, s); };
        slider.KeyUp += async (_, _) => { var s = style.Clone(); s.Opacity = slider.Value / 100; await Apply(v, s); };
        PropBar.Children.Add(slider);
        PropBar.Children.Add(new TextBlock { Text = $"{Math.Round(style.Opacity * 100)}%", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 0, 0), FontSize = 12, Width = 34 });
    }

    void AddSize(ToolStyle style, DocumentView v, string label)
    {
        AddLabel(label);
        var combo = new ComboBox { Width = 68, IsEditable = true, VerticalAlignment = VerticalAlignment.Center };
        foreach (var s in new[] { 6, 7, 8, 9, 10, 10.5, 11, 12, 14, 16, 18, 20, 24, 28, 32, 36, 48, 60, 72 }) combo.Items.Add(s.ToString());
        combo.Text = Math.Round(style.FontSize, 1).ToString();
        async void Commit()
        {
            if (!double.TryParse(combo.Text, out var size) || size <= 0 || Math.Abs(size - style.FontSize) < 0.05) return;
            var s = style.Clone();
            s.FontSize = Math.Clamp(size, 1, 500);
            await Apply(v, s);
        }
        combo.SelectionChanged += (_, _) => { if (combo.SelectedItem is string sel) { combo.Text = sel; Commit(); } };
        combo.KeyDown += (_, e) => { if (e.Key == Key.Enter) { Commit(); e.Handled = true; } };
        combo.LostKeyboardFocus += (_, _) => Commit();
        PropBar.Children.Add(combo);
    }

    void AddBoldItalic(ToolStyle style, DocumentView v)
    {
        var b = new ToggleButton { Content = new TextBlock { Text = "B", FontWeight = FontWeights.Bold, FontSize = 14 }, IsChecked = style.Bold, ToolTip = "Bold", Margin = new Thickness(8, 0, 0, 0) };
        var i = new ToggleButton { Content = new TextBlock { Text = "I", FontStyle = FontStyles.Italic, FontFamily = new FontFamily("Georgia"), FontSize = 14 }, IsChecked = style.Italic, ToolTip = "Italic" };
        b.SetResourceReference(StyleProperty, "SmallToggle");
        i.SetResourceReference(StyleProperty, "SmallToggle");
        b.Click += async (_, _) => { var s = style.Clone(); s.Bold = b.IsChecked == true; await Apply(v, s); };
        i.Click += async (_, _) => { var s = style.Clone(); s.Italic = i.IsChecked == true; await Apply(v, s); };
        PropBar.Children.Add(b);
        PropBar.Children.Add(i);
    }

    /// <summary>The font list, grouped: this document's fonts, standard, matching, script, barcodes, Windows, icons.</summary>
    void AddFont(ToolStyle style, DocumentView v)
    {
        AddLabel("Font");
        var all = new List<FontEntry>();
        if (active?.DocFonts is { } docFonts) all.AddRange(docFonts);
        all.AddRange(FontCatalog.All);
        var cvs = new ListCollectionView(all);
        cvs.GroupDescriptions.Add(new PropertyGroupDescription(nameof(FontEntry.Group)));
        var combo = new ComboBox
        {
            Width = 210, VerticalAlignment = VerticalAlignment.Center, ItemsSource = cvs, IsEditable = true, IsTextSearchEnabled = true,
            MaxDropDownHeight = 520,
        };
        TextSearch.SetTextPath(combo, nameof(FontEntry.Name));
        VirtualizingPanel.SetIsVirtualizingWhenGrouping(combo, true);
        VirtualizingPanel.SetIsVirtualizing(combo, true);
        combo.ItemsPanel = new ItemsPanelTemplate(new FrameworkElementFactory(typeof(VirtualizingStackPanel)));
        combo.ItemTemplate = FontItemTemplate();
        var header = new DataTemplate();
        var ht = new FrameworkElementFactory(typeof(TextBlock));
        ht.SetBinding(TextBlock.TextProperty, new Binding("Name"));
        ht.SetValue(TextBlock.FontWeightProperty, FontWeights.SemiBold);
        ht.SetValue(TextBlock.FontSizeProperty, 11.0);
        ht.SetValue(TextBlock.MarginProperty, new Thickness(8, 8, 0, 3));
        ht.SetResourceReference(TextBlock.ForegroundProperty, "BrandBrush");
        header.VisualTree = ht;
        combo.GroupStyle.Add(new GroupStyle { HeaderTemplate = header });
        var cur = all.FirstOrDefault(f => f.Key == style.FontKey) ?? (v.Editor is { } ed ? ed.Font : FontCatalog.Default);
        combo.SelectedItem = cur;
        combo.SelectionChanged += async (_, _) =>
        {
            if (building || combo.SelectedItem is not FontEntry f) return;
            if (f.IsIconSet)
            {
                // an icon set: pick an icon and place it as a vector icon
                var pick = Dialogs.PickIcon(this, f.IconSet);
                if (pick != null) { v.Icon = pick; await v.CommitEditor(); v.Tool = ToolKind.Icon; }
                UpdatePropBar();
                return;
            }
            if (f.Key.StartsWith("doc:") && active != null && docFontMatch.TryGetValue(active, out var map) && map.TryGetValue(f.Key, out var m)) f = m;
            var s = style.Clone();
            s.FontKey = f.Key;
            if (!f.HasBold) s.Bold &= true;
            await Apply(v, s);
            Say(f.Note.Length > 0 ? $"{f.Name}: {f.Note}" : f.Name);
        };
        PropBar.Children.Add(combo);
    }

    static DataTemplate FontItemTemplate()
    {
        var t = new DataTemplate(typeof(FontEntry));
        var dock = new FrameworkElementFactory(typeof(DockPanel));
        dock.SetValue(WidthProperty, 300.0);
        var sample = new FrameworkElementFactory(typeof(TextBlock));
        sample.SetValue(DockPanel.DockProperty, Dock.Right);
        sample.SetValue(TextBlock.TextProperty, "Abc 123");
        sample.SetBinding(TextBlock.FontFamilyProperty, new Binding(nameof(FontEntry.Wpf)));
        sample.SetBinding(VisibilityProperty, new Binding(nameof(FontEntry.IsIconSet)) { Converter = new InverseVis() });
        sample.SetValue(TextBlock.FontSizeProperty, 14.0);
        sample.SetValue(TextBlock.MarginProperty, new Thickness(8, 0, 0, 0));
        sample.SetValue(TextBlock.OpacityProperty, 0.85);
        dock.AppendChild(sample);
        var name = new FrameworkElementFactory(typeof(TextBlock));
        name.SetBinding(TextBlock.TextProperty, new Binding(nameof(FontEntry.Name)));
        name.SetBinding(ToolTipProperty, new Binding(nameof(FontEntry.Note)));
        name.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
        dock.AppendChild(name);
        t.VisualTree = dock;
        return t;
    }

    sealed class InverseVis : IValueConverter
    {
        public object Convert(object value, Type t, object p, System.Globalization.CultureInfo c) => value is true ? Visibility.Collapsed : Visibility.Visible;
        public object ConvertBack(object value, Type t, object p, System.Globalization.CultureInfo c) => throw new NotSupportedException();
    }
}
