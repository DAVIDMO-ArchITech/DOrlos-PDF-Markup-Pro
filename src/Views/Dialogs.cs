using System.Text.RegularExpressions;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using PdfMarkupPro.Services;

namespace PdfMarkupPro.Views;

/// <summary>Small dialogs built in code so they pick up the Fluent theme without extra XAML files.</summary>
public static class Dialogs
{
    public static Window MakeWindow(Window? owner, string title, double width, bool resizable = false)
    {
        var w = new Window
        {
            Title = title, Width = width, SizeToContent = resizable ? SizeToContent.Manual : SizeToContent.Height,
            ResizeMode = resizable ? ResizeMode.CanResize : ResizeMode.NoResize,
            WindowStartupLocation = owner != null ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen,
            ShowInTaskbar = false, Owner = owner, FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"), FontSize = 13,
        };
        w.SetResourceReference(Control.BackgroundProperty, "ApplicationBackgroundBrush");
        w.SetResourceReference(Control.ForegroundProperty, "TextFillColorPrimaryBrush");
        return w;
    }

    public static Button Primary(string text, bool isDefault = true)
    {
        var b = new Button { Content = text, IsDefault = isDefault, MinWidth = 96, Margin = new Thickness(8, 0, 0, 0) };
        b.SetResourceReference(FrameworkElement.StyleProperty, "PrimaryButton");
        return b;
    }

    public static Button Secondary(string text, bool isCancel = false) => new() { Content = text, IsCancel = isCancel, MinWidth = 96, Margin = new Thickness(8, 0, 0, 0), Padding = new Thickness(14, 6, 14, 6) };

    public static TextBlock Text(string text, double size = 13, bool bold = false, double top = 0) => new()
    {
        Text = text, FontSize = size, TextWrapping = TextWrapping.Wrap, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal, Margin = new Thickness(0, top, 0, 0),
    };

