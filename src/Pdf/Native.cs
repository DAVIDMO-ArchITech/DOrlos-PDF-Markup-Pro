using System.Runtime.InteropServices;

namespace PdfMarkupPro.Pdf;

[StructLayout(LayoutKind.Sequential)] public struct FsMatrix { public float A, B, C, D, E, F; public FsMatrix(float a, float b, float c, float d, float e, float f) { A = a; B = b; C = c; D = d; E = e; F = f; } }
[StructLayout(LayoutKind.Sequential)] public struct FsRectF { public float Left, Top, Right, Bottom; }
[StructLayout(LayoutKind.Sequential)] public struct FsSizeF { public float Width, Height; }
[StructLayout(LayoutKind.Sequential)] public struct FsPointF { public float X, Y; public FsPointF(float x, float y) { X = x; Y = y; } }
[StructLayout(LayoutKind.Sequential)] public struct FsQuadPointsF { public float X1, Y1, X2, Y2, X3, Y3, X4, Y4; }

[StructLayout(LayoutKind.Sequential)]
public unsafe struct FpdfFileWrite
{
    public int Version;
    public delegate* unmanaged[Cdecl]<FpdfFileWrite*, byte*, uint, int> WriteBlock;
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct FpdfFileAccess
{
    public uint FileLen;
    public delegate* unmanaged[Cdecl]<IntPtr, uint, byte*, uint, int> GetBlock;
    public IntPtr Param;
}

/// <summary>P/Invoke declarations for PDFium (pdfium.dll from the bblanchon.PDFium.Win32 package).
/// PDFium is not thread-safe: every call goes through <see cref="Pdfium.Lock"/>.</summary>
public static unsafe class Native
{
    const string Dll = "pdfium";

    // ── library / document ──
    [DllImport(Dll)] public static extern void FPDF_InitLibrary();
    [DllImport(Dll)] public static extern IntPtr FPDF_CreateNewDocument();
    [DllImport(Dll)] public static extern IntPtr FPDF_LoadMemDocument64(IntPtr data, nuint size, byte* password);
    [DllImport(Dll)] public static extern uint FPDF_GetLastError();
    [DllImport(Dll)] public static extern void FPDF_CloseDocument(IntPtr doc);
    [DllImport(Dll)] public static extern int FPDF_GetPageCount(IntPtr doc);
    [DllImport(Dll)] public static extern int FPDF_GetPageSizeByIndexF(IntPtr doc, int index, out FsSizeF size);
    [DllImport(Dll)] public static extern int FPDF_SaveAsCopy(IntPtr doc, FpdfFileWrite* writer, uint flags);
    [DllImport(Dll)] public static extern uint FPDF_GetMetaText(IntPtr doc, byte* tag, char* buffer, uint buflen);
    [DllImport(Dll)] public static extern int FPDF_ImportPagesByIndex(IntPtr dest, IntPtr src, int* indices, uint length, int index);
    [DllImport(Dll)] public static extern int FPDF_MovePages(IntPtr doc, int* indices, uint length, int destIndex);
    [DllImport(Dll)] public static extern IntPtr FPDFPage_New(IntPtr doc, int index, double width, double height);
    [DllImport(Dll)] public static extern void FPDFPage_Delete(IntPtr doc, int index);
    [DllImport(Dll)] public static extern int FPDF_GetSecurityHandlerRevision(IntPtr doc);

    // ── bookmarks ──
    [DllImport(Dll)] public static extern IntPtr FPDFBookmark_GetFirstChild(IntPtr doc, IntPtr bookmark);
    [DllImport(Dll)] public static extern IntPtr FPDFBookmark_GetNextSibling(IntPtr doc, IntPtr bookmark);
    [DllImport(Dll)] public static extern uint FPDFBookmark_GetTitle(IntPtr bookmark, char* buffer, uint buflen);
    [DllImport(Dll)] public static extern IntPtr FPDFBookmark_GetDest(IntPtr doc, IntPtr bookmark);
    [DllImport(Dll)] public static extern IntPtr FPDFBookmark_GetAction(IntPtr bookmark);
    [DllImport(Dll)] public static extern IntPtr FPDFAction_GetDest(IntPtr doc, IntPtr action);
    [DllImport(Dll)] public static extern int FPDFDest_GetDestPageIndex(IntPtr doc, IntPtr dest);

