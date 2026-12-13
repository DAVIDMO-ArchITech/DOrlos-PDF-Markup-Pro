using System.Diagnostics;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using PdfMarkupPro.Services;
using PdfMarkupPro.Views;

namespace PdfMarkupPro;

/// <summary>One open PDF: its view, its side panel and its tab header.</summary>
public sealed class DocumentTab
{
    public required PdfDoc Doc;
    public required DocumentView View;
    public required SidePanel Side;
    public required Grid Root;
    public required Border Header;
    public required TextBlock Title;
    public ColumnDefinition SideColumn = new();
    public List<FontEntry>? DocFonts;
    public string Name => Doc.FilePath != null ? Path.GetFileName(Doc.FilePath) : NewName;
    public string NewName = "Untitled.pdf";
}

public partial class MainWindow : Window
{
    readonly List<DocumentTab> tabs = [];
    DocumentTab? active;
    DocumentView? View => active?.View;

    public MainWindow()
    {
        InitializeComponent();
        var st = Settings.Current;
        Width = Math.Max(MinWidth, st.WindowWidth);
        Height = Math.Max(MinHeight, st.WindowHeight);
        if (st.WindowMaximized) WindowState = WindowState.Maximized;
        SidePanelMenu.IsChecked = st.ShowSidePanel;
        CheckTheme(st.Theme);
        foreach (var z in new[] { "Fit width", "Fit page", "50%", "75%", "100%", "125%", "150%", "200%", "300%", "400%" }) ZoomBox.Items.Add(z);
        BuildToolButtons();
        BuildFeatureChips();
        RefreshRecent();
        UpdateUi();
        PreviewKeyDown += OnKeyDown;
        Closing += OnClosing;
        Loaded += async (_, _) =>
        {
            var args = Environment.GetCommandLineArgs().Skip(1).ToList();
            if (args.Contains("--shots")) return;
            foreach (var a in args.Where(File.Exists)) await OpenPath(a);
        };
        _ = FontCatalog.LoadAsync();
    }

    // ── status ──────────────────────────────────────────────────────────────

    public void Say(string text) => StatusText.Text = text;

    // ── opening ─────────────────────────────────────────────────────────────

    static readonly string[] PictureExt = [".png", ".jpg", ".jpeg", ".bmp", ".gif", ".tif", ".tiff", ".webp"];

    public async Task OpenPath(string path)
    {
        var existing = tabs.FirstOrDefault(t => t.Doc.FilePath != null && string.Equals(Path.GetFullPath(t.Doc.FilePath), Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase));
        if (existing != null) { Activate(existing); return; }
        if (PictureExt.Contains(Path.GetExtension(path).ToLowerInvariant())) { await OpenPicture(path); return; }
        Say($"Opening {Path.GetFileName(path)}…");
        PdfDoc? doc = null;
        string? password = null;
        while (doc == null)
        {
            try
            {
                var pw = password;
                doc = await Task.Run(() => PdfDoc.OpenFile(path, pw));
            }
            catch (PdfPasswordException ex)
            {
                password = Dialogs.Password(this, Path.GetFileName(path), password == null ? "This PDF is locked with a password." : "That password didn't work.");
                if (password == null) { Say("Not opened."); return; }
                _ = ex;
            }
            catch (Exception ex)
            {
                Dialogs.Warn(this, $"{Path.GetFileName(path)} could not be opened.\n\n{ex.Message}");
                Settings.Current.Recent.Remove(path);
                RefreshRecent();
                Say("Ready.");
                return;
            }
        }
        Settings.Current.AddRecent(path);
        Settings.Current.LastFolder = Path.GetDirectoryName(path) ?? "";
        RefreshRecent();
        AddTab(doc);
        Say($"Opened {Path.GetFileName(path)} · {doc.PageCount} page(s){(password != null ? " · password-protected (saving keeps your changes, the copy is saved without the password)" : "")}.");
    }

    async Task OpenPicture(string path)
    {
        var img = Images.FromFile(path);
        if (img == null) { Dialogs.Warn(this, "That picture could not be read."); return; }
        double w = img.Width * 72.0 / 96, h = img.Height * 72.0 / 96;
        double k = Math.Min(1, 1400 / Math.Max(w, h));
        var doc = PdfDoc.CreateBlank(w * k, h * k);
        await Task.Run(() => doc.AddImage(0, new VRect(0, 0, w * k, h * k), img));
        var tab = AddTab(doc);
        tab.NewName = Path.GetFileNameWithoutExtension(path) + ".pdf";
        tab.Title.Text = tab.NewName;
        Say("Picture opened as a new PDF. Save it to keep it.");
    }

