using System.Runtime.InteropServices;

namespace PdfMarkupPro.Pdf;

public class PdfPasswordException(string message) : Exception(message);

/// <summary>2-D affine transform (x' = A·x + C·y + E, y' = B·x + D·y + F).</summary>
public readonly record struct Affine(double A, double B, double C, double D, double E, double F)
{
    public static readonly Affine Identity = new(1, 0, 0, 1, 0, 0);
    public (double X, double Y) Apply(double x, double y) => (A * x + C * y + E, B * x + D * y + F);
    public (double X, double Y) ApplyVector(double x, double y) => (A * x + C * y, B * x + D * y);
    public Affine Inverse()
    {
        double det = A * D - B * C;
        if (Math.Abs(det) < 1e-12) return Identity;
        return new(D / det, -B / det, -C / det, A / det, (C * F - D * E) / det, (B * E - A * F) / det);
    }
    /// <summary>this, then other.</summary>
    public Affine Then(Affine o) => new(
        A * o.A + B * o.C, A * o.B + B * o.D,
        C * o.A + D * o.C, C * o.B + D * o.D,
        E * o.A + F * o.C + o.E, E * o.B + F * o.D + o.F);
    public static Affine From(FsMatrix m) => new(m.A, m.B, m.C, m.D, m.E, m.F);
    public FsMatrix ToFs() => new((float)A, (float)B, (float)C, (float)D, (float)E, (float)F);
}

/// <summary>A rectangle in view space: points, origin at the page's top-left as displayed (rotation applied), y down.</summary>
public readonly record struct VRect(double X, double Y, double W, double H)
{
    public double Right => X + W;
    public double Bottom => Y + H;
    public bool Contains(double x, double y) => x >= X && x <= Right && y >= Y && y <= Bottom;
    public bool Intersects(VRect o) => o.X < Right && o.Right > X && o.Y < Bottom && o.Bottom > Y;
    public bool Inside(VRect o) => X >= o.X - 0.01 && Y >= o.Y - 0.01 && Right <= o.Right + 0.01 && Bottom <= o.Bottom + 0.01;
    public VRect Union(VRect o) { double x = Math.Min(X, o.X), y = Math.Min(Y, o.Y); return new(x, y, Math.Max(Right, o.Right) - x, Math.Max(Bottom, o.Bottom) - y); }
    public VRect Inflate(double d) => new(X - d, Y - d, W + 2 * d, H + 2 * d);
    public static VRect FromPoints(double x1, double y1, double x2, double y2) => new(Math.Min(x1, x2), Math.Min(y1, y2), Math.Abs(x2 - x1), Math.Abs(y2 - y1));
    public bool IsEmpty => W <= 0 || H <= 0;
}

/// <summary>Display geometry of one page: size as shown and the mapping to PDF user space.</summary>
public sealed class PageGeom
{
    public double Width, Height;     // points, as displayed (rotation applied)
    public int Rotation;             // 0..3 quarter turns
    public Affine ViewToPage, PageToView;

    public (double X, double Y) ToPage(double vx, double vy) => ViewToPage.Apply(vx, vy);
    public (double X, double Y) ToView(double px, double py) => PageToView.Apply(px, py);

    /// <summary>View rect → axis-aligned PDF rect (left, bottom, right, top).</summary>
    public (double L, double B, double R, double T) ToPageRect(VRect r)
    {
        var a = ToPage(r.X, r.Y); var b = ToPage(r.Right, r.Bottom);
        return (Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Max(a.X, b.X), Math.Max(a.Y, b.Y));
    }
    public VRect ToViewRect(double l, double b, double r, double t)
    {
        var p1 = ToView(l, b); var p2 = ToView(r, t);
        return VRect.FromPoints(p1.X, p1.Y, p2.X, p2.Y);
    }
    /// <summary>Unit vectors in PDF space for the view's +x (reading direction) and −y (up).</summary>
    public (double X, double Y) RightDir { get { var v = ViewToPage.ApplyVector(1, 0); var l = Math.Sqrt(v.X * v.X + v.Y * v.Y); return (v.X / l, v.Y / l); } }
    public (double X, double Y) UpDir { get { var v = ViewToPage.ApplyVector(0, -1); var l = Math.Sqrt(v.X * v.X + v.Y * v.Y); return (v.X / l, v.Y / l); } }
}