    // ── pages / rendering ──
    [DllImport(Dll)] public static extern IntPtr FPDF_LoadPage(IntPtr doc, int index);
    [DllImport(Dll)] public static extern void FPDF_ClosePage(IntPtr page);
    [DllImport(Dll)] public static extern float FPDF_GetPageWidthF(IntPtr page);
    [DllImport(Dll)] public static extern float FPDF_GetPageHeightF(IntPtr page);
    [DllImport(Dll)] public static extern int FPDFPage_GetRotation(IntPtr page);
    [DllImport(Dll)] public static extern void FPDFPage_SetRotation(IntPtr page, int rotate);
    [DllImport(Dll)] public static extern int FPDF_DeviceToPage(IntPtr page, int startX, int startY, int sizeX, int sizeY, int rotate, int deviceX, int deviceY, out double pageX, out double pageY);
    [DllImport(Dll)] public static extern IntPtr FPDFBitmap_CreateEx(int width, int height, int format, IntPtr firstScan, int stride);
    [DllImport(Dll)] public static extern IntPtr FPDFBitmap_Create(int width, int height, int alpha);
    [DllImport(Dll)] public static extern int FPDFBitmap_FillRect(IntPtr bitmap, int left, int top, int width, int height, uint color);
    [DllImport(Dll)] public static extern void FPDFBitmap_Destroy(IntPtr bitmap);
    [DllImport(Dll)] public static extern IntPtr FPDFBitmap_GetBuffer(IntPtr bitmap);
    [DllImport(Dll)] public static extern int FPDFBitmap_GetWidth(IntPtr bitmap);
    [DllImport(Dll)] public static extern int FPDFBitmap_GetHeight(IntPtr bitmap);
    [DllImport(Dll)] public static extern int FPDFBitmap_GetStride(IntPtr bitmap);
    [DllImport(Dll)] public static extern int FPDFBitmap_GetFormat(IntPtr bitmap);
    [DllImport(Dll)] public static extern void FPDF_RenderPageBitmap(IntPtr bitmap, IntPtr page, int startX, int startY, int sizeX, int sizeY, int rotate, int flags);
    [DllImport(Dll)] public static extern void FPDF_RenderPageBitmapWithMatrix(IntPtr bitmap, IntPtr page, FsMatrix* matrix, FsRectF* clip, int flags);
    [DllImport(Dll)] public static extern int FPDFPage_Flatten(IntPtr page, int flag);

    // ── text page ──
    [DllImport(Dll)] public static extern IntPtr FPDFText_LoadPage(IntPtr page);
    [DllImport(Dll)] public static extern void FPDFText_ClosePage(IntPtr textPage);
    [DllImport(Dll)] public static extern int FPDFText_CountChars(IntPtr textPage);
    [DllImport(Dll)] public static extern uint FPDFText_GetUnicode(IntPtr textPage, int index);
    [DllImport(Dll)] public static extern int FPDFText_GetCharBox(IntPtr textPage, int index, out double left, out double right, out double bottom, out double top);
    [DllImport(Dll)] public static extern int FPDFText_GetLooseCharBox(IntPtr textPage, int index, out FsRectF rect);
    [DllImport(Dll)] public static extern int FPDFText_GetCharOrigin(IntPtr textPage, int index, out double x, out double y);
    [DllImport(Dll)] public static extern double FPDFText_GetFontSize(IntPtr textPage, int index);
    [DllImport(Dll)] public static extern uint FPDFText_GetFontInfo(IntPtr textPage, int index, byte* buffer, uint buflen, out int flags);
    [DllImport(Dll)] public static extern int FPDFText_GetFontWeight(IntPtr textPage, int index);
    [DllImport(Dll)] public static extern int FPDFText_GetFillColor(IntPtr textPage, int index, out uint r, out uint g, out uint b, out uint a);
    [DllImport(Dll)] public static extern IntPtr FPDFText_GetTextObject(IntPtr textPage, int index);
    [DllImport(Dll)] public static extern int FPDFText_GetCharIndexAtPos(IntPtr textPage, double x, double y, double xTolerance, double yTolerance);
    [DllImport(Dll)] public static extern int FPDFText_CountRects(IntPtr textPage, int start, int count);
    [DllImport(Dll)] public static extern int FPDFText_GetRect(IntPtr textPage, int index, out double left, out double top, out double right, out double bottom);
    [DllImport(Dll)] public static extern int FPDFText_GetText(IntPtr textPage, int start, int count, char* result);
    [DllImport(Dll)] public static extern int FPDFText_IsGenerated(IntPtr textPage, int index);
    [DllImport(Dll)] public static extern float FPDFText_GetCharAngle(IntPtr textPage, int index);