    DocumentTab AddTab(PdfDoc doc)
    {
        var view = new DocumentView(doc);
        var side = new SidePanel(view);
        var root = new Grid();
        var tab = new DocumentTab { Doc = doc, View = view, Side = side, Root = root, Header = new Border(), Title = new TextBlock() };
        tab.SideColumn.Width = new GridLength(Settings.Current.ShowSidePanel ? Settings.Current.SidePanelWidth : 0);
        root.ColumnDefinitions.Add(tab.SideColumn);
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        root.ColumnDefinitions.Add(new ColumnDefinition());
        var sideBorder = new Border { Child = side };
        sideBorder.SetResourceReference(Border.BackgroundProperty, "LayerFillColorDefaultBrush");
        root.Children.Add(sideBorder);
        var splitter = new GridSplitter { Width = 4, HorizontalAlignment = HorizontalAlignment.Stretch, Background = Brushes.Transparent, ResizeBehavior = GridResizeBehavior.PreviousAndNext };
        splitter.DragCompleted += (_, _) => { if (tab.SideColumn.ActualWidth > 40) Settings.Current.SidePanelWidth = tab.SideColumn.ActualWidth; };
        Grid.SetColumn(splitter, 1);
        root.Children.Add(splitter);
        Grid.SetColumn(view, 2);
        root.Children.Add(view);

        view.Message += t => { if (active?.View == view) Say(t); };
        view.ZoomChanged += () => { if (active?.View == view) UpdateZoomBox(); };
        view.PageChanged += () => { if (active?.View == view) UpdatePageBox(); };
        view.SelectionChanged += () => { if (active?.View == view) { UpdatePropBar(); UpdateUi(); } };
        view.ToolChanged += () => { if (active?.View == view) { SyncToolButtons(); UpdatePropBar(); } };
        view.DocumentChanged += () => { if (active?.View == view) UpdateUi(); UpdateTabHeader(tab); };

        BuildTabHeader(tab);
        tabs.Add(tab);
        Activate(tab);
        if (active?.View is { } prev && prev != view) view.Tool = prev.Tool;
        _ = LoadDocFonts(tab);
        return tab;
    }

    async Task LoadDocFonts(DocumentTab tab)
    {
        try
        {
            await FontCatalog.LoadAsync();
            var doc = tab.Doc;
            var fonts = await Task.Run(() => FontCatalog.DocumentFonts(doc, Enumerable.Range(0, Math.Min(doc.PageCount, 30))));
            tab.DocFonts = fonts.Select(f => new FontEntry
            {
                Key = "doc:" + f.PdfName, Name = PdfDoc.StripSubset(f.PdfName), Group = FontCatalog.GDoc, Wpf = f.Match.Wpf,
                Note = $"Edits reuse it when they can, otherwise {f.Match.Name} ({f.How})",
            }).GroupBy(e => e.Name).Select(g => g.First()).ToList();
            docFontMatch[tab] = fonts.ToDictionary(f => "doc:" + f.PdfName, f => f.Match);
            if (tab == active) UpdatePropBar();
        }
        catch { }
    }

    readonly Dictionary<DocumentTab, Dictionary<string, FontEntry>> docFontMatch = [];