public sealed class RenderedPage
{
    public required byte[] Pixels; public required int Width, Height, Stride;
}

public sealed class Bookmark
{
    public string Title = ""; public int Page = -1; public List<Bookmark> Children = [];
}

/// <summary>Which pages changed. Null page list = the document structure changed (pages added, removed or moved).</summary>
public sealed class DocChange(IReadOnlyCollection<int>? pages, string label)
{
    public IReadOnlyCollection<int>? Pages { get; } = pages;
    public string Label { get; } = label;
    public bool Structural => Pages == null;
}

/// <summary>An open PDF. All PDFium access is serialized on <see cref="Pdfium.Lock"/>. Handles never leave this
/// class: callers work with page numbers, view-space geometry and plain records, so undo (which reloads the whole
/// document from a snapshot) can never leave a stale handle behind.</summary>
public sealed partial class PdfDoc : IDisposable
{
    IntPtr doc;
    GCHandle pin;
    byte[] data = [];
    readonly List<PageGeom?> geoms = [];
    readonly Stack<(byte[] Bytes, string Label)> undo = new(), redo = new();
    long undoBytes;
    const long MaxUndoBytes = 700L * 1024 * 1024;

    public string? FilePath { get; set; }
    public string? Password { get; private set; }
    public bool Dirty { get; private set; }
    public event Action<DocChange>? Changed;

    PdfDoc() { }

    public static PdfDoc OpenFile(string path, string? password = null)
    {
        var d = Open(File.ReadAllBytes(path), password);
        d.FilePath = path;
        return d;
    }

    public static PdfDoc Open(byte[] bytes, string? password = null)
    {
        Pdfium.EnsureStarted();
        var d = new PdfDoc { Password = password };
        d.Load(bytes);
        return d;
    }

    public static PdfDoc CreateBlank(double width = 612, double height = 792)
    {
        Pdfium.EnsureStarted();
        byte[] bytes;
        lock (Pdfium.Lock)
        {
            var nd = Native.FPDF_CreateNewDocument();
            var pg = Native.FPDFPage_New(nd, 0, width, height);
            Native.FPDF_ClosePage(pg);
            bytes = SaveHandle(nd);
            Native.FPDF_CloseDocument(nd);
        }
        return Open(bytes);
    }

    unsafe void Load(byte[] bytes)
    {
        lock (Pdfium.Lock)
        {
            CloseHandleOnly();
            data = bytes;
            pin = GCHandle.Alloc(data, GCHandleType.Pinned);
            var pw = Password == null ? null : Pdfium.Utf8Z(Password);
            fixed (byte* p = pw)
                doc = Native.FPDF_LoadMemDocument64(pin.AddrOfPinnedObject(), (nuint)data.Length, p);
            if (doc == IntPtr.Zero)
            {
                uint err = Native.FPDF_GetLastError();
                pin.Free();
                if (err == 4) throw new PdfPasswordException(Password == null ? "This PDF needs a password." : "That password is not right.");
                throw new InvalidDataException(Pdfium.ErrorText(err));
            }
            geoms.Clear();
            int n = Native.FPDF_GetPageCount(doc);
            for (int i = 0; i < n; i++) geoms.Add(null);
            fontCache.Clear();
            textCache.Clear();
        }
    }

    void CloseHandleOnly()
    {
        if (doc != IntPtr.Zero)
        {
            foreach (var f in fontCache.Values) if (f != IntPtr.Zero) Native.FPDFFont_Close(f);
            fontCache.Clear();
            Native.FPDF_CloseDocument(doc);
            doc = IntPtr.Zero;
        }
        if (pin.IsAllocated) pin.Free();
    }

    public void Dispose() { lock (Pdfium.Lock) CloseHandleOnly(); }

    public int PageCount { get { lock (Pdfium.Lock) return geoms.Count; } }

    public bool IsEncrypted { get { lock (Pdfium.Lock) return Native.FPDF_GetSecurityHandlerRevision(doc) >= 0; } }

    public unsafe string Meta(string tag)
    {
        lock (Pdfium.Lock)
        {
            var t = Pdfium.Bytes(tag);
            fixed (byte* tp = t)
            {
                uint n = Native.FPDF_GetMetaText(doc, tp, null, 0);
                if (n <= 2) return "";
                var buf = new char[n / 2];
                fixed (char* b = buf) Native.FPDF_GetMetaText(doc, tp, b, n);
                return new string(buf).TrimEnd('\0');
            }
        }
    }