    // ── page objects ──
    [DllImport(Dll)] public static extern int FPDFPage_CountObjects(IntPtr page);
    [DllImport(Dll)] public static extern IntPtr FPDFPage_GetObject(IntPtr page, int index);
    [DllImport(Dll)] public static extern int FPDFPageObj_GetType(IntPtr obj);
    [DllImport(Dll)] public static extern int FPDFPageObj_GetBounds(IntPtr obj, out float left, out float bottom, out float right, out float top);
    [DllImport(Dll)] public static extern int FPDFPageObj_GetMatrix(IntPtr obj, out FsMatrix matrix);
    [DllImport(Dll)] public static extern int FPDFPageObj_SetMatrix(IntPtr obj, in FsMatrix matrix);
    [DllImport(Dll)] public static extern void FPDFPageObj_Transform(IntPtr obj, double a, double b, double c, double d, double e, double f);
    [DllImport(Dll)] public static extern int FPDFPage_RemoveObject(IntPtr page, IntPtr obj);
    [DllImport(Dll)] public static extern void FPDFPageObj_Destroy(IntPtr obj);
    [DllImport(Dll)] public static extern void FPDFPage_InsertObject(IntPtr page, IntPtr obj);
    [DllImport(Dll)] public static extern int FPDFPage_GenerateContent(IntPtr page);
    [DllImport(Dll)] public static extern int FPDFPageObj_SetFillColor(IntPtr obj, uint r, uint g, uint b, uint a);
    [DllImport(Dll)] public static extern int FPDFPageObj_GetFillColor(IntPtr obj, out uint r, out uint g, out uint b, out uint a);
    [DllImport(Dll)] public static extern int FPDFPageObj_SetStrokeColor(IntPtr obj, uint r, uint g, uint b, uint a);
    [DllImport(Dll)] public static extern int FPDFPageObj_SetStrokeWidth(IntPtr obj, float width);
    [DllImport(Dll)] public static extern int FPDFPageObj_SetLineCap(IntPtr obj, int cap);
    [DllImport(Dll)] public static extern int FPDFPageObj_SetLineJoin(IntPtr obj, int join);
    [DllImport(Dll)] public static extern IntPtr FPDFPageObj_CreateNewRect(float x, float y, float w, float h);
    [DllImport(Dll)] public static extern IntPtr FPDFPageObj_CreateNewPath(float x, float y);
    [DllImport(Dll)] public static extern int FPDFPath_MoveTo(IntPtr path, float x, float y);
    [DllImport(Dll)] public static extern int FPDFPath_LineTo(IntPtr path, float x, float y);
    [DllImport(Dll)] public static extern int FPDFPath_BezierTo(IntPtr path, float x1, float y1, float x2, float y2, float x3, float y3);
    [DllImport(Dll)] public static extern int FPDFPath_Close(IntPtr path);
    [DllImport(Dll)] public static extern int FPDFPath_SetDrawMode(IntPtr path, int fillMode, int stroke);

