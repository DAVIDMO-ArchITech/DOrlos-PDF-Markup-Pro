using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Text;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using PdfMarkupPro.Services;

namespace PdfMarkupPro.Views;

public sealed class PageThumb : INotifyPropertyChanged
{
    public int Index { get; set; }
    public string Label => (Index + 1).ToString();
    BitmapSource? image;
    public BitmapSource? Image { get => image; set { image = value; PropertyChanged?.Invoke(this, new(nameof(Image))); } }
    public double Width { get; set; } = 120;
    public double Height { get; set; } = 155;
    public bool Rendering;
    public event PropertyChangedEventHandler? PropertyChanged;
    public void Refresh() => PropertyChanged?.Invoke(this, new(nameof(Label)));
}

public sealed class CommentRow
{
    public int Page { get; init; }
    public int Index { get; init; }
    public string Type { get; init; } = "";
    public string Author { get; init; } = "";
    public string Date { get; init; } = "";
    public string Contents { get; init; } = "";
    public Brush Swatch { get; init; } = Brushes.Gray;
    public string Header => $"{Type} · page {Page + 1}";
    public string Byline => string.Join(" · ", new[] { Author, Date }.Where(s => s.Length > 0));
    public VRect Rect { get; init; }
}

/// <summary>The panel on the left: pages, bookmarks, comments, search and fonts.</summary>
public sealed class SidePanel : DockPanel
{
    readonly DocumentView view;
    PdfDoc Doc => view.Doc;
    readonly ContentControl host = new();
    readonly StackPanel tabStrip = new() { Width = 44, Margin = new Thickness(0, 6, 0, 0) };
    readonly Dictionary<string, FrameworkElement> pages = [];
    readonly Dictionary<string, ToggleButton> tabButtons = [];
    string current = "";

    // pages
    readonly ObservableCollection<PageThumb> thumbs = [];
    readonly ListBox thumbList = new();
    // comments
    readonly ObservableCollection<CommentRow> comments = [];
    readonly ListBox commentList = new();
    readonly TextBox commentFilter = new();
    readonly ComboBox commentType = new() { MinWidth = 110 };
    // search
    readonly TextBox searchBox = new();
    readonly CheckBox matchCase = new() { Content = "Match case" }, wholeWord = new() { Content = "Whole words" };
    readonly ListBox resultList = new();
    readonly TextBlock resultInfo = new() { FontSize = 12, Opacity = 0.75, Margin = new Thickness(0, 6, 0, 4), TextWrapping = TextWrapping.Wrap };
    List<SearchHit> hits = [];
    int hitIndex = -1;
    // bookmarks & fonts
    readonly TreeView bookmarkTree = new() { BorderThickness = new Thickness(0) };
    readonly StackPanel fontList = new();
    readonly System.Windows.Threading.DispatcherTimer refreshTimer;

    public SidePanel(DocumentView view)
    {
        this.view = view;
        LastChildFill = true;
        DockPanel.SetDock(tabStrip, Dock.Left);
        Children.Add(new Border { Child = tabStrip, BorderThickness = new Thickness(0, 0, 1, 0) }.Also(b => { b.SetResourceReference(Border.BorderBrushProperty, "DividerStrokeColorDefaultBrush"); DockPanel.SetDock(b, Dock.Left); }));
        Children.Add(host);

        AddTab("pages", "", "Pages (drag to reorder)", BuildPages());
        AddTab("bookmarks", "", "Bookmarks", BuildBookmarks());
        AddTab("comments", "", "Comments and markups", BuildComments());
        AddTab("search", "", "Find (Ctrl+F)", BuildSearch());
        AddTab("fonts", "", "Fonts in this document", BuildFonts());
        Show("pages");

        refreshTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        refreshTimer.Tick += (_, _) => { refreshTimer.Stop(); RefreshComments(); if (current == "fonts") RefreshFonts(); };
        view.DocumentChanged += OnDocChanged;
        view.Doc.Changed += c => Dispatcher.InvokeAsync(() => OnStructure(c));
        view.PageChanged += () =>
        {
            if (current == "pages" && view.CurrentPage < thumbs.Count && thumbList.SelectedItems.Count <= 1)
            {
                syncing = true;
                thumbList.SelectedIndex = view.CurrentPage;
                thumbList.ScrollIntoView(thumbList.SelectedItem);
                syncing = false;
            }
        };
        RebuildThumbs();
        RefreshComments();
        RefreshBookmarks();
    }