    // ── page access ─────────────────────────────────────────────────────────

    /// <summary>Runs code with a loaded page (inside the lock). The page is closed afterwards.</summary>
    T WithPage<T>(int index, Func<IntPtr, T> f)
    {
        lock (Pdfium.Lock)
        {
            var page = Native.FPDF_LoadPage(doc, index);
            if (page == IntPtr.Zero) throw new InvalidDataException($"Page {index + 1} could not be read.");
            try { return f(page); }
            finally { Native.FPDF_ClosePage(page); }
        }
    }

    public PageGeom Geom(int index)
    {
        lock (Pdfium.Lock)
        {
            if (geoms[index] is { } g) return g;
            g = WithPage(index, ComputeGeom);
            geoms[index] = g;
            return g;
        }
    }

    static PageGeom ComputeGeom(IntPtr page)
    {
        double w = Native.FPDF_GetPageWidthF(page), h = Native.FPDF_GetPageHeightF(page);
        const double S = 64;
        int sx = Math.Max(1, (int)Math.Round(w * S)), sy = Math.Max(1, (int)Math.Round(h * S));
        Native.FPDF_DeviceToPage(page, 0, 0, sx, sy, 0, 0, 0, out var x0, out var y0);
        Native.FPDF_DeviceToPage(page, 0, 0, sx, sy, 0, sx, 0, out var x1, out var y1);
        Native.FPDF_DeviceToPage(page, 0, 0, sx, sy, 0, 0, sy, out var x2, out var y2);
        double vw = sx / S, vh = sy / S;
        var toPage = new Affine((x1 - x0) / vw, (y1 - y0) / vw, (x2 - x0) / vh, (y2 - y0) / vh, x0, y0);
        return new PageGeom { Width = w, Height = h, Rotation = Native.FPDFPage_GetRotation(page), ViewToPage = toPage, PageToView = toPage.Inverse() };
    }

    // ── rendering ───────────────────────────────────────────────────────────

    /// <summary>Renders part of a page. scale = device pixels per point; region in device pixels of the whole
    /// scaled page (null = all of it).</summary>
    public RenderedPage Render(int index, double scale, (int X, int Y, int W, int H)? region = null, bool annotations = true, bool printing = false)
    {
        return WithPage(index, page =>
        {
            double w = Native.FPDF_GetPageWidthF(page), h = Native.FPDF_GetPageHeightF(page);
            int fullW = Math.Max(1, (int)Math.Round(w * scale)), fullH = Math.Max(1, (int)Math.Round(h * scale));
            var r = region ?? (0, 0, fullW, fullH);
            int rw = Math.Max(1, Math.Min(r.W, fullW - r.X)), rh = Math.Max(1, Math.Min(r.H, fullH - r.Y));
            int stride = rw * 4;
            var px = new byte[stride * rh];
            var handle = GCHandle.Alloc(px, GCHandleType.Pinned);
            try
            {
                var bmp = Native.FPDFBitmap_CreateEx(rw, rh, 4, handle.AddrOfPinnedObject(), stride);
                Native.FPDFBitmap_FillRect(bmp, 0, 0, rw, rh, 0xFFFFFFFF);
                int flags = (annotations ? Pdfium.RenderAnnot : 0) | (printing ? Pdfium.RenderPrinting : 0);
                Native.FPDF_RenderPageBitmap(bmp, page, -r.X, -r.Y, fullW, fullH, 0, flags);
                Native.FPDFBitmap_Destroy(bmp);
            }
            finally { handle.Free(); }
            return new RenderedPage { Pixels = px, Width = rw, Height = rh, Stride = stride };
        });
    }

    // ── saving ──────────────────────────────────────────────────────────────

    [ThreadStatic] static MemoryStream? writeTarget;