    // ── text objects and fonts ──
    [DllImport(Dll)] public static extern IntPtr FPDFPageObj_NewTextObj(IntPtr doc, byte* font, float size);
    [DllImport(Dll)] public static extern IntPtr FPDFPageObj_CreateTextObj(IntPtr doc, IntPtr font, float size);
    [DllImport(Dll)] public static extern IntPtr FPDFText_LoadFont(IntPtr doc, byte* data, uint size, int fontType, int cid);
    [DllImport(Dll)] public static extern IntPtr FPDFText_LoadStandardFont(IntPtr doc, byte* font);
    [DllImport(Dll)] public static extern void FPDFFont_Close(IntPtr font);
    [DllImport(Dll)] public static extern int FPDFText_SetText(IntPtr textObj, char* text);
    [DllImport(Dll)] public static extern int FPDFTextObj_GetFontSize(IntPtr textObj, out float size);
    [DllImport(Dll)] public static extern IntPtr FPDFTextObj_GetFont(IntPtr textObj);
    [DllImport(Dll)] public static extern uint FPDFTextObj_GetText(IntPtr textObj, IntPtr textPage, char* buffer, uint length);
    [DllImport(Dll)] public static extern int FPDFTextObj_GetTextRenderMode(IntPtr textObj);
    [DllImport(Dll)] public static extern int FPDFTextObj_SetTextRenderMode(IntPtr textObj, int mode);
    [DllImport(Dll)] public static extern nuint FPDFFont_GetBaseFontName(IntPtr font, byte* buffer, nuint length);
    [DllImport(Dll)] public static extern nuint FPDFFont_GetFamilyName(IntPtr font, byte* buffer, nuint length);
    [DllImport(Dll)] public static extern int FPDFFont_GetIsEmbedded(IntPtr font);
    [DllImport(Dll)] public static extern int FPDFFont_GetFontData(IntPtr font, byte* buffer, nuint buflen, out nuint outBuflen);
    [DllImport(Dll)] public static extern int FPDFFont_GetFlags(IntPtr font);
    [DllImport(Dll)] public static extern int FPDFFont_GetWeight(IntPtr font);
    [DllImport(Dll)] public static extern int FPDFFont_GetItalicAngle(IntPtr font, out int angle);

    // ── images ──
    [DllImport(Dll)] public static extern IntPtr FPDFPageObj_NewImageObj(IntPtr doc);
    [DllImport(Dll)] public static extern int FPDFImageObj_SetBitmap(IntPtr* pages, int count, IntPtr imageObj, IntPtr bitmap);
    [DllImport(Dll)] public static extern int FPDFImageObj_LoadJpegFileInline(IntPtr* pages, int count, IntPtr imageObj, FpdfFileAccess* file);
    [DllImport(Dll)] public static extern int FPDFImageObj_SetMatrix(IntPtr imageObj, double a, double b, double c, double d, double e, double f);
    [DllImport(Dll)] public static extern IntPtr FPDFImageObj_GetBitmap(IntPtr imageObj);
    [DllImport(Dll)] public static extern int FPDFImageObj_GetImagePixelSize(IntPtr imageObj, out uint width, out uint height);

