using System.Text.Json;

namespace PdfMarkupPro.Services;

/// <summary>How one tool draws: remembered per tool, so each tool keeps its own color and size.</summary>
public sealed class ToolStyle
{
    public uint Color { get; set; } = 0xFFE5484D;
    public uint Fill { get; set; }
    public double Width { get; set; } = 2;
    public double Opacity { get; set; } = 1;
    public string FontKey { get; set; } = "";
    public double FontSize { get; set; } = 12;
    public bool Bold { get; set; }
    public bool Italic { get; set; }

    public ToolStyle Clone() => (ToolStyle)MemberwiseClone();
}

/// <summary>A named tool with its style, kept in "My tools" (like a tool chest).</summary>
public sealed class ToolPreset
{
    public string Name { get; set; } = "";
    public string Tool { get; set; } = "";
    public ToolStyle Style { get; set; } = new();
    public string Stamp { get; set; } = "";
}

/// <summary>A signature or initials the person saved for reuse.</summary>
public sealed class SavedSignature
{
    public string Name { get; set; } = "";
    /// <summary>"typed", "drawn" or "image".</summary>
    public string Kind { get; set; } = "typed";
    public string Text { get; set; } = "";
    public string FontKey { get; set; } = "";
    /// <summary>Drawn strokes, in a 0..1 box (x, y pairs).</summary>
    public List<double[]> Strokes { get; set; } = [];
    public double Aspect { get; set; } = 3;
    /// <summary>PNG bytes, base64, for picture signatures.</summary>
    public string ImagePng { get; set; } = "";
    public uint Color { get; set; } = 0xFF1E3A8A;
}

public sealed class Settings
{
    static readonly string Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DOrlosPdfMarkupPro");
    static readonly string FilePath = Path.Combine(Dir, "settings.json");
    static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static Settings Current { get; private set; } = new();

    /// <summary>"System", "Light" or "Dark".</summary>
    public string Theme { get; set; } = "System";
    /// <summary>Name written on comments and stamps.</summary>
    public string Author { get; set; } = Environment.UserName;
    public List<string> Recent { get; set; } = [];
    public string LastFolder { get; set; } = "";
    public Dictionary<string, ToolStyle> Styles { get; set; } = [];
    public List<ToolPreset> Presets { get; set; } = [];
    public List<SavedSignature> Signatures { get; set; } = [];
    public List<string> CustomStamps { get; set; } = [];
    public List<uint> RecentColors { get; set; } = [];
    public string RecentFonts { get; set; } = "";
    public bool ShowSidePanel { get; set; } = true;
    public double SidePanelWidth { get; set; } = 262;
    public string ZoomMode { get; set; } = "width";
    public bool WhiteoutMatchesBackground { get; set; } = true;
    public bool ConfirmRedactions { get; set; } = true;
    public double WindowWidth { get; set; } = 1440;
    public double WindowHeight { get; set; } = 900;
    public bool WindowMaximized { get; set; }

    public static void Load()
    {
        try
        {
            if (File.Exists(FilePath))
                Current = JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath), Json) ?? new Settings();
        }
        catch { Current = new Settings(); /* start fresh if the file is damaged */ }
        if (string.IsNullOrWhiteSpace(Current.Author)) Current.Author = Environment.UserName;
    }

    /// <summary>Set by screenshot mode so nothing it changes is kept.</summary>
    public static bool DontSave;

    public void Save()
    {
        if (DontSave) return;
        try
        {
            Directory.CreateDirectory(Dir);
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(this, Json));
            File.Move(tmp, FilePath, true);
        }
        catch { }
    }

    public void AddRecent(string path)
    {
        Recent.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
        Recent.Insert(0, path);
        if (Recent.Count > 15) Recent.RemoveRange(15, Recent.Count - 15);
        Save();
    }

    public void UseColor(uint argb)
    {
        RecentColors.Remove(argb);
        RecentColors.Insert(0, argb);
        if (RecentColors.Count > 8) RecentColors.RemoveRange(8, RecentColors.Count - 8);
    }

    /// <summary>The style a tool starts with the first time it is used.</summary>
    public ToolStyle StyleFor(string tool)
    {
        if (Styles.TryGetValue(tool, out var s)) return s;
        s = tool switch
        {
            "Highlight" => new ToolStyle { Color = 0xFFFFD60A, Opacity = 1 },
            "Highlighter" => new ToolStyle { Color = 0xFFFFD60A, Width = 12, Opacity = 0.45 },
            "Underline" => new ToolStyle { Color = 0xFF2563EB },
            "StrikeOut" => new ToolStyle { Color = 0xFFE5484D },
            "Squiggly" => new ToolStyle { Color = 0xFF16A34A },
            "Pen" => new ToolStyle { Color = 0xFF2563EB, Width = 2 },
            "Note" => new ToolStyle { Color = 0xFFFFD60A },
            "TextBox" => new ToolStyle { Color = 0xFF111827, Width = 1, FontSize = 12, FontKey = "sys:Arial" },
            "AddText" => new ToolStyle { Color = 0xFF000000, FontSize = 12, FontKey = "sys:Arial" },
            "Edit" => new ToolStyle { Color = 0xFF000000, FontSize = 12 },
            "Whiteout" => new ToolStyle { Color = 0xFFFFFFFF, Fill = 0xFFFFFFFF },
            "Redact" => new ToolStyle { Color = 0xFF000000 },
            "Stamp" => new ToolStyle { Color = 0xFF16A34A, Width = 2 },
            "Icon" => new ToolStyle { Color = 0xFF2563EB, FontSize = 24 },
            "Signature" => new ToolStyle { Color = 0xFF1E3A8A, Width = 2 },
            _ => new ToolStyle { Color = 0xFFE5484D, Width = 2 },
        };
        Styles[tool] = s;
        return s;
    }
}