    static StackPanel Buttons(params Button[] buttons)
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 20, 0, 0) };
        foreach (var b in buttons) p.Children.Add(b);
        return p;
    }

    // ── messages ────────────────────────────────────────────────────────────

    public static void Warn(Window? owner, string message) => Info(owner, App.AppName, message);

    public static void Info(Window? owner, string title, string message)
    {
        var w = MakeWindow(owner, title, 460);
        var ok = Primary("OK");
        ok.Click += (_, _) => w.Close();
        var root = new StackPanel { Margin = new Thickness(24) };
        root.Children.Add(Text(message, 14));
        root.Children.Add(Buttons(ok));
        w.Content = root;
        w.ShowDialog();
    }

    public static bool Confirm(Window? owner, string title, string message, string yes, string no = "Cancel")
    {
        var w = MakeWindow(owner, title, 480);
        var ok = Primary(yes);
        var cancel = Secondary(no, true);
        ok.Click += (_, _) => w.DialogResult = true;
        var root = new StackPanel { Margin = new Thickness(24) };
        root.Children.Add(Text(title, 16, true));
        root.Children.Add(Text(message, 13, false, 8));
        root.Children.Add(Buttons(ok, cancel));
        w.Content = root;
        return w.ShowDialog() == true;
    }

    /// <summary>Save before closing? Returns true = save, false = don't save, null = cancel.</summary>
    public static bool? AskSave(Window? owner, string name)
    {
        var w = MakeWindow(owner, "Unsaved changes", 460);
        bool? result = null;
        var save = Primary("Save");
        var dont = Secondary("Don't save");
        var cancel = Secondary("Cancel", true);
        save.Click += (_, _) => { result = true; w.Close(); };
        dont.Click += (_, _) => { result = false; w.Close(); };
        var root = new StackPanel { Margin = new Thickness(24) };
        root.Children.Add(Text($"Save the changes to {name}?", 16, true));
        root.Children.Add(Text("Your changes will be lost if you don't save them.", 13, false, 6));
        root.Children.Add(Buttons(save, dont, cancel));
        w.Content = root;
        w.ShowDialog();
        return result;
    }

    public static string? Input(Window? owner, string title, string prompt, string value = "")
    {
        var w = MakeWindow(owner, title, 420);
        var box = new TextBox { Text = value, Margin = new Thickness(0, 10, 0, 0) };
        var ok = Primary("OK");
        ok.Click += (_, _) => w.DialogResult = true;
        var root = new StackPanel { Margin = new Thickness(24) };
        root.Children.Add(Text(prompt, 14));
        root.Children.Add(box);
        root.Children.Add(Buttons(ok, Secondary("Cancel", true)));
        w.Content = root;
        w.Loaded += (_, _) => { box.Focus(); box.SelectAll(); };
        return w.ShowDialog() == true ? box.Text : null;
    }

    public static string? EditComment(Window? owner, string title, string text)
    {
        var w = MakeWindow(owner, "Comment", 460);
        var box = new TextBox { Text = text, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 130, Margin = new Thickness(0, 10, 0, 0), VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var ok = Primary("Save");
        ok.IsDefault = false;
        ok.Click += (_, _) => w.DialogResult = true;
        box.KeyDown += (_, e) => { if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.Control) w.DialogResult = true; };
        var root = new StackPanel { Margin = new Thickness(24) };
        root.Children.Add(Text(title, 15, true));
        root.Children.Add(box);
        root.Children.Add(new TextBlock { Text = "Ctrl+Enter saves.", FontSize = 11, Opacity = 0.6, Margin = new Thickness(0, 4, 0, 0) });
        root.Children.Add(Buttons(ok, Secondary("Cancel", true)));
        w.Content = root;
        w.Loaded += (_, _) => { box.Focus(); box.CaretIndex = box.Text.Length; };
        return w.ShowDialog() == true ? box.Text : null;
    }

    public static string? Password(Window? owner, string fileName, string message)
    {
        var w = MakeWindow(owner, "Password needed", 440);
        var box = new PasswordBox { Margin = new Thickness(0, 12, 0, 0) };
        var ok = Primary("Open");
        ok.Click += (_, _) => { if (box.Password.Length > 0) w.DialogResult = true; };
        var root = new StackPanel { Margin = new Thickness(24) };
        root.Children.Add(Text(fileName, 15, true));
        root.Children.Add(Text(message + " Type the password to open it.", 13, false, 4));
        root.Children.Add(box);
        root.Children.Add(Buttons(ok, Secondary("Cancel", true)));
        w.Content = root;
        w.Loaded += (_, _) => box.Focus();
        return w.ShowDialog() == true ? box.Password : null;
    }

    public static ImageData? PickPicture(Window? owner)
    {
        var dlg = new OpenFileDialog { Title = "Choose a picture", Filter = "Pictures|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.tif;*.tiff;*.webp|All files|*.*" };
        if (dlg.ShowDialog(owner) != true) return null;
        var img = Images.FromFile(dlg.FileName);
        if (img == null) Warn(owner, "That file could not be read as a picture.");
        return img;
    }

    // ── signatures ──────────────────────────────────────────────────────────

    /// <summary>Pick a saved signature or make a new one (type, draw or picture).</summary>
    public static SavedSignature? Signature(Window? owner)
    {
        var w = MakeWindow(owner, "Signature", 620);
        SavedSignature? result = null;
        var root = new StackPanel { Margin = new Thickness(24) };
        root.Children.Add(Text("Add a signature", 17, true));
        root.Children.Add(Text("Pick one you saved, or make a new one. Nothing leaves this PC.", 12, false, 2));

        var saved = Settings.Current.Signatures;
        if (saved.Count > 0)
        {
            root.Children.Add(Text("Saved", 12, true, 14));
            var wrap = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
            foreach (var s in saved.ToList())
            {
                var b = new Button { Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(0, 0, 8, 8), MinWidth = 140, Height = 56, Content = Preview(s, 40), ToolTip = "Use this signature (right-click to delete)" };
                b.Click += (_, _) => { result = s; w.Close(); };
                var del = new MenuItem { Header = "Delete" };
                del.Click += (_, _) => { saved.Remove(s); Settings.Current.Save(); wrap.Children.Remove(b); };
                b.ContextMenu = new ContextMenu { Items = { del } };
                wrap.Children.Add(b);
            }
            root.Children.Add(wrap);
        }

        var tabs = new TabControl { Margin = new Thickness(0, 12, 0, 0), Height = 250 };
        // type
        var typed = new TextBox { Text = Settings.Current.Author, FontSize = 15, Margin = new Thickness(0, 8, 0, 8) };
        var fonts = new ListBox { Height = 150 };
        foreach (var f in FontCatalog.All.Where(f => f.Group == FontCatalog.GScript))
            fonts.Items.Add(new ListBoxItem { Tag = f.Key, Content = new TextBlock { FontFamily = f.Wpf, FontSize = 26, Text = typed.Text, ToolTip = f.Name } });
        typed.TextChanged += (_, _) => { foreach (ListBoxItem i in fonts.Items) ((TextBlock)i.Content).Text = typed.Text; };
        if (fonts.Items.Count > 0) fonts.SelectedIndex = 0;
        var typePanel = new StackPanel { Margin = new Thickness(8) };
        typePanel.Children.Add(typed);
        typePanel.Children.Add(fonts);
        tabs.Items.Add(new TabItem { Header = "Type", Content = typePanel });
        // draw
        var ink = new InkCanvas { Background = Brushes.White, Height = 170, Margin = new Thickness(8) };
        ink.DefaultDrawingAttributes = new DrawingAttributes { Color = Color.FromRgb(30, 58, 138), Width = 2.6, Height = 2.6, FitToCurve = true };
        var clear = new Button { Content = "Clear", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(8, 0, 0, 0), Padding = new Thickness(12, 3, 12, 3) };
        clear.Click += (_, _) => ink.Strokes.Clear();
        var drawPanel = new StackPanel();
        drawPanel.Children.Add(ink);
        drawPanel.Children.Add(clear);
        tabs.Items.Add(new TabItem { Header = "Draw", Content = drawPanel });
        // picture
        byte[]? png = null;
        var picPreview = new Image { Height = 140, Margin = new Thickness(8) };
        var pick = new Button { Content = "Choose a picture of your signature…", Padding = new Thickness(12, 5, 12, 5), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(8) };
        pick.Click += (_, _) =>
        {
            var dlg = new OpenFileDialog { Filter = "Pictures|*.png;*.jpg;*.jpeg;*.bmp" };
            if (dlg.ShowDialog(w) != true) return;
            if (Images.FromFile(dlg.FileName) is not { } img) return;
            // make white paper transparent so only the ink shows
            for (int i = 0; i < img.Bgra.Length; i += 4)
            {
                int lum = (img.Bgra[i] + img.Bgra[i + 1] + img.Bgra[i + 2]) / 3;
                if (lum > 200) img.Bgra[i + 3] = (byte)Math.Max(0, 255 - (lum - 200) * 255 / 55);
            }
            var bmp = System.Windows.Media.Imaging.BitmapSource.Create(img.Width, img.Height, 96, 96, PixelFormats.Bgra32, null, img.Bgra, img.Width * 4);
            png = Images.ToPng(bmp);
            picPreview.Source = bmp;
        };
        var picPanel = new StackPanel();
        picPanel.Children.Add(pick);
        picPanel.Children.Add(picPreview);
        tabs.Items.Add(new TabItem { Header = "Picture", Content = picPanel });
        root.Children.Add(tabs);

        var keep = new CheckBox { Content = "Save it for next time", IsChecked = true, Margin = new Thickness(0, 10, 0, 0) };
        root.Children.Add(keep);
        var use = Primary("Use signature");
        use.Click += (_, _) =>
        {
            SavedSignature? s = null;
            switch (tabs.SelectedIndex)
            {
                case 0 when typed.Text.Trim().Length > 0:
                {
                    var key = (fonts.SelectedItem as ListBoxItem)?.Tag as string ?? "b:Dancing Script";
                    var e = FontCatalog.Find(key)!;
                    var ft = new FormattedText(typed.Text, System.Globalization.CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, new Typeface(e.Wpf, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal), 40, Brushes.Black, 1);
                    s = new SavedSignature { Kind = "typed", Text = typed.Text.Trim(), FontKey = key, Aspect = Math.Max(1.5, ft.Width / Math.Max(1, ft.Height)) };
                    break;
                }
                case 1 when ink.Strokes.Count > 0:
                {
                    var b = ink.Strokes.GetBounds();
                    b.Inflate(3, 3);
                    s = new SavedSignature
                    {
                        Kind = "drawn", Aspect = b.Width / Math.Max(1, b.Height),
                        Strokes = ink.Strokes.Select(st => st.GetBezierStylusPoints().SelectMany(p => new[] { Math.Round((p.X - b.X) / b.Width, 4), Math.Round((p.Y - b.Y) / b.Height, 4) }).ToArray()).ToList(),
                    };
                    break;
                }
                case 2 when png != null:
                {
                    var img = Images.FromPng(png)!;
                    s = new SavedSignature { Kind = "image", ImagePng = Convert.ToBase64String(png), Aspect = (double)img.Width / img.Height };
                    break;
                }
            }
            if (s == null) { Warn(w, "Type, draw or choose your signature first."); return; }
            s.Name = s.Kind == "typed" ? s.Text : "Signature " + (saved.Count + 1);
            if (keep.IsChecked == true) { saved.Add(s); Settings.Current.Save(); }
            result = s;
            w.Close();
        };
        root.Children.Add(Buttons(use, Secondary("Cancel", true)));
        w.Content = root;
        w.ShowDialog();
        return result;
    }

    public static FrameworkElement Preview(SavedSignature s, double height)
    {
        var col = new SolidColorBrush(Color.FromArgb(255, (byte)(s.Color >> 16), (byte)(s.Color >> 8), (byte)s.Color));
        switch (s.Kind)
        {
            case "drawn":
            {
                var geo = new StreamGeometry();
                double w = height * s.Aspect;
                using (var g = geo.Open())
                    foreach (var st in s.Strokes.Where(st => st.Length >= 4))
                    {
                        g.BeginFigure(new Point(st[0] * w, st[1] * height), false, false);
                        g.PolyLineTo(Enumerable.Range(1, st.Length / 2 - 1).Select(i => new Point(st[2 * i] * w, st[2 * i + 1] * height)).ToList(), true, true);
                    }
                return new System.Windows.Shapes.Path { Data = geo, Stroke = col, StrokeThickness = 1.6, Width = w, Height = height };
            }
            case "image":
            {
                var bmp = new System.Windows.Media.Imaging.BitmapImage();
                bmp.BeginInit(); bmp.StreamSource = new MemoryStream(Convert.FromBase64String(s.ImagePng)); bmp.EndInit();
                return new Image { Source = bmp, Height = height };
            }
            default:
                return new TextBlock { Text = s.Text, FontFamily = FontCatalog.Find(s.FontKey)?.Wpf ?? new FontFamily("Segoe Script"), FontSize = height * 0.6, Foreground = col, VerticalAlignment = VerticalAlignment.Center };
        }
    }

    // ── icon picker ─────────────────────────────────────────────────────────

    static string lastSet = "fontawesome-solid";

    /// <summary>A searchable grid of every bundled icon set and the Windows symbol fonts.</summary>
    public static (string Set, IconInfo Icon)? PickIcon(Window? owner, string? set = null)
    {
        var w = MakeWindow(owner, "Icons & symbols", 860, resizable: true);
        w.Height = 620;
        (string, IconInfo)? result = null;
        var sets = IconCatalog.Sets;
        var setList = new ListBox { Width = 210, Margin = new Thickness(0, 0, 12, 0) };
        foreach (var s in sets) setList.Items.Add(new ListBoxItem { Content = s.Title, Tag = s, ToolTip = s.Note });
        var search = new TextBox { Margin = new Thickness(0, 0, 8, 0) };
        var cats = new ComboBox { Width = 180 };
        var grid = new WrapPanel();
        var scroller = new ScrollViewer { Content = grid, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new Thickness(0, 10, 0, 0) };
        var info = new TextBlock { Opacity = 0.7, FontSize = 12, Margin = new Thickness(0, 8, 0, 0), TextWrapping = TextWrapping.Wrap };
        var chosenName = new TextBlock { FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        IconSet? cur = null;
        IconInfo? chosen = null;
        Button? chosenButton = null;

        void Fill()
        {
            grid.Children.Clear();
            if (cur == null) return;
            var cat = cats.SelectedItem as string ?? "";
            if (cat == "All categories") cat = "";
            var found = IconCatalog.Search(cur, search.Text, cat).ToList();
            const int Max = 700;
            foreach (var ic in found.Take(Max))
            {
                var b = new Button
                {
                    Width = 52, Height = 52, Margin = new Thickness(2), Padding = new Thickness(0),
                    Content = new TextBlock { Text = ic.Glyph, FontFamily = cur.Family, FontSize = 24, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
                    ToolTip = ic.Name + (ic.Category.Length > 0 ? " · " + ic.Category : ""),
                };
                b.Click += (_, _) =>
                {
                    if (chosenButton != null) chosenButton.BorderBrush = null;
                    chosen = ic; chosenButton = b;
                    b.SetResourceReference(Control.BorderBrushProperty, "BrandBrush");
                    chosenName.Text = ic.Name;
                };
                b.MouseDoubleClick += (_, _) => { result = (cur.Key, ic); w.Close(); };
                grid.Children.Add(b);
            }
            info.Text = (found.Count > Max ? $"Showing {Max} of {found.Count}. Type to narrow it down. " : $"{found.Count} icons. ") + cur.Note;
        }

        setList.SelectionChanged += (_, _) =>
        {
            cur = (setList.SelectedItem as ListBoxItem)?.Tag as IconSet;
            if (cur == null) return;
            lastSet = cur.Key;
            cats.Items.Clear();
            cats.Items.Add("All categories");
            foreach (var c in cur.Icons.Select(i => i.Category).Where(c => c.Length > 0).Distinct().Order()) cats.Items.Add(c);
            cats.SelectedIndex = 0;
            cats.Visibility = cats.Items.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
            Fill();
        };
        var typing = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        typing.Tick += (_, _) => { typing.Stop(); Fill(); };
        search.TextChanged += (_, _) => { typing.Stop(); typing.Start(); };
        cats.SelectionChanged += (_, _) => Fill();

        var top = new DockPanel();
        DockPanel.SetDock(cats, Dock.Right);
        top.Children.Add(cats);
        var searchWrap = new Grid();
        searchWrap.Children.Add(search);
        var hint = new TextBlock { Text = "Search icons: printer, laptop, person, check, warning…", Opacity = 0.5, IsHitTestVisible = false, Margin = new Thickness(10, 6, 0, 0) };
        search.TextChanged += (_, _) => hint.Visibility = search.Text.Length > 0 ? Visibility.Collapsed : Visibility.Visible;
        searchWrap.Children.Add(hint);
        top.Children.Add(searchWrap);

        var right = new DockPanel();
        DockPanel.SetDock(top, Dock.Top);
        right.Children.Add(top);
        DockPanel.SetDock(info, Dock.Bottom);
        var insert = Primary("Insert");
        insert.Click += (_, _) => { if (chosen != null && cur != null) { result = (cur.Key, chosen); w.Close(); } };
        var bottom = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
        var btns = Buttons(insert, Secondary("Cancel", true));
        btns.Margin = new Thickness(0);
        DockPanel.SetDock(btns, Dock.Right);
        bottom.Children.Add(btns);
        bottom.Children.Add(chosenName);
        DockPanel.SetDock(bottom, Dock.Bottom);
        right.Children.Add(bottom);
        right.Children.Add(info);
        right.Children.Add(scroller);

        var root = new DockPanel { Margin = new Thickness(16) };
        DockPanel.SetDock(setList, Dock.Left);
        root.Children.Add(setList);
        root.Children.Add(right);
        w.Content = root;
        var want = set ?? lastSet;
        setList.SelectedIndex = Math.Max(0, sets.ToList().FindIndex(s => s.Key == want));
        w.Loaded += (_, _) => search.Focus();
        w.ShowDialog();
        return result;
    }

    // ── find & redact ───────────────────────────────────────────────────────

    static readonly (string Name, string Pattern, Func<string, bool>? Check)[] Patterns =
    [
        ("Email addresses", @"[A-Za-z0-9._%+\-]+@[A-Za-z0-9.\-]+\.[A-Za-z]{2,}", null),
        ("Phone numbers", @"(?<!\d)(?:\+?\d{1,3}[\s.\-]?)?(?:\(\d{3}\)|\d{3})[\s.\-]?\d{3}[\s.\-]?\d{4}(?!\d)", null),
        ("Social Security numbers", @"(?<!\d)\d{3}-\d{2}-\d{4}(?!\d)", null),
        ("Credit card numbers", @"(?<!\d)(?:\d[ \-]?){12,18}\d(?!\d)", Luhn),
        ("Dates", @"(?<!\d)\d{1,2}[/\-.]\d{1,2}[/\-.]\d{2,4}(?!\d)|\b(?:Jan|Feb|Mar|Apr|May|Jun|Jul|Aug|Sep|Oct|Nov|Dec)[a-z]*\.?\s+\d{1,2},?\s+\d{4}\b", null),
        ("Web addresses", @"\b(?:https?://|www\.)\S+", null),
    ];

    static bool Luhn(string s)
    {
        var digits = s.Where(char.IsDigit).Select(c => c - '0').Reverse().ToArray();
        if (digits.Length < 13) return false;
        int sum = 0;
        for (int i = 0; i < digits.Length; i++) { int d = digits[i]; if (i % 2 == 1) { d *= 2; if (d > 9) d -= 9; } sum += d; }
        return sum % 10 == 0;
    }

    /// <summary>Finds personal details or chosen words to mark for redaction.</summary>
    public static List<SearchHit>? FindForRedaction(Window? owner, PdfDoc doc)
    {
        var w = MakeWindow(owner, "Find & redact", 480);
        var root = new StackPanel { Margin = new Thickness(24) };
        root.Children.Add(Text("Find things to redact", 17, true));
        root.Children.Add(Text("Everything found is marked, not removed. You can check the marks, then press Apply redactions.", 12, false, 2));
        var boxes = Patterns.Select(p => new CheckBox { Content = p.Name, Margin = new Thickness(0, 6, 0, 0) }).ToList();
        root.Children.Add(Text("Personal details", 12, true, 14));
        foreach (var b in boxes) root.Children.Add(b);
        root.Children.Add(Text("Words or phrases (one per line)", 12, true, 14));
        var words = new TextBox { AcceptsReturn = true, Height = 80, Margin = new Thickness(0, 6, 0, 0), TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        root.Children.Add(words);
        var matchCase = new CheckBox { Content = "Match case", Margin = new Thickness(0, 6, 0, 0) };
        root.Children.Add(matchCase);
        List<SearchHit>? result = null;
        var find = Primary("Find and mark");
        find.Click += (_, _) =>
        {
            var hits = new List<SearchHit>();
            for (int i = 0; i < Patterns.Length; i++)
                if (boxes[i].IsChecked == true)
                {
                    var found = doc.Search(Patterns[i].Pattern, false, false, true);
                    if (Patterns[i].Check is { } check) found = found.Where(h => check(doc.GetText(h.Page).Text.Substring(h.Start, h.Length))).ToList();
                    hits.AddRange(found);
                }
            foreach (var line in words.Text.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0))
                hits.AddRange(doc.Search(line, matchCase.IsChecked == true, false, false));
            result = hits;
            w.Close();
        };
        root.Children.Add(Buttons(find, Secondary("Cancel", true)));
        w.Content = root;
        w.ShowDialog();
        return result;
    }

    // ── settings, shortcuts, about ──────────────────────────────────────────

    public static bool EditSettings(Window? owner)
    {
        var st = Settings.Current;
        var w = MakeWindow(owner, "Settings", 520);
        var root = new StackPanel { Margin = new Thickness(24) };
        root.Children.Add(Text("Settings", 17, true));
        root.Children.Add(Text("Your name (shown on comments and stamps)", 12, true, 14));
        var author = new TextBox { Text = st.Author, Margin = new Thickness(0, 6, 0, 0) };
        root.Children.Add(author);
        root.Children.Add(Text("Theme", 12, true, 14));
        var theme = new ComboBox { ItemsSource = new[] { "Match Windows", "Light", "Dark" }, SelectedIndex = st.Theme switch { "Light" => 1, "Dark" => 2, _ => 0 }, Margin = new Thickness(0, 6, 0, 0), HorizontalAlignment = HorizontalAlignment.Left, MinWidth = 180 };
        root.Children.Add(theme);
        var match = new CheckBox { Content = "White-out uses the color of the page under it (not always white)", IsChecked = st.WhiteoutMatchesBackground, Margin = new Thickness(0, 14, 0, 0) };
        var confirm = new CheckBox { Content = "Ask before applying redactions", IsChecked = st.ConfirmRedactions, Margin = new Thickness(0, 6, 0, 0) };
        root.Children.Add(match);
        root.Children.Add(confirm);
        root.Children.Add(Text("My stamps (one per line)", 12, true, 14));
        var stamps = new TextBox { Text = string.Join(Environment.NewLine, st.CustomStamps), AcceptsReturn = true, Height = 70, Margin = new Thickness(0, 6, 0, 0), VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        root.Children.Add(stamps);
        var clearSigs = new Button { Content = $"Delete saved signatures ({st.Signatures.Count})", Margin = new Thickness(0, 14, 0, 0), HorizontalAlignment = HorizontalAlignment.Left, Padding = new Thickness(12, 4, 12, 4), IsEnabled = st.Signatures.Count > 0 };
        clearSigs.Click += (_, _) => { if (Confirm(w, "Delete signatures", "Delete every saved signature from this PC?", "Delete")) { st.Signatures.Clear(); clearSigs.IsEnabled = false; } };
        root.Children.Add(clearSigs);
        var ok = Primary("Save");
        ok.Click += (_, _) => w.DialogResult = true;
        root.Children.Add(Buttons(ok, Secondary("Cancel", true)));
        w.Content = root;
        if (w.ShowDialog() != true) return false;
        st.Author = author.Text.Trim().Length > 0 ? author.Text.Trim() : Environment.UserName;
        st.Theme = theme.SelectedIndex switch { 1 => "Light", 2 => "Dark", _ => "System" };
        st.WhiteoutMatchesBackground = match.IsChecked == true;
        st.ConfirmRedactions = confirm.IsChecked == true;
        st.CustomStamps = stamps.Text.Split('\n').Select(s => s.Trim().ToUpperInvariant()).Where(s => s.Length > 0).Distinct().ToList();
        st.Save();
        return true;
    }

    public static readonly (string Keys, string What)[] Shortcuts =
    [
        ("V", "Select (markups and text)"), ("H  or hold Space", "Hand: move the page around"), ("E", "Edit text & pictures"), ("T", "Add text"),
        ("W", "White-out"), ("X", "Redact"), ("Y", "Highlight text"), ("U", "Underline"), ("K", "Strike out"), ("P", "Pen"), ("M", "Highlighter marker"),
        ("R", "Rectangle"), ("O", "Ellipse"), ("L", "Line"), ("A", "Arrow"), ("C", "Cloud"), ("N", "Note"), ("B", "Text box"), ("S", "Stamp"), ("G", "Signature"),
        ("I", "Picture"), ("Q", "Icon"), ("Shift while dragging", "Straight lines, squares, move in one direction"),
        ("Ctrl+O / Ctrl+S / Ctrl+Shift+S", "Open / Save / Save as"), ("Ctrl+P", "Print"), ("Ctrl+Z / Ctrl+Y", "Undo / Redo"), ("Ctrl+F", "Find"),
        ("F3 / Shift+F3", "Next / previous result"), ("Ctrl+C / Ctrl+V", "Copy text / paste a picture or text"), ("Delete", "Delete the selected markup or item"),
        ("Ctrl + mouse wheel, Ctrl+= / Ctrl+-", "Zoom"), ("Ctrl+0 / Ctrl+1 / Ctrl+2", "Fit page / actual size / fit width"), ("Ctrl+G", "Go to page"),
        ("Ctrl+W / Ctrl+Tab", "Close tab / next tab"), ("Esc", "Cancel, then back to Select"),
    ];

    public static void ShowShortcuts(Window? owner)
    {
        var w = MakeWindow(owner, "Keyboard shortcuts", 560);
        var grid = new Grid { Margin = new Thickness(24) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(230) });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        int r = 0;
        foreach (var (k, what) in Shortcuts)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var kt = new TextBlock { Text = k, FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = 12, Margin = new Thickness(0, 3, 8, 3) };
            var wt = new TextBlock { Text = what, Margin = new Thickness(0, 3, 0, 3), TextWrapping = TextWrapping.Wrap };
            Grid.SetRow(kt, r); Grid.SetRow(wt, r); Grid.SetColumn(wt, 1);
            grid.Children.Add(kt); grid.Children.Add(wt);
            r++;
        }
        w.Content = new ScrollViewer { Content = grid, MaxHeight = 640, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        w.ShowDialog();
    }
}