    [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    static unsafe int WriteBlock(FpdfFileWrite* self, byte* data, uint size)
    {
        writeTarget!.Write(new ReadOnlySpan<byte>(data, (int)size));
        return 1;
    }

    static unsafe byte[] SaveHandle(IntPtr handle)
    {
        var ms = new MemoryStream();
        writeTarget = ms;
        try
        {
            var fw = new FpdfFileWrite { Version = 1, WriteBlock = &WriteBlock };
            if (Native.FPDF_SaveAsCopy(handle, &fw, 2 /* FPDF_NO_INCREMENTAL */) == 0)
                throw new IOException("The PDF could not be written.");
        }
        finally { writeTarget = null; }
        return ms.ToArray();
    }

    public byte[] SaveToBytes() { lock (Pdfium.Lock) return SaveHandle(doc); }

    /// <summary>Writes the PDF to a file safely: a temporary file is written in full first, then swapped in.</summary>
    public void SaveAs(string path)
    {
        var bytes = SaveToBytes();
        var dir = Path.GetDirectoryName(Path.GetFullPath(path))!;
        var tmp = Path.Combine(dir, "." + Path.GetFileName(path) + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp");
        File.WriteAllBytes(tmp, bytes);
        try
        {
            if (File.Exists(path)) File.Replace(tmp, path, null, true);
            else File.Move(tmp, path);
        }
        catch { try { File.Delete(tmp); } catch { } throw; }
        FilePath = path;
        Dirty = false;
        Changed?.Invoke(new DocChange([], "Saved"));
    }

    // ── undo / redo ─────────────────────────────────────────────────────────

    public bool CanUndo => undo.Count > 0;
    public bool CanRedo => redo.Count > 0;
    public string? UndoLabel => undo.Count > 0 ? undo.Peek().Label : null;
    public string? RedoLabel => redo.Count > 0 ? redo.Peek().Label : null;

    /// <summary>Takes a snapshot before a change. Every editing method calls this first.</summary>
    void Snapshot(string label)
    {
        var bytes = SaveToBytes();
        undo.Push((bytes, label));
        undoBytes += bytes.Length;
        redo.Clear();
        TrimUndo();
    }

    void TrimUndo()
    {
        if (undoBytes <= MaxUndoBytes && undo.Count <= 200) return;
        var items = undo.Reverse().ToList();
        while ((undoBytes > MaxUndoBytes || items.Count > 200) && items.Count > 1)
        {
            undoBytes -= items[0].Bytes.Length;
            items.RemoveAt(0);
        }
        undo.Clear();
        foreach (var it in items) undo.Push(it);
    }

    /// <summary>Runs an edit: snapshot for undo, the change itself, then notify.</summary>
    T Edit<T>(string label, IReadOnlyCollection<int>? pages, Func<T> change)
    {
        T result;
        lock (Pdfium.Lock)
        {
            Snapshot(label);
            try { result = change(); }
            catch
            {
                // put the document back exactly as it was
                var (bytes, _) = undo.Pop();
                undoBytes -= bytes.Length;
                Load(bytes);
                throw;
            }
            if (pages == null) { geoms.Clear(); int n = Native.FPDF_GetPageCount(doc); for (int i = 0; i < n; i++) geoms.Add(null); }
            else foreach (var p in pages) { if (p < geoms.Count) geoms[p] = null; }
            textCache.Clear();
            Dirty = true;
        }
        Changed?.Invoke(new DocChange(pages, label));
        return result;
    }
    void Edit(string label, IReadOnlyCollection<int>? pages, Action change) => Edit<bool>(label, pages, () => { change(); return true; });

    public string? Undo()
    {
        string label;
        lock (Pdfium.Lock)
        {
            if (undo.Count == 0) return null;
            var (bytes, l) = undo.Pop();
            undoBytes -= bytes.Length;
            redo.Push((SaveToBytes(), l));
            Load(bytes);
            label = l;
            Dirty = true;
        }
        Changed?.Invoke(new DocChange(null, "Undo " + label));
        return label;
    }

    public string? Redo()
    {
        string label;
        lock (Pdfium.Lock)
        {
            if (redo.Count == 0) return null;
            var (bytes, l) = redo.Pop();
            var cur = SaveToBytes();
            undo.Push((cur, l));
            undoBytes += cur.Length;
            Load(bytes);
            label = l;
            Dirty = true;
        }
        Changed?.Invoke(new DocChange(null, "Redo " + label));
        return label;
    }

    // ── pages ───────────────────────────────────────────────────────────────

    public void RotatePages(IReadOnlyCollection<int> pages, int quarterTurns) => Edit(quarterTurns > 0 ? "Turn pages right" : "Turn pages left", null, () =>
    {
        foreach (var i in pages)
        {
            var page = Native.FPDF_LoadPage(doc, i);
            int r = ((Native.FPDFPage_GetRotation(page) + quarterTurns) % 4 + 4) % 4;
            Native.FPDFPage_SetRotation(page, r);
            Native.FPDF_ClosePage(page);
        }
    });

    public void DeletePages(IReadOnlyCollection<int> pages)
    {
        if (pages.Count >= PageCount) throw new InvalidOperationException("A PDF needs at least one page.");
        Edit(pages.Count == 1 ? "Delete page" : "Delete pages", null, () =>
        {
            foreach (var i in pages.OrderByDescending(p => p)) Native.FPDFPage_Delete(doc, i);
        });
    }

    public void InsertBlankPage(int index, double width, double height) => Edit("Insert blank page", null, () =>
    {
        var p = Native.FPDFPage_New(doc, index, width, height);
        Native.FPDF_ClosePage(p);
    });

    /// <summary>Inserts pages from another PDF (all pages when indices is null).</summary>
    public unsafe void InsertPagesFrom(PdfDoc other, int index, IReadOnlyList<int>? indices = null) => Edit("Insert pages", null, () =>
    {
        var idx = (indices ?? Enumerable.Range(0, other.PageCount).ToList()).ToArray();
        fixed (int* p = idx)
            if (Native.FPDF_ImportPagesByIndex(doc, other.doc, p, (uint)idx.Length, index) == 0)
                throw new InvalidDataException("The pages could not be copied.");
    });

    /// <summary>Moves the given pages so the first of them lands at destIndex (in the order given).</summary>
    public unsafe void MovePages(IReadOnlyList<int> pages, int destIndex) => Edit("Move pages", null, () =>
    {
        var idx = pages.ToArray();
        fixed (int* p = idx)
            if (Native.FPDF_MovePages(doc, p, (uint)idx.Length, destIndex) == 0)
                throw new InvalidOperationException("The pages could not be moved.");
    });

    /// <summary>A new PDF made of copies of some pages.</summary>
    public unsafe byte[] ExtractPages(IReadOnlyList<int> pages)
    {
        lock (Pdfium.Lock)
        {
            var nd = Native.FPDF_CreateNewDocument();
            try
            {
                var idx = pages.ToArray();
                fixed (int* p = idx) Native.FPDF_ImportPagesByIndex(nd, doc, p, (uint)idx.Length, 0);
                return SaveHandle(nd);
            }
            finally { Native.FPDF_CloseDocument(nd); }
        }
    }

    /// <summary>Makes markups part of the page so they can no longer be moved or removed.</summary>
    public void Flatten(IReadOnlyCollection<int> pages) => Edit("Flatten markups", pages, () =>
    {
        foreach (var i in pages)
        {
            var page = Native.FPDF_LoadPage(doc, i);
            Native.FPDFPage_Flatten(page, 1 /* FLAT_PRINT */);
            Native.FPDF_ClosePage(page);
        }
    });

    // ── bookmarks ───────────────────────────────────────────────────────────

    public List<Bookmark> Bookmarks()
    {
        lock (Pdfium.Lock)
        {
            var list = new List<Bookmark>();
            ReadBookmarks(IntPtr.Zero, list, 0, new HashSet<IntPtr>());
            return list;
        }
    }

    unsafe void ReadBookmarks(IntPtr parent, List<Bookmark> into, int depth, HashSet<IntPtr> seen)
    {
        if (depth > 32) return;
        var b = Native.FPDFBookmark_GetFirstChild(doc, parent);
        while (b != IntPtr.Zero && seen.Add(b))
        {
            uint n = Native.FPDFBookmark_GetTitle(b, null, 0);
            string title = "";
            if (n > 2) { var buf = new char[n / 2]; fixed (char* p = buf) Native.FPDFBookmark_GetTitle(b, p, n); title = new string(buf).TrimEnd('\0'); }
            var dest = Native.FPDFBookmark_GetDest(doc, b);
            if (dest == IntPtr.Zero) { var act = Native.FPDFBookmark_GetAction(b); if (act != IntPtr.Zero) dest = Native.FPDFAction_GetDest(doc, act); }
            var bm = new Bookmark { Title = title, Page = dest == IntPtr.Zero ? -1 : Native.FPDFDest_GetDestPageIndex(doc, dest) };
            ReadBookmarks(b, bm.Children, depth + 1, seen);
            into.Add(bm);
            b = Native.FPDFBookmark_GetNextSibling(doc, b);
        }
    }
}