    bool syncing;

    void AddTab(string key, string icon, string tip, FrameworkElement content)
    {
        var b = new ToggleButton { Content = new TextBlock { Text = icon, FontFamily = (FontFamily)Application.Current.FindResource("IconFont"), FontSize = 16 }, ToolTip = tip, Margin = new Thickness(4, 2, 4, 2) };
        b.SetResourceReference(StyleProperty, "ToolButton");
        b.Click += (_, _) => Show(key);
        tabButtons[key] = b;
        tabStrip.Children.Add(b);
        pages[key] = content;
    }

    public void Show(string key)
    {
        current = key;
        host.Content = pages[key];
        foreach (var (k, b) in tabButtons) b.IsChecked = k == key;
        if (key == "fonts") RefreshFonts();
        if (key == "search") Dispatcher.InvokeAsync(() => { searchBox.Focus(); searchBox.SelectAll(); }, System.Windows.Threading.DispatcherPriority.Input);
    }

    static TextBlock Header(string text) => new TextBlock { Text = text.ToUpperInvariant() }.Also(t => t.SetResourceReference(StyleProperty, "PanelHeader"));

    Button SmallButton(string icon, string tip, Action click)
    {
        var b = new Button { Content = new TextBlock { Text = icon, FontFamily = (FontFamily)Application.Current.FindResource("IconFont"), FontSize = 14 }, ToolTip = tip };
        b.SetResourceReference(StyleProperty, "SubtleButton");
        b.Width = 30; b.Height = 30; b.Padding = new Thickness(0); b.Margin = new Thickness(1, 0, 1, 0);
        b.Click += (_, _) => click();
        return b;
    }

    // ── pages ───────────────────────────────────────────────────────────────

    FrameworkElement BuildPages()
    {
        var dock = new DockPanel();
        var bar = new System.Windows.Controls.Primitives.UniformGrid { Rows = 1, Margin = new Thickness(4, 6, 4, 2), HorizontalAlignment = HorizontalAlignment.Left };
        bar.Children.Add(SmallButton("", "Turn left", () => _ = Rotate(-1)).Also(b => b.RenderTransform = new ScaleTransform(-1, 1, 15, 0)));
        bar.Children.Add(SmallButton("", "Turn right", () => _ = Rotate(1)));
        bar.Children.Add(SmallButton("", "Insert a blank page after", () => _ = InsertBlank()));
        bar.Children.Add(SmallButton("", "Insert pages from another PDF…", () => _ = InsertFromFile()));
        bar.Children.Add(SmallButton("", "Save the selected pages as a new PDF…", ExtractSelected));
        bar.Children.Add(SmallButton("", "Delete the selected pages", () => _ = DeleteSelected()));
        DockPanel.SetDock(bar, Dock.Top);
        dock.Children.Add(bar);

        thumbList.ItemsSource = thumbs;
        thumbList.SelectionMode = SelectionMode.Extended;
        thumbList.BorderThickness = new Thickness(0);
        thumbList.Background = Brushes.Transparent;
        thumbList.HorizontalContentAlignment = HorizontalAlignment.Center;
        VirtualizingPanel.SetIsVirtualizing(thumbList, true);
        VirtualizingPanel.SetVirtualizationMode(thumbList, VirtualizationMode.Standard);
        ScrollViewer.SetHorizontalScrollBarVisibility(thumbList, ScrollBarVisibility.Disabled);
        thumbList.ItemTemplate = ThumbTemplate();
        thumbList.SelectionChanged += (_, _) =>
        {
            if (!syncing && thumbList.SelectedItems.Count == 1 && thumbList.SelectedItem is PageThumb t) view.GoToPage(t.Index);
        };
        thumbList.KeyDown += (_, e) => { if (e.Key == Key.Delete) { _ = DeleteSelected(); e.Handled = true; } };
        var menu = new ContextMenu();
        void Mi(string h, Action a) { var mi = new MenuItem { Header = h }; mi.Click += (_, _) => a(); menu.Items.Add(mi); }
        Mi("Turn right", () => _ = Rotate(1));
        Mi("Turn left", () => _ = Rotate(-1));
        Mi("Insert a blank page after", () => _ = InsertBlank());
        Mi("Insert pages from another PDF…", () => _ = InsertFromFile());
        Mi("Duplicate", () => _ = Duplicate());
        Mi("Save as a new PDF…", ExtractSelected);
        menu.Items.Add(new Separator());
        Mi("Delete", () => _ = DeleteSelected());
        thumbList.ContextMenu = menu;
        SetupDrag();
        dock.Children.Add(thumbList);
        return dock;
    }