    // ── annotations ──
    [DllImport(Dll)] public static extern IntPtr FPDFPage_CreateAnnot(IntPtr page, int subtype);
    [DllImport(Dll)] public static extern int FPDFPage_GetAnnotCount(IntPtr page);
    [DllImport(Dll)] public static extern IntPtr FPDFPage_GetAnnot(IntPtr page, int index);
    [DllImport(Dll)] public static extern int FPDFPage_GetAnnotIndex(IntPtr page, IntPtr annot);
    [DllImport(Dll)] public static extern void FPDFPage_CloseAnnot(IntPtr annot);
    [DllImport(Dll)] public static extern int FPDFPage_RemoveAnnot(IntPtr page, int index);
    [DllImport(Dll)] public static extern int FPDFAnnot_GetSubtype(IntPtr annot);
    [DllImport(Dll)] public static extern int FPDFAnnot_SetRect(IntPtr annot, in FsRectF rect);
    [DllImport(Dll)] public static extern int FPDFAnnot_GetRect(IntPtr annot, out FsRectF rect);
    [DllImport(Dll)] public static extern int FPDFAnnot_SetColor(IntPtr annot, int type, uint r, uint g, uint b, uint a);
    [DllImport(Dll)] public static extern int FPDFAnnot_GetColor(IntPtr annot, int type, out uint r, out uint g, out uint b, out uint a);
    [DllImport(Dll)] public static extern int FPDFAnnot_SetAP(IntPtr annot, int mode, char* value);
    [DllImport(Dll)] public static extern int FPDFAnnot_SetStringValue(IntPtr annot, byte* key, char* value);
    [DllImport(Dll)] public static extern uint FPDFAnnot_GetStringValue(IntPtr annot, byte* key, char* buffer, uint buflen);
    [DllImport(Dll)] public static extern int FPDFAnnot_HasKey(IntPtr annot, byte* key);
    [DllImport(Dll)] public static extern int FPDFAnnot_SetFlags(IntPtr annot, int flags);
    [DllImport(Dll)] public static extern int FPDFAnnot_GetFlags(IntPtr annot);
    [DllImport(Dll)] public static extern int FPDFAnnot_AppendAttachmentPoints(IntPtr annot, in FsQuadPointsF quad);
    [DllImport(Dll)] public static extern nuint FPDFAnnot_CountAttachmentPoints(IntPtr annot);
    [DllImport(Dll)] public static extern int FPDFAnnot_GetAttachmentPoints(IntPtr annot, nuint index, out FsQuadPointsF quad);
    [DllImport(Dll)] public static extern int FPDFAnnot_SetAttachmentPoints(IntPtr annot, nuint index, in FsQuadPointsF quad);
    [DllImport(Dll)] public static extern int FPDFAnnot_AddInkStroke(IntPtr annot, FsPointF* points, nuint count);
    [DllImport(Dll)] public static extern uint FPDFAnnot_GetInkListCount(IntPtr annot);
    [DllImport(Dll)] public static extern uint FPDFAnnot_GetInkListPath(IntPtr annot, uint pathIndex, FsPointF* buffer, uint length);
    [DllImport(Dll)] public static extern int FPDFAnnot_RemoveInkList(IntPtr annot);
    [DllImport(Dll)] public static extern int FPDFAnnot_SetBorder(IntPtr annot, float hRadius, float vRadius, float width);
    [DllImport(Dll)] public static extern int FPDFAnnot_AppendObject(IntPtr annot, IntPtr obj);
    [DllImport(Dll)] public static extern int FPDFAnnot_GetObjectCount(IntPtr annot);
}

/// <summary>Library start-up and the single lock that serializes all PDFium calls.</summary>
public static class Pdfium
{
    public static readonly object Lock = new();
    static bool started;

    public static void EnsureStarted()
    {
        lock (Lock)
        {
            if (started) return;
            Native.FPDF_InitLibrary();
            started = true;
        }
    }

    public const int RenderAnnot = 0x01, RenderLcdText = 0x02, RenderNoNativeText = 0x04, RenderGrayscale = 0x08,
                     RenderReverseByteOrder = 0x10, RenderPrinting = 0x800, RenderNoSmoothText = 0x1000;

    public static string ErrorText(uint code) => code switch
    {
        1 => "The file could not be read.",
        2 => "The file could not be opened or was not found.",
        3 => "This is not a PDF, or the PDF is damaged.",
        4 => "This PDF needs a password.",
        5 => "This PDF uses a security handler that is not supported.",
        6 => "A page could not be read.",
        _ => "The PDF could not be opened.",
    };

    /// <summary>Null-terminated byte string (Latin-1 / ASCII) for PDFium's byte-string arguments.</summary>
    public static byte[] Bytes(string s)
    {
        var b = new byte[s.Length + 1];
        for (int i = 0; i < s.Length; i++) b[i] = (byte)(s[i] < 256 ? s[i] : '?');
        return b;
    }
    /// <summary>UTF-8 null-terminated (passwords).</summary>
    public static byte[] Utf8Z(string s) { var b = System.Text.Encoding.UTF8.GetBytes(s); Array.Resize(ref b, b.Length + 1); return b; }
}