    void BuildTabHeader(DocumentTab tab)
    {
        var close = new Button { Content = new TextBlock { Text = "", FontFamily = (FontFamily)FindResource("IconFont"), FontSize = 10 }, Padding = new Thickness(5), Margin = new Thickness(6, 0, 0, 0), ToolTip = "Close (Ctrl+W)" };
        close.SetResourceReference(StyleProperty, "SubtleButton");
        close.Click += async (_, _) => await CloseTab(tab);
        var sp = new StackPanel { Orientation = Orientation.Horizontal };
        sp.Children.Add(new TextBlock { Text = "", FontFamily = (FontFamily)FindResource("IconFont"), FontSize = 13, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0), Opacity = 0.7 });
        tab.Title.VerticalAlignment = VerticalAlignment.Center;
        tab.Title.MaxWidth = 260;
        tab.Title.TextTrimming = TextTrimming.CharacterEllipsis;
        sp.Children.Add(tab.Title);
        sp.Children.Add(close);
        tab.Header.Child = sp;
        tab.Header.Padding = new Thickness(12, 5, 6, 5);
        tab.Header.Margin = new Thickness(0, 0, 4, 0);
        tab.Header.CornerRadius = new CornerRadius(6, 6, 0, 0);
        tab.Header.Cursor = Cursors.Hand;
        tab.Header.MouseLeftButtonUp += (_, _) => Activate(tab);
        tab.Header.MouseDown += async (_, e) => { if (e.ChangedButton == MouseButton.Middle) await CloseTab(tab); };
        TabStrip.Children.Add(tab.Header);
        UpdateTabHeader(tab);
    }

    void UpdateTabHeader(DocumentTab tab)
    {
        tab.Title.Text = (tab.Doc.Dirty ? "● " : "") + tab.Name;
        tab.Header.ToolTip = tab.Doc.FilePath ?? "Not saved yet";
        if (tab == active) tab.Header.SetResourceReference(Border.BackgroundProperty, "SubtleFillColorSecondaryBrush");
        else tab.Header.Background = Brushes.Transparent;
        tab.Title.FontWeight = tab == active ? FontWeights.SemiBold : FontWeights.Normal;
        Title = active != null ? $"{(active.Doc.Dirty ? "● " : "")}{active.Name} - D.Orlo's PDF Markup Pro" : "D.Orlo's PDF Markup Pro";
    }

    void Activate(DocumentTab tab)
    {
        var tool = active?.View.Tool ?? ToolKind.Select;
        active = tab;
        DocHost.Content = tab.Root;
        Welcome.Visibility = Visibility.Collapsed;
        TabStripHost.Visibility = Visibility.Visible;
        foreach (var t in tabs) UpdateTabHeader(t);
        if (tab.View.Tool != tool && tool is not (ToolKind.Picture or ToolKind.Signature)) tab.View.Tool = tool;
        SyncToolButtons();
        UpdateZoomBox();
        UpdatePageBox();
        UpdatePropBar();
        UpdateUi();
        Dispatcher.InvokeAsync(() => tab.View.Focus(), System.Windows.Threading.DispatcherPriority.Input);
    }

    async Task<bool> CloseTab(DocumentTab tab)
    {
        if (tab.View.Editor != null) await tab.View.CommitEditor();
        if (tab.Doc.Dirty)
        {
            Activate(tab);
            var ans = Dialogs.AskSave(this, tab.Name);
            if (ans == null) return false;
            if (ans == true && !await Save(tab)) return false;
        }
        int i = tabs.IndexOf(tab);
        tabs.Remove(tab);
        TabStrip.Children.Remove(tab.Header);
        docFontMatch.Remove(tab);
        tab.Doc.Dispose();
        if (active == tab)
        {
            active = null;
            DocHost.Content = null;
            if (tabs.Count > 0) Activate(tabs[Math.Min(i, tabs.Count - 1)]);
            else
            {
                Welcome.Visibility = Visibility.Visible;
                TabStripHost.Visibility = Visibility.Collapsed;
                RefreshRecent();
                UpdatePropBar();
                UpdateUi();
                Title = "D.Orlo's PDF Markup Pro";
            }
        }
        return true;
    }

    // ── saving ──────────────────────────────────────────────────────────────

    async Task<bool> Save(DocumentTab tab, bool saveAs = false)
    {
        if (tab.View.Editor != null) await tab.View.CommitEditor();
        if (tab.View.RedactMarkCount > 0 && !Dialogs.Confirm(this, "Redactions not applied",
                $"{tab.View.RedactMarkCount} area(s) are marked for redaction but not applied yet, so that content is still in the file.\n\nSave anyway?", "Save anyway"))
            return false;
        var path = tab.Doc.FilePath;
        if (saveAs || path == null)
        {
            var dlg = new SaveFileDialog
            {
                Filter = "PDF files|*.pdf", FileName = tab.Name, AddExtension = true, DefaultExt = ".pdf",
                InitialDirectory = path != null ? Path.GetDirectoryName(path) : Settings.Current.LastFolder,
            };
            if (dlg.ShowDialog(this) != true) return false;
            path = dlg.FileName;
        }
        try
        {
            Say("Saving…");
            var p = path!;
            await Task.Run(() => tab.Doc.SaveAs(p));
            Settings.Current.AddRecent(p);
            UpdateTabHeader(tab);
            UpdateUi();
            Say($"Saved {Path.GetFileName(p)}.");
            return true;
        }
        catch (Exception ex)
        {
            Dialogs.Warn(this, $"The file could not be saved. If it is open in another program, close it there or use Save as.\n\n{ex.Message}");
            Say("Not saved.");
            return false;
        }
    }

    async void Save_Click(object s, RoutedEventArgs e) { if (active != null) await Save(active); }
    async void SaveAs_Click(object s, RoutedEventArgs e) { if (active != null) await Save(active, true); }

    async void SaveFlat_Click(object s, RoutedEventArgs e)
    {
        if (active is not { } tab) return;
        if (tab.View.Editor != null) await tab.View.CommitEditor();
        var dlg = new SaveFileDialog { Filter = "PDF files|*.pdf", FileName = Path.GetFileNameWithoutExtension(tab.Name) + " (flattened).pdf" };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            var bytes = tab.Doc.SaveToBytes();
            await Task.Run(() =>
            {
                using var copy = PdfDoc.Open(bytes, tab.Doc.Password);
                copy.Flatten(Enumerable.Range(0, copy.PageCount).ToList());
                copy.SaveAs(dlg.FileName);
            });
            Say($"Saved a flattened copy: {Path.GetFileName(dlg.FileName)}. Your open file is unchanged.");
        }
        catch (Exception ex) { Dialogs.Warn(this, "The copy could not be saved: " + ex.Message); }
    }

    async void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (closingForReal) return;
        var dirty = tabs.Where(t => t.Doc.Dirty).ToList();
        if (dirty.Count > 0)
        {
            e.Cancel = true;
            foreach (var t in dirty) if (!await CloseTab(t)) return;
            closingForReal = true;
            SaveWindowSettings();
            Close();
            return;
        }
        SaveWindowSettings();
    }

    bool closingForReal;

    void SaveWindowSettings()
    {
        var st = Settings.Current;
        st.WindowMaximized = WindowState == WindowState.Maximized;
        if (WindowState == WindowState.Normal) { st.WindowWidth = Width; st.WindowHeight = Height; }
        st.Save();
    }

    // ── file menu ───────────────────────────────────────────────────────────

    async void Open_Click(object s, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Filter = "PDF files|*.pdf|Pictures|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.tif;*.tiff;*.webp|All files|*.*", Multiselect = true,
            InitialDirectory = Directory.Exists(Settings.Current.LastFolder) ? Settings.Current.LastFolder : "",
        };
        if (dlg.ShowDialog(this) != true) return;
        foreach (var f in dlg.FileNames) await OpenPath(f);
    }

    void DropZone_Click(object s, MouseButtonEventArgs e) => Open_Click(s, e);

    void New_Click(object s, RoutedEventArgs e)
    {
        var tab = AddTab(PdfDoc.CreateBlank());
        tab.NewName = $"Untitled {tabs.Count(t => t.Doc.FilePath == null)}.pdf";
        UpdateTabHeader(tab);
        Say("New blank page (US Letter). Add pages from the Pages panel.");
    }

    void FileMenu_Opened(object s, RoutedEventArgs e) => RefreshRecent();

    void RefreshRecent()
    {
        RecentMenu.Items.Clear();
        RecentList.Children.Clear();
        var recent = Settings.Current.Recent.Where(File.Exists).Take(12).ToList();
        foreach (var p in recent)
        {
            var mi = new MenuItem { Header = Path.GetFileName(p).Replace("_", "__"), ToolTip = p };
            mi.Click += async (_, _) => await OpenPath(p);
            RecentMenu.Items.Add(mi);

            var b = new Button { HorizontalContentAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 2), ToolTip = p };
            b.SetResourceReference(StyleProperty, "SubtleButton");
            b.HorizontalAlignment = HorizontalAlignment.Stretch;
            var sp = new StackPanel { Orientation = Orientation.Horizontal };
            sp.Children.Add(new TextBlock { Text = "", FontFamily = (FontFamily)FindResource("IconFont"), FontSize = 15, Foreground = (Brush)FindResource("BrandBrush"), Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center });
            var names = new StackPanel();
            names.Children.Add(new TextBlock { Text = Path.GetFileName(p), FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 300 });
            names.Children.Add(new TextBlock { Text = Path.GetDirectoryName(p), FontSize = 11, Opacity = 0.6, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 300 });
            sp.Children.Add(names);
            b.Content = sp;
            b.Click += async (_, _) => await OpenPath(p);
            RecentList.Children.Add(b);
        }
        RecentMenu.IsEnabled = recent.Count > 0;
        NoRecent.Visibility = recent.Count > 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    void BuildFeatureChips()
    {
        string[] features =
        [
            "Edit text in the PDF's own font", "White-out", "True redaction", "Find & redact personal details", "Highlight, underline, strike-out",
            "Pen & highlighter", "Shapes, arrows & clouds", "Notes & comments list", "Stamps", "Signatures", "Pictures", "Thousands of icons",
            "100+ fonts to match", "Reorder, rotate, insert & delete pages", "Search", "OCR for scans", "Print", "Unlimited undo",
        ];
        foreach (var f in features)
            FeatureChips.Children.Add(new Border { Child = new TextBlock { Text = f, FontSize = 12 } }.Also(b => b.SetResourceReference(StyleProperty, "Chip")));
    }

    void Print_Click(object s, RoutedEventArgs e)
    {
        if (active is not { } tab) return;
        PdfPaginator.Print(this, tab.Doc, tab.View.CurrentPage, tab.Name);
    }

    void ShowInFolder_Click(object s, RoutedEventArgs e)
    {
        if (active?.Doc.FilePath is { } p && File.Exists(p)) Process.Start("explorer.exe", $"/select,\"{p}\"");
    }

    void Info_Click(object s, RoutedEventArgs e)
    {
        if (active is not { } tab) return;
        var d = tab.Doc;
        string Line(string k, string v) => v.Length > 0 ? $"{k}: {v}\n" : "";
        var size = d.FilePath != null && File.Exists(d.FilePath) ? $"{new FileInfo(d.FilePath).Length / 1024.0 / 1024.0:0.##} MB" : "";
        var g = d.Geom(tab.View.CurrentPage);
        Dialogs.Info(this, "Document info",
            Line("File", d.FilePath ?? tab.Name) + Line("Pages", d.PageCount.ToString()) + Line("Page size", $"{g.Width / 72:0.##} × {g.Height / 72:0.##} in ({g.Width * 25.4 / 72:0} × {g.Height * 25.4 / 72:0} mm)") +
            Line("Title", d.Meta("Title")) + Line("Author", d.Meta("Author")) + Line("Made with", d.Meta("Creator")) + Line("PDF producer", d.Meta("Producer")) +
            Line("File size", size) + Line("Password protected", d.Password != null ? "yes" : ""));
    }

    async void CloseTab_Click(object s, RoutedEventArgs e) { if (active != null) await CloseTab(active); }
    void Exit_Click(object s, RoutedEventArgs e) => Close();

    // ── edit menu ───────────────────────────────────────────────────────────

    async void Undo_Click(object s, RoutedEventArgs e)
    {
        if (View is not { } v) return;
        if (v.Editor != null) { v.CloseEditor(); return; }
        var label = v.Doc.UndoLabel;
        if (label == null) return;
        v.ClearSelection();
        if (await v.RunEdit(() => v.Doc.Undo())) Say("Undid: " + label);
    }

    async void Redo_Click(object s, RoutedEventArgs e)
    {
        if (View is not { } v) return;
        var label = v.Doc.RedoLabel;
        if (label == null) return;
        v.ClearSelection();
        if (await v.RunEdit(() => v.Doc.Redo())) Say("Redid: " + label);
    }

    void Copy_Click(object s, RoutedEventArgs e) => View?.CopySelection();
    async void Paste_Click(object s, RoutedEventArgs e) { if (View is { } v) await v.Paste(); }
    async void Delete_Click(object s, RoutedEventArgs e) { if (View is { } v) await v.DeleteSelection(); }
    void SelectAll_Click(object s, RoutedEventArgs e) => View?.SelectAllText();

    void Find_Click(object s, RoutedEventArgs e)
    {
        if (active is not { } tab) return;
        ShowSidePanel(true);
        tab.Side.FocusSearch(tab.View.HasTextSelection ? tab.View.SelectedText.Trim() : null);
    }

    void FindRedact_Click(object s, RoutedEventArgs e)
    {
        if (active is not { } tab) return;
        var hits = Dialogs.FindForRedaction(this, tab.Doc);
        if (hits == null) return;
        if (hits.Count == 0) { Say("Nothing like that was found. Scanned pages need OCR first (Tools menu)."); return; }
        foreach (var g in hits.GroupBy(h => h.Page)) tab.View.AddRedactMarks(g.Key, g.SelectMany(h => h.Rects).Select(r => r.Inflate(0.5)).ToList());
        tab.View.Tool = ToolKind.Redact;
        tab.View.GoToPage(hits[0].Page);
        Say($"Marked {hits.Count} place(s). Check them, then press Apply redactions.");
    }

    void Settings_Click(object s, RoutedEventArgs e)
    {
        if (!Dialogs.EditSettings(this)) return;
        App.ApplyTheme(Settings.Current.Theme);
        CheckTheme(Settings.Current.Theme);
        UpdatePropBar();
    }

    // ── view menu ───────────────────────────────────────────────────────────

    void ZoomIn_Click(object s, RoutedEventArgs e) => View?.ZoomBy(1.25);
    void ZoomOut_Click(object s, RoutedEventArgs e) => View?.ZoomBy(1 / 1.25);
    void FitWidth_Click(object s, RoutedEventArgs e) { if (View is { } v) { v.SetZoom(v.Zoom, null, "width"); v.FitZoom(); } }
    void FitPage_Click(object s, RoutedEventArgs e) { if (View is { } v) { v.SetZoom(v.Zoom, null, "page"); v.FitZoom(); } }
    void Actual_Click(object s, RoutedEventArgs e) => View?.SetZoom(1);

    bool zoomBoxUpdating;

    void UpdateZoomBox()
    {
        if (View is not { } v) return;
        zoomBoxUpdating = true;
        ZoomBox.Text = $"{Math.Round(v.Zoom * 100)}%";
        zoomBoxUpdating = false;
    }

    void ZoomBox_SelectionChanged(object s, SelectionChangedEventArgs e)
    {
        if (zoomBoxUpdating || View is not { } v || ZoomBox.SelectedItem is not string z) return;
        if (z == "Fit width") FitWidth_Click(s, e);
        else if (z == "Fit page") FitPage_Click(s, e);
        else if (double.TryParse(z.TrimEnd('%'), out var p)) v.SetZoom(p / 100);
        Dispatcher.InvokeAsync(() => { ZoomBox.SelectedIndex = -1; UpdateZoomBox(); v.Focus(); });
    }

    void ZoomBox_KeyDown(object s, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || View is not { } v) return;
        if (double.TryParse(ZoomBox.Text.Trim().TrimEnd('%'), out var p) && p > 0) v.SetZoom(p / 100);
        UpdateZoomBox();
        v.Focus();
        e.Handled = true;
    }

    void UpdatePageBox()
    {
        if (View is not { } v) { PageNav.Visibility = Visibility.Collapsed; return; }
        PageNav.Visibility = Visibility.Visible;
        if (!PageBox.IsKeyboardFocused) PageBox.Text = (v.CurrentPage + 1).ToString();
        PageCountText.Text = $"of {v.PageCount}";
    }

    void PageBox_KeyDown(object s, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || View is not { } v) return;
        if (int.TryParse(PageBox.Text, out var p)) v.GoToPage(p - 1);
        v.Focus();
        UpdatePageBox();
        e.Handled = true;
    }

    void PageBox_Focus(object s, KeyboardFocusChangedEventArgs e) => Dispatcher.InvokeAsync(PageBox.SelectAll);
    void PrevPage_Click(object s, RoutedEventArgs e) { if (View is { } v) v.GoToPage(v.CurrentPage - 1); }
    void NextPage_Click(object s, RoutedEventArgs e) { if (View is { } v) v.GoToPage(v.CurrentPage + 1); }

    void GoTo_Click(object s, RoutedEventArgs e)
    {
        if (View is not { } v) return;
        var t = Dialogs.Input(this, "Go to page", $"Page number (1 to {v.PageCount}):", (v.CurrentPage + 1).ToString());
        if (int.TryParse(t, out var p)) v.GoToPage(p - 1);
    }

    void SidePanel_Click(object s, RoutedEventArgs e) => ShowSidePanel(SidePanelMenu.IsChecked);

    void ShowSidePanel(bool show)
    {
        Settings.Current.ShowSidePanel = show;
        SidePanelMenu.IsChecked = show;
        foreach (var t in tabs) t.SideColumn.Width = new GridLength(show ? Math.Max(160, Settings.Current.SidePanelWidth) : 0);
    }

    void Theme_Click(object s, RoutedEventArgs e)
    {
        var theme = (string)((MenuItem)s).Tag;
        Settings.Current.Theme = theme;
        App.ApplyTheme(theme);
        CheckTheme(theme);
        Settings.Current.Save();
    }

    void CheckTheme(string theme)
    {
        ThemeSystem.IsChecked = theme == "System";
        ThemeLight.IsChecked = theme == "Light";
        ThemeDark.IsChecked = theme == "Dark";
    }

    // ── tools menu ──────────────────────────────────────────────────────────

    async void ApplyRedactions_Click(object s, RoutedEventArgs e) { if (View is { } v) await v.ApplyRedactions(); }

    async void Flatten_Click(object s, RoutedEventArgs e)
    {
        if (View is not { } v) return;
        if (!Dialogs.Confirm(this, "Flatten markups", "Turn every markup (highlights, notes, drawings, stamps, signatures) into part of the pages? They can't be moved or deleted afterwards, by you or anyone else. Ctrl+Z undoes it until you close the file.", "Flatten")) return;
        if (await v.RunEdit(() => v.Doc.Flatten(Enumerable.Range(0, v.Doc.PageCount).ToList()))) Say("Markups are now part of the pages.");
    }

    async void Ocr_Click(object s, RoutedEventArgs e)
    {
        if (View is not { } v) return;
        var lang = Ocr.LanguageName;
        if (lang == null) { Dialogs.Warn(this, "Windows has no text recognition language installed. Add a language in Windows Settings ▸ Time & language ▸ Language & region, then try again."); return; }
        var empty = Enumerable.Range(0, v.Doc.PageCount).Where(p => v.Doc.GetText(p).Chars.Count(c => !char.IsWhiteSpace(c.C)) < 5).ToList();
        if (empty.Count == 0) { Dialogs.Info(this, "Make searchable", "Every page already has text you can search and copy."); return; }
        if (!Dialogs.Confirm(this, "Make scanned pages searchable", $"{empty.Count} page(s) look like scans with no text. Read them with Windows text recognition ({lang})?\n\nInvisible text is placed over the words so you can search, select and copy. The pages look the same. Everything runs on this PC.", "Read pages")) return;
        int done = 0, words = 0;
        foreach (var p in empty)
        {
            Say($"Reading page {p + 1} ({done + 1} of {empty.Count})…");
            try
            {
                var found = await Ocr.ReadPage(v.Doc, p);
                if (found.Count > 0)
                {
                    var font = Ocr.FontFor(found.Select(f => f.Text));
                    if (!await v.RunEdit(() => v.Doc.AddInvisibleText(p, found, font))) break;
                    words += found.Count;
                }
            }
            catch (Exception ex) { Dialogs.Warn(this, $"Page {p + 1} could not be read: {ex.Message}"); break; }
            done++;
        }
        Say($"Done: {words} words found on {done} page(s). Search now works on them.");
    }

    void SavePreset_Click(object s, RoutedEventArgs e)
    {
        if (View is not { } v) return;
        var name = Dialogs.Input(this, "Save tool preset", "Name for this tool and its color, size and style:", $"{ToolTitle(v.Tool)} ({ColorName(v.ToolStyle.Color)})");
        if (string.IsNullOrWhiteSpace(name)) return;
        Settings.Current.Presets.RemoveAll(p => p.Name == name);
        Settings.Current.Presets.Add(new ToolPreset { Name = name.Trim(), Tool = v.Tool.ToString(), Style = v.ToolStyle.Clone(), Stamp = v.StampText });
        Settings.Current.Save();
        RefreshPresets();
        Say($"Saved \"{name}\" in Tools ▸ My tools.");
    }

    void RefreshPresets()
    {
        PresetMenu.Items.Clear();
        foreach (var p in Settings.Current.Presets)
        {
            var mi = new MenuItem { Header = p.Name.Replace("_", "__") };
            mi.Click += (_, _) => UsePreset(p);
            var del = new MenuItem { Header = "Remove" };
            del.Click += (_, _) => { Settings.Current.Presets.Remove(p); Settings.Current.Save(); RefreshPresets(); };
            mi.ContextMenu = new ContextMenu { Items = { del } };
            PresetMenu.Items.Add(mi);
        }
        PresetMenu.IsEnabled = PresetMenu.Items.Count > 0;
    }

    void UsePreset(ToolPreset p)
    {
        if (View is not { } v || !Enum.TryParse<ToolKind>(p.Tool, out var t)) return;
        Settings.Current.Styles[DocumentView.StyleName(t)] = p.Style.Clone();
        if (p.Stamp.Length > 0) v.StampText = p.Stamp;
        v.Tool = t;
        UpdatePropBar();
    }

    // ── pages menu ──────────────────────────────────────────────────────────

    async void RotateRight_Click(object s, RoutedEventArgs e) { if (View is { } v) { int p = v.CurrentPage; await v.RunEdit(() => v.Doc.RotatePages([p], 1)); } }
    async void RotateLeft_Click(object s, RoutedEventArgs e) { if (View is { } v) { int p = v.CurrentPage; await v.RunEdit(() => v.Doc.RotatePages([p], -1)); } }

    async void InsertBlank_Click(object s, RoutedEventArgs e)
    {
        if (View is not { } v) return;
        int p = v.CurrentPage;
        var g = v.Doc.Geom(p);
        await v.RunEdit(() => v.Doc.InsertBlankPage(p + 1, g.Rotation % 2 == 0 ? g.Width : g.Height, g.Rotation % 2 == 0 ? g.Height : g.Width));
        v.GoToPage(p + 1);
    }

    void InsertPdf_Click(object s, RoutedEventArgs e) { if (active is { } t) { ShowSidePanel(true); t.Side.Show("pages"); _ = InsertPdfInto(t); } }

    async Task InsertPdfInto(DocumentTab t)
    {
        var dlg = new OpenFileDialog { Filter = "PDF files|*.pdf" };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            using var other = PdfDoc.OpenFile(dlg.FileName);
            int at = t.View.CurrentPage + 1;
            await t.View.RunEdit(() => t.Doc.InsertPagesFrom(other, at));
            t.View.GoToPage(at);
        }
        catch (PdfPasswordException) { Dialogs.Warn(this, "That PDF is locked. Open it in a tab first, then drag its pages."); }
        catch (Exception ex) { Dialogs.Warn(this, "Those pages could not be added: " + ex.Message); }
    }

    async void DeletePage_Click(object s, RoutedEventArgs e)
    {
        if (View is not { } v) return;
        if (v.PageCount <= 1) { Dialogs.Warn(this, "A PDF needs at least one page."); return; }
        int p = v.CurrentPage;
        if (Dialogs.Confirm(this, "Delete page", $"Delete page {p + 1}? Ctrl+Z brings it back.", "Delete")) await v.RunEdit(() => v.Doc.DeletePages([p]));
    }

    void Extract_Click(object s, RoutedEventArgs e)
    {
        if (active is not { } t) return;
        var text = Dialogs.Input(this, "Save pages as a new PDF", "Pages to save (for example 1-3, 7):", $"{t.View.CurrentPage + 1}");
        if (text == null) return;
        var pages = ParsePages(text, t.Doc.PageCount);
        if (pages.Count == 0) { Dialogs.Warn(this, "No valid page numbers."); return; }
        var dlg = new SaveFileDialog { Filter = "PDF files|*.pdf", FileName = Path.GetFileNameWithoutExtension(t.Name) + $" - pages {text.Replace(" ", "")}.pdf" };
        if (dlg.ShowDialog(this) != true) return;
        try { File.WriteAllBytes(dlg.FileName, t.Doc.ExtractPages(pages)); Say($"Saved {pages.Count} page(s)."); }
        catch (Exception ex) { Dialogs.Warn(this, "Could not save: " + ex.Message); }
    }

    public static List<int> ParsePages(string text, int count)
    {
        var list = new List<int>();
        foreach (var part in text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var ab = part.Split('-', StringSplitOptions.TrimEntries);
            if (ab.Length == 1 && int.TryParse(ab[0], out var one)) list.Add(one - 1);
            else if (ab.Length == 2 && int.TryParse(ab[0], out var a) && int.TryParse(ab[1].Length == 0 ? count.ToString() : ab[1], out var b))
                for (int i = Math.Min(a, b); i <= Math.Max(a, b); i++) list.Add(i - 1);
        }
        return list.Where(p => p >= 0 && p < count).Distinct().ToList();
    }

    // ── help ────────────────────────────────────────────────────────────────

    void Shortcuts_Click(object s, RoutedEventArgs e) => Dialogs.ShowShortcuts(this);

    void Link_Click(object s, RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo((string)((MenuItem)s).Tag) { UseShellExecute = true }); } catch { }
    }

    void Licenses_Click(object s, RoutedEventArgs e)
    {
        try
        {
            using var res = typeof(App).Assembly.GetManifestResourceStream("licenses.txt")!;
            var path = Path.Combine(Path.GetTempPath(), "DOrlos-PDF-Markup-Pro-licenses.txt");
            using (var f = File.Create(path)) res.CopyTo(f);
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception ex) { Dialogs.Warn(this, "Could not show the licenses: " + ex.Message); }
    }

    void About_Click(object s, RoutedEventArgs e)
    {
        var v = typeof(App).Assembly.GetName().Version;
        Dialogs.Info(this, "About", $"D.Orlo's PDF Markup Pro {v?.ToString(3)}\n\nA free, private PDF editor: edit text, white-out, redact, mark up, sign and organize pages. No account, no upload, no watermark.\n\nPDF engine: PDFium (BSD-3-Clause / Apache-2.0). Bundled fonts and icon sets are free to use; see Help > Third-party licenses for every license.\n\nMIT License · © 2026 D.Orlo");
    }

    // ── drag & drop ─────────────────────────────────────────────────────────

    void Window_DragOver(object s, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    async void Window_Drop(object s, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] files) return;
        foreach (var f in files.Where(File.Exists)) await OpenPath(f);
    }

    // ── keyboard ────────────────────────────────────────────────────────────

    static readonly Dictionary<Key, ToolKind> ToolKeys = new()
    {
        [Key.V] = ToolKind.Select, [Key.H] = ToolKind.Hand, [Key.E] = ToolKind.Edit, [Key.T] = ToolKind.AddText, [Key.W] = ToolKind.Whiteout,
        [Key.X] = ToolKind.Redact, [Key.Y] = ToolKind.Highlight, [Key.U] = ToolKind.Underline, [Key.K] = ToolKind.StrikeOut, [Key.P] = ToolKind.Pen,
        [Key.M] = ToolKind.Highlighter, [Key.R] = ToolKind.Rect, [Key.O] = ToolKind.Ellipse, [Key.L] = ToolKind.Line, [Key.A] = ToolKind.Arrow,
        [Key.C] = ToolKind.Cloud, [Key.N] = ToolKind.Note, [Key.B] = ToolKind.TextBox, [Key.S] = ToolKind.Stamp, [Key.G] = ToolKind.Signature,
        [Key.I] = ToolKind.Picture, [Key.Q] = ToolKind.Icon,
    };

    async void OnKeyDown(object sender, KeyEventArgs e)
    {
        var mods = Keyboard.Modifiers;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        bool typing = Keyboard.FocusedElement is TextBox or PasswordBox || (Keyboard.FocusedElement is ComboBox { IsEditable: true });
        if (mods == ModifierKeys.Control)
        {
            switch (key)
            {
                case Key.O: Open_Click(this, e); e.Handled = true; return;
                case Key.N: New_Click(this, e); e.Handled = true; return;
                case Key.S: Save_Click(this, e); e.Handled = true; return;
                case Key.P: Print_Click(this, e); e.Handled = true; return;
                case Key.W: CloseTab_Click(this, e); e.Handled = true; return;
                case Key.F: Find_Click(this, e); e.Handled = true; return;
                case Key.G: GoTo_Click(this, e); e.Handled = true; return;
                case Key.Tab when tabs.Count > 1 && active != null: Activate(tabs[(tabs.IndexOf(active) + 1) % tabs.Count]); e.Handled = true; return;
                case Key.OemPlus or Key.Add: ZoomIn_Click(this, e); e.Handled = true; return;
                case Key.OemMinus or Key.Subtract: ZoomOut_Click(this, e); e.Handled = true; return;
                case Key.D0 or Key.NumPad0: FitPage_Click(this, e); e.Handled = true; return;
                case Key.D1 or Key.NumPad1: Actual_Click(this, e); e.Handled = true; return;
                case Key.D2 or Key.NumPad2: FitWidth_Click(this, e); e.Handled = true; return;
            }
            if (!typing)
            {
                switch (key)
                {
                    case Key.Z: Undo_Click(this, e); e.Handled = true; return;
                    case Key.Y: Redo_Click(this, e); e.Handled = true; return;
                    case Key.C: Copy_Click(this, e); e.Handled = true; return;
                    case Key.V: Paste_Click(this, e); e.Handled = true; return;
                    case Key.A: SelectAll_Click(this, e); e.Handled = true; return;
                }
            }
        }
        if (mods == (ModifierKeys.Control | ModifierKeys.Shift))
        {
            if (key == Key.S) { SaveAs_Click(this, e); e.Handled = true; return; }
            if (key == Key.Z && !typing) { Redo_Click(this, e); e.Handled = true; return; }
            if (key == Key.Tab && tabs.Count > 1 && active != null) { Activate(tabs[(tabs.IndexOf(active) - 1 + tabs.Count) % tabs.Count]); e.Handled = true; return; }
        }
        if (key == Key.F1) { Shortcuts_Click(this, e); e.Handled = true; return; }
        if (key == Key.F4) { ShowSidePanel(!Settings.Current.ShowSidePanel); e.Handled = true; return; }
        if (key == Key.F3 && active != null) { active.Side.Next(mods == ModifierKeys.Shift ? -1 : 1); e.Handled = true; return; }
        if (typing || mods != ModifierKeys.None || View is not { } v) return;
        if (ToolKeys.TryGetValue(key, out var tool)) { v.Tool = tool; e.Handled = true; }
        await Task.CompletedTask;
    }

    // ── shared ──────────────────────────────────────────────────────────────

    void UpdateUi()
    {
        bool has = active != null;
        foreach (var c in new FrameworkElement[] { SaveButton, PrintButton, SaveMenu, SaveAsMenu, SaveFlatMenu, PrintMenu, InfoMenu, ToolsMenu, PagesMenu, ToolButtons })
            c.IsEnabled = has;
        ShowFolderMenu.IsEnabled = active?.Doc.FilePath != null;
        UndoButton.IsEnabled = UndoMenu.IsEnabled = active?.Doc.CanUndo == true;
        RedoButton.IsEnabled = RedoMenu.IsEnabled = active?.Doc.CanRedo == true;
        UndoButton.ToolTip = active?.Doc.UndoLabel is { } u ? $"Undo {u.ToLowerInvariant()} (Ctrl+Z)" : "Undo (Ctrl+Z)";
        RedoButton.ToolTip = active?.Doc.RedoLabel is { } r ? $"Redo {r.ToLowerInvariant()} (Ctrl+Y)" : "Redo (Ctrl+Y)";
        UndoMenu.Header = active?.Doc.UndoLabel is { } u2 ? $"_Undo {u2.ToLowerInvariant()}" : "_Undo";
        RedoMenu.Header = active?.Doc.RedoLabel is { } r2 ? $"_Redo {r2.ToLowerInvariant()}" : "_Redo";
        PageNav.Visibility = has ? Visibility.Visible : Visibility.Collapsed;
        if (has) UpdatePageBox();
        RefreshPresets();
    }
}