    DataTemplate ThumbTemplate()
    {
        var t = new DataTemplate(typeof(PageThumb));
        var stack = new FrameworkElementFactory(typeof(StackPanel));
        stack.SetValue(MarginProperty, new Thickness(4, 6, 4, 2));
        var border = new FrameworkElementFactory(typeof(Border));
        border.SetValue(Border.BackgroundProperty, Brushes.White);
        border.SetValue(Border.BorderBrushProperty, new SolidColorBrush(Color.FromArgb(60, 0, 0, 0)));
        border.SetValue(Border.BorderThicknessProperty, new Thickness(1));
        border.SetBinding(WidthProperty, new Binding(nameof(PageThumb.Width)));
        border.SetBinding(HeightProperty, new Binding(nameof(PageThumb.Height)));
        var img = new FrameworkElementFactory(typeof(Image));
        img.SetBinding(Image.SourceProperty, new Binding(nameof(PageThumb.Image)));
        img.SetValue(RenderOptions.BitmapScalingModeProperty, BitmapScalingMode.HighQuality);
        img.AddHandler(LoadedEvent, new RoutedEventHandler((s, _) => { if (s is Image i && i.DataContext is PageThumb pt) RequestThumb(pt); }));
        border.AppendChild(img);
        stack.AppendChild(border);
        var label = new FrameworkElementFactory(typeof(TextBlock));
        label.SetBinding(TextBlock.TextProperty, new Binding(nameof(PageThumb.Label)));
        label.SetValue(TextBlock.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        label.SetValue(TextBlock.FontSizeProperty, 11.0);
        label.SetValue(MarginProperty, new Thickness(0, 3, 0, 0));
        stack.AppendChild(label);
        t.VisualTree = stack;
        return t;
    }

    readonly SemaphoreSlim thumbGate = new(2, 2);
    int thumbGen;

    async void RequestThumb(PageThumb t)
    {
        if (t.Image != null || t.Rendering || t.Index >= Doc.PageCount) return;
        t.Rendering = true;
        int gen = thumbGen;
        await thumbGate.WaitAsync();
        try
        {
            if (gen != thumbGen) return;
            var g = Doc.Geom(t.Index);
            double dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
            double scale = t.Width / g.Width * dpi;
            int idx = t.Index;
            var r = await Task.Run(() => Doc.Render(idx, scale));
            if (gen == thumbGen) t.Image = DocumentView.ToBitmap(r);
        }
        catch { }
        finally { t.Rendering = false; thumbGate.Release(); }
    }

    void RebuildThumbs()
    {
        thumbGen++;
        thumbs.Clear();
        for (int i = 0; i < Doc.PageCount; i++)
        {
            var g = Doc.Geom(i);
            double w = 120, h = w * g.Height / g.Width;
            if (h > 170) { h = 170; w = h * g.Width / g.Height; }
            thumbs.Add(new PageThumb { Index = i, Width = w, Height = h });
        }
    }

    void OnStructure(DocChange c)
    {
        if (c.Structural) { RebuildThumbs(); RefreshBookmarks(); }
        else if (c.Pages != null)
            foreach (var p in c.Pages) if (p < thumbs.Count) { var t = thumbs[p]; t.Image = null; RequestThumb(t); }
    }

    void OnDocChanged()
    {
        refreshTimer.Stop();
        refreshTimer.Start();
    }

    List<int> SelectedPages()
    {
        var list = thumbList.SelectedItems.Cast<PageThumb>().Select(t => t.Index).Order().ToList();
        return list.Count > 0 ? list : [view.CurrentPage];
    }

    async Task Rotate(int dir) { var sel = SelectedPages(); await view.RunEdit(() => Doc.RotatePages(sel, dir)); Reselect(sel); }

    async Task InsertBlank()
    {
        var after = SelectedPages().Max();
        var g = Doc.Geom(after);
        await view.RunEdit(() => Doc.InsertBlankPage(after + 1, g.Rotation % 2 == 0 ? g.Width : g.Height, g.Rotation % 2 == 0 ? g.Height : g.Width));
        Reselect([after + 1]);
        view.GoToPage(after + 1);
    }

    async Task InsertFromFile()
    {
        var dlg = new OpenFileDialog { Filter = "PDF files|*.pdf", Title = "Insert pages from" };
        if (dlg.ShowDialog(Window.GetWindow(this)) != true) return;
        var after = SelectedPages().Max();
        PdfDoc? other = null;
        try
        {
            try { other = PdfDoc.OpenFile(dlg.FileName); }
            catch (PdfPasswordException)
            {
                var pw = Dialogs.Password(Window.GetWindow(this), Path.GetFileName(dlg.FileName), "This PDF is locked.");
                if (pw == null) return;
                other = PdfDoc.OpenFile(dlg.FileName, pw);
            }
            var o = other;
            await view.RunEdit(() => Doc.InsertPagesFrom(o, after + 1));
            view.GoToPage(after + 1);
        }
        catch (Exception ex) { Dialogs.Warn(Window.GetWindow(this), "Those pages could not be added: " + ex.Message); }
        finally { other?.Dispose(); }
    }

    async Task Duplicate()
    {
        var sel = SelectedPages();
        var bytes = Doc.ExtractPages(sel);
        using var copy = PdfDoc.Open(bytes);
        await view.RunEdit(() => Doc.InsertPagesFrom(copy, sel.Max() + 1));
    }

    void ExtractSelected()
    {
        var sel = SelectedPages();
        var baseName = Path.GetFileNameWithoutExtension(Doc.FilePath ?? "Document");
        var dlg = new SaveFileDialog { Filter = "PDF files|*.pdf", FileName = $"{baseName} - pages {PageList(sel)}.pdf" };
        if (dlg.ShowDialog(Window.GetWindow(this)) != true) return;
        try { File.WriteAllBytes(dlg.FileName, Doc.ExtractPages(sel)); view.Say2($"Saved {sel.Count} page(s) to {Path.GetFileName(dlg.FileName)}."); }
        catch (Exception ex) { Dialogs.Warn(Window.GetWindow(this), "The pages could not be saved: " + ex.Message); }
    }

    static string PageList(List<int> pages)
    {
        var parts = new List<string>();
        for (int i = 0; i < pages.Count;)
        {
            int j = i;
            while (j + 1 < pages.Count && pages[j + 1] == pages[j] + 1) j++;
            parts.Add(j > i ? $"{pages[i] + 1}-{pages[j] + 1}" : $"{pages[i] + 1}");
            i = j + 1;
        }
        return string.Join(",", parts);
    }

    async Task DeleteSelected()
    {
        var sel = SelectedPages();
        if (sel.Count >= Doc.PageCount) { Dialogs.Warn(Window.GetWindow(this), "A PDF needs at least one page. Keep one, or close the file instead."); return; }
        if (!Dialogs.Confirm(Window.GetWindow(this), "Delete pages", $"Delete {sel.Count} page(s): {PageList(sel)}? Ctrl+Z brings them back.", "Delete")) return;
        await view.RunEdit(() => Doc.DeletePages(sel));
    }

    void Reselect(List<int> pagesToSelect)
    {
        thumbList.SelectedItems.Clear();
        foreach (var p in pagesToSelect) if (p < thumbs.Count) thumbList.SelectedItems.Add(thumbs[p]);
    }

    Point dragFrom;
    bool dragArmed;

    void SetupDrag()
    {
        thumbList.AllowDrop = true;
        thumbList.PreviewMouseLeftButtonDown += (_, e) => { dragFrom = e.GetPosition(thumbList); dragArmed = ItemAt(e.OriginalSource) != null; };
        thumbList.PreviewMouseMove += (_, e) =>
        {
            if (!dragArmed || e.LeftButton != MouseButtonState.Pressed) return;
            if ((e.GetPosition(thumbList) - dragFrom).Length < 8) return;
            dragArmed = false;
            var sel = SelectedPages();
            DragDrop.DoDragDrop(thumbList, new DataObject("pdf-pages", sel), DragDropEffects.Move);
        };
        thumbList.DragOver += (_, e) => { e.Effects = e.Data.GetDataPresent("pdf-pages") ? DragDropEffects.Move : DragDropEffects.None; e.Handled = true; };
        thumbList.Drop += async (_, e) =>
        {
            if (e.Data.GetData("pdf-pages") is not List<int> sel) return;
            var target = ItemAt(e.OriginalSource);
            int dest;
            if (target == null) dest = Doc.PageCount;
            else
            {
                var item = (ListBoxItem)thumbList.ItemContainerGenerator.ContainerFromItem(target);
                bool after = item != null && e.GetPosition(item).Y > item.ActualHeight / 2;
                dest = target.Index + (after ? 1 : 0);
            }
            // destination counted in the list without the moved pages
            int destAfterRemoval = dest - sel.Count(p => p < dest);
            if (sel.SequenceEqual(Enumerable.Range(destAfterRemoval, sel.Count))) return;
            await view.RunEdit(() => Doc.MovePages(sel, destAfterRemoval));
            Reselect(Enumerable.Range(destAfterRemoval, sel.Count).ToList());
        };
    }

    PageThumb? ItemAt(object source)
    {
        for (var d = source as DependencyObject; d != null; d = d is Visual ? VisualTreeHelper.GetParent(d) : null)
            if (d is ListBoxItem li) return li.DataContext as PageThumb;
        return null;
    }

    // ── bookmarks ───────────────────────────────────────────────────────────

    FrameworkElement BuildBookmarks()
    {
        var dock = new DockPanel();
        var h = Header("Bookmarks");
        DockPanel.SetDock(h, Dock.Top);
        dock.Children.Add(h);
        bookmarkTree.SelectedItemChanged += (_, e) => { if (e.NewValue is TreeViewItem { Tag: int p } && p >= 0) view.GoToPage(p); };
        dock.Children.Add(bookmarkTree);
        return dock;
    }

    void RefreshBookmarks()
    {
        bookmarkTree.Items.Clear();
        var marks = Doc.Bookmarks();
        void Add(ItemsControl parent, List<Bookmark> list, int depth)
        {
            foreach (var b in list)
            {
                var item = new TreeViewItem { Header = b.Title, Tag = b.Page, IsExpanded = depth == 0, ToolTip = b.Page >= 0 ? $"Page {b.Page + 1}" : null };
                Add(item, b.Children, depth + 1);
                parent.Items.Add(item);
            }
        }
        Add(bookmarkTree, marks, 0);
        if (marks.Count == 0) bookmarkTree.Items.Add(new TreeViewItem { Header = "This PDF has no bookmarks.", IsEnabled = false });
    }

    // ── comments ────────────────────────────────────────────────────────────

    FrameworkElement BuildComments()
    {
        var dock = new DockPanel();
        var top = new StackPanel { Margin = new Thickness(8, 6, 8, 4) };
        var row = new DockPanel();
        var export = SmallButton("", "Export the list as a spreadsheet (CSV)…", ExportComments);
        var del = SmallButton("", "Delete the selected markup", () => _ = DeleteComment());
        DockPanel.SetDock(export, Dock.Right); DockPanel.SetDock(del, Dock.Right);
        row.Children.Add(export); row.Children.Add(del);
        commentType.Items.Add("All types");
        commentType.SelectedIndex = 0;
        commentType.SelectionChanged += (_, _) => FilterComments();
        row.Children.Add(commentType);
        top.Children.Add(row);
        commentFilter.Margin = new Thickness(0, 6, 0, 0);
        commentFilter.ToolTip = "Filter by words or author";
        commentFilter.TextChanged += (_, _) => FilterComments();
        top.Children.Add(commentFilter.WithHint("Filter by words or author"));
        DockPanel.SetDock(top, Dock.Top);
        dock.Children.Add(top);

        commentList.ItemsSource = comments;
        commentList.BorderThickness = new Thickness(0);
        commentList.Background = Brushes.Transparent;
        ScrollViewer.SetHorizontalScrollBarVisibility(commentList, ScrollBarVisibility.Disabled);
        commentList.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        commentList.ItemTemplate = CommentTemplate();
        commentList.SelectionChanged += (_, _) => { if (commentList.SelectedItem is CommentRow r) { view.Reveal(r.Page, r.Rect); view.SelectMarkup(r.Page, r.Index); } };
        commentList.MouseDoubleClick += (_, _) => { if (commentList.SelectedItem is CommentRow r) _ = view.EditComment(r.Page, r.Index); };
        dock.Children.Add(commentList);
        return dock;
    }

    static DataTemplate CommentTemplate()
    {
        var t = new DataTemplate(typeof(CommentRow));
        var grid = new FrameworkElementFactory(typeof(DockPanel));
        grid.SetValue(MarginProperty, new Thickness(0, 4, 0, 4));
        var sw = new FrameworkElementFactory(typeof(Border));
        sw.SetValue(WidthProperty, 4.0);
        sw.SetValue(Border.CornerRadiusProperty, new CornerRadius(2));
        sw.SetBinding(Border.BackgroundProperty, new Binding(nameof(CommentRow.Swatch)));
        sw.SetValue(MarginProperty, new Thickness(0, 0, 8, 0));
        sw.SetValue(DockPanel.DockProperty, Dock.Left);
        grid.AppendChild(sw);
        var st = new FrameworkElementFactory(typeof(StackPanel));
        void Line(string path, double size, double opacity, bool bold, bool wrap)
        {
            var tb = new FrameworkElementFactory(typeof(TextBlock));
            tb.SetBinding(TextBlock.TextProperty, new Binding(path));
            tb.SetValue(TextBlock.FontSizeProperty, size);
            tb.SetValue(OpacityProperty, opacity);
            if (bold) tb.SetValue(TextBlock.FontWeightProperty, FontWeights.SemiBold);
            tb.SetValue(TextBlock.TextWrappingProperty, wrap ? TextWrapping.Wrap : TextWrapping.NoWrap);
            tb.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
            if (wrap) tb.SetValue(TextBlock.MaxHeightProperty, 60.0);
            st.AppendChild(tb);
        }
        Line(nameof(CommentRow.Header), 12, 1, true, false);
        Line(nameof(CommentRow.Contents), 12.5, 0.95, false, true);
        Line(nameof(CommentRow.Byline), 11, 0.6, false, false);
        grid.AppendChild(st);
        t.VisualTree = grid;
        return t;
    }

    List<CommentRow> allComments = [];
    int commentGen;

    async void RefreshComments()
    {
        int gen = ++commentGen;
        var doc = Doc;
        List<CommentRow> rows;
        try
        {
            rows = await Task.Run(() =>
            {
                var list = new List<CommentRow>();
                for (int p = 0; p < doc.PageCount; p++)
                    foreach (var a in doc.GetAnnots(p).Where(a => a.IsComment && a.Subtype != 16))
                        list.Add(new CommentRow
                        {
                            Page = p, Index = a.Index, Type = a.Mine is { } m ? PdfDoc.KindName(m.Kind) : a.Type, Author = a.Author, Date = a.Date,
                            Contents = a.Contents.Length > 0 ? a.Contents : a.Mine?.Text ?? "", Rect = a.Rect,
                            Swatch = Frozen(Color.FromArgb(255, (byte)((a.Mine?.Color ?? a.Argb) >> 16), (byte)((a.Mine?.Color ?? a.Argb) >> 8), (byte)(a.Mine?.Color ?? a.Argb))),
                        });
                return list;
            });
        }
        catch { return; }
        if (gen != commentGen) return;
        allComments = rows;
        var types = rows.Select(r => r.Type).Distinct().Order().ToList();
        var sel = commentType.SelectedItem as string;
        commentType.Items.Clear();
        commentType.Items.Add("All types");
        foreach (var t in types) commentType.Items.Add(t);
        commentType.SelectedItem = sel != null && types.Contains(sel) ? sel : "All types";
        FilterComments();
        tabButtons["comments"].ToolTip = $"Comments and markups ({rows.Count})";
    }

    static Brush Frozen(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }

    void FilterComments()
    {
        var type = commentType.SelectedItem as string ?? "All types";
        var f = commentFilter.Text.Trim();
        comments.Clear();
        foreach (var r in allComments)
        {
            if (type != "All types" && r.Type != type) continue;
            if (f.Length > 0 && !(r.Contents + " " + r.Author + " " + r.Type).Contains(f, StringComparison.CurrentCultureIgnoreCase)) continue;
            comments.Add(r);
        }
    }

    async Task DeleteComment()
    {
        if (commentList.SelectedItem is not CommentRow r) return;
        await view.RunEdit(() => Doc.DeleteAnnots(r.Page, [r.Index]));
    }

    void ExportComments()
    {
        var baseName = Path.GetFileNameWithoutExtension(Doc.FilePath ?? "Document");
        var dlg = new SaveFileDialog { Filter = "Spreadsheet (CSV)|*.csv", FileName = baseName + " - comments.csv" };
        if (dlg.ShowDialog(Window.GetWindow(this)) != true) return;
        static string Q(string s) => "\"" + s.Replace("\"", "\"\"") + "\"";
        var sb = new StringBuilder("Page,Type,Author,Date,Comment\r\n");
        foreach (var r in comments) sb.Append($"{r.Page + 1},{Q(r.Type)},{Q(r.Author)},{Q(r.Date)},{Q(r.Contents)}\r\n");
        try { File.WriteAllText(dlg.FileName, sb.ToString(), new UTF8Encoding(true)); view.Say2($"Exported {comments.Count} comment(s)."); }
        catch (Exception ex) { Dialogs.Warn(Window.GetWindow(this), "Could not write the file: " + ex.Message); }
    }

    // ── search ──────────────────────────────────────────────────────────────

    FrameworkElement BuildSearch()
    {
        var dock = new DockPanel();
        var top = new StackPanel { Margin = new Thickness(8, 8, 8, 4) };
        searchBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { if (Keyboard.Modifiers == ModifierKeys.Shift) Next(-1); else if (hits.Count > 0 && lastQuery == Query) Next(1); else _ = RunSearch(); e.Handled = true; }
        };
        top.Children.Add(searchBox.WithHint("Find in document"));
        var opts = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        matchCase.Margin = new Thickness(0, 0, 12, 0);
        opts.Children.Add(matchCase); opts.Children.Add(wholeWord);
        top.Children.Add(opts);
        var btns = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        var find = new Button { Content = "Find", Padding = new Thickness(14, 4, 14, 4), Margin = new Thickness(0, 0, 6, 0) };
        find.SetResourceReference(StyleProperty, "PrimaryButton");
        find.Click += (_, _) => _ = RunSearch();
        var prev = SmallButton("", "Previous (Shift+F3)", () => Next(-1));
        var next = SmallButton("", "Next (F3)", () => Next(1));
        var redactAll = new Button { Content = "Redact all", Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(6, 0, 0, 0), ToolTip = "Mark every result for redaction" };
        redactAll.Click += (_, _) => MarkAllForRedaction();
        btns.Children.Add(find); btns.Children.Add(prev); btns.Children.Add(next); btns.Children.Add(redactAll);
        top.Children.Add(btns);
        top.Children.Add(resultInfo);
        DockPanel.SetDock(top, Dock.Top);
        dock.Children.Add(top);
        resultList.BorderThickness = new Thickness(0);
        resultList.Background = Brushes.Transparent;
        ScrollViewer.SetHorizontalScrollBarVisibility(resultList, ScrollBarVisibility.Disabled);
        resultList.SelectionChanged += (_, _) =>
        {
            if (resultList.SelectedIndex >= 0 && resultList.SelectedIndex != hitIndex) { hitIndex = resultList.SelectedIndex; view.SetSearchHits(hits, hitIndex); }
        };
        dock.Children.Add(resultList);
        return dock;
    }

    string Query => searchBox.Text.Trim() + "\u0001" + matchCase.IsChecked + wholeWord.IsChecked;
    string lastQuery = "";

    public void FocusSearch(string? text = null)
    {
        Show("search");
        if (!string.IsNullOrEmpty(text)) searchBox.Text = text;
    }

    public async Task RunSearch()
    {
        var q = searchBox.Text.Trim();
        lastQuery = Query;
        if (q.Length == 0) { hits = []; resultList.Items.Clear(); view.SetSearchHits(hits, -1); resultInfo.Text = ""; return; }
        resultInfo.Text = "Searching…";
        bool mc = matchCase.IsChecked == true, ww = wholeWord.IsChecked == true;
        hits = await Task.Run(() => Doc.Search(q, mc, ww, false));
        resultList.Items.Clear();
        foreach (var h in hits.Take(2000))
            resultList.Items.Add(new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new Thickness(0, 2, 0, 2), Inlines = { new System.Windows.Documents.Run($"p.{h.Page + 1}  ") { FontWeight = FontWeights.SemiBold }, new System.Windows.Documents.Run(h.Context) } });
        resultInfo.Text = hits.Count == 0 ? (Doc.GetText(view.CurrentPage).Chars.Length == 0 ? "No results. This page may be a scan: Tools ▸ Make scanned pages searchable." : "No results.") : $"{hits.Count} result(s).";
        hitIndex = hits.Count > 0 ? hits.FindIndex(h => h.Page >= view.CurrentPage) : -1;
        if (hitIndex < 0 && hits.Count > 0) hitIndex = 0;
        if (hitIndex >= 0) resultList.SelectedIndex = Math.Min(hitIndex, resultList.Items.Count - 1);
        view.SetSearchHits(hits, hitIndex);
    }

    public void Next(int dir)
    {
        if (hits.Count == 0) { _ = RunSearch(); return; }
        hitIndex = (hitIndex + dir + hits.Count) % hits.Count;
        if (hitIndex < resultList.Items.Count) resultList.SelectedIndex = hitIndex;
        view.SetSearchHits(hits, hitIndex);
        resultInfo.Text = $"{hitIndex + 1} of {hits.Count}";
    }

    public void MarkAllForRedaction()
    {
        if (hits.Count == 0) return;
        foreach (var g in hits.GroupBy(h => h.Page)) view.AddRedactMarks(g.Key, g.SelectMany(h => h.Rects).Select(r => r.Inflate(0.5)).ToList());
        view.Tool = ToolKind.Redact;
    }

    public void ClearSearch() { hits = []; view.SetSearchHits(hits, -1); }

    // ── fonts ───────────────────────────────────────────────────────────────

    FrameworkElement BuildFonts()
    {
        var dock = new DockPanel();
        var h = Header("Fonts in this document");
        DockPanel.SetDock(h, Dock.Top);
        dock.Children.Add(h);
        var note = new TextBlock { Text = "When you edit text, the PDF's own font is reused whenever it can draw the new letters. If not, the font on the right is used.", FontSize = 11.5, Opacity = 0.7, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(12, 0, 12, 8) };
        DockPanel.SetDock(note, Dock.Top);
        dock.Children.Add(note);
        dock.Children.Add(new ScrollViewer { Content = fontList, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        return dock;
    }

    async void RefreshFonts()
    {
        fontList.Children.Clear();
        fontList.Children.Add(new TextBlock { Text = "Reading fonts…", Margin = new Thickness(12), Opacity = 0.6 });
        var doc = Doc;
        var fonts = await Task.Run(() => FontCatalog.DocumentFonts(doc, Enumerable.Range(0, Math.Min(doc.PageCount, 60))));
        fontList.Children.Clear();
        if (fonts.Count == 0) fontList.Children.Add(new TextBlock { Text = "No text on these pages (it may be a scan).", Margin = new Thickness(12), Opacity = 0.6, TextWrapping = TextWrapping.Wrap });
        foreach (var f in fonts)
        {
            var sp = new StackPanel { Margin = new Thickness(12, 4, 12, 8) };
            sp.Children.Add(new TextBlock { Text = PdfDoc.StripSubset(f.PdfName), FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = f.PdfName });
            sp.Children.Add(new TextBlock { Text = $"→ {f.Match.Name}", FontFamily = f.Match.Wpf, FontSize = 14 });
            sp.Children.Add(new TextBlock { Text = f.How, FontSize = 11, Opacity = 0.6 });
            fontList.Children.Add(sp);
        }
    }
}

static class Ext
{
    public static T Also<T>(this T x, Action<T> a) { a(x); return x; }

    /// <summary>Wraps a text box with grey hint text that shows while it is empty.</summary>
    public static Grid WithHint(this TextBox box, string hint)
    {
        var g = new Grid { Margin = box.Margin };
        box.Margin = new Thickness(0);
        var t = new TextBlock { Text = hint, Opacity = 0.5, IsHitTestVisible = false, Margin = new Thickness(11, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        box.TextChanged += (_, _) => t.Visibility = box.Text.Length > 0 ? Visibility.Collapsed : Visibility.Visible;
        g.Children.Add(box); g.Children.Add(t);
        return g;
    }
}
