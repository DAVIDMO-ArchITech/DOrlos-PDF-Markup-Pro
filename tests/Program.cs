using PdfMarkupPro.Pdf;

int pass = 0, fail = 0;
void Check(string name, bool ok, string detail = "")
{
    if (ok) pass++; else fail++;
    Console.WriteLine($"{(ok ? "PASS" : "FAIL")}  {name}{(detail.Length > 0 ? "  · " + detail : "")}");
}
string dir = Path.Combine(AppContext.BaseDirectory, "../../../../samples");
if (!Directory.Exists(dir)) dir = Path.Combine(Directory.GetCurrentDirectory(), "samples");
var arial = new PdfFontSpec { Key = "file:arial", Data = () => File.ReadAllBytes(@"C:\Windows\Fonts\arial.ttf") };
var helv = new PdfFontSpec { Key = "std:Helvetica", Standard = "Helvetica" };
PdfDoc.FontResolver = k => k.StartsWith("std:") ? new PdfFontSpec { Key = k, Standard = k[4..] } : arial;

int NonWhite(RenderedPage r, int x0, int y0, int w, int h)
{
    int n = 0;
    for (int y = y0; y < y0 + h; y++) for (int x = x0; x < x0 + w; x++)
    { int i = y * r.Stride + x * 4; if (r.Pixels[i] < 240 || r.Pixels[i + 1] < 240 || r.Pixels[i + 2] < 240) n++; }
    return n;
}
(byte B, byte G, byte R) Px(RenderedPage r, int x, int y) { int i = y * r.Stride + x * 4; return (r.Pixels[i], r.Pixels[i + 1], r.Pixels[i + 2]); }

foreach (var sample in new[] { "letter-truetype.pdf", "letter-type3.pdf" })
{
    Console.WriteLine($"── {sample}");
    var doc = PdfDoc.OpenFile(Path.Combine(dir, sample));
    Check("opens with 2 pages", doc.PageCount == 2);
    var g = doc.Geom(0);
    Check("page is Letter size", Math.Abs(g.Width - 612) < 1 && Math.Abs(g.Height - 792) < 1, $"{g.Width}x{g.Height}");
    var r = doc.Render(0, 1);
    Check("renders", NonWhite(r, 0, 0, r.Width, r.Height) > 1000);
    var text = doc.GetText(0).Text;
    Check("reads text", text.Contains("Invoice 2026-0412"), text.Length > 60 ? text[..60] : text);
    var hits = doc.Search("jane@example.com", false, false, false);
    Check("finds text on both pages", hits.Count == 2 && hits[0].Rects.Count > 0, $"{hits.Count} hits");
    var lines = doc.GetTextLines(0);
    var cust = lines.FirstOrDefault(l => l.Text.StartsWith("Customer"));
    Check("groups text into lines", cust != null, string.Join(" | ", lines.Take(4).Select(l => l.Text)));
    if (cust == null) continue;
    Check("knows the font", cust.Font.Length > 0, $"{cust.Font} {cust.Size:0.#}pt embedded={cust.First.Embedded}");

    // edit keeping the PDF's own font (only letters it already has)
    var newText = cust.Text.Replace("Jane Example", "Jane Exampel");
    var how = doc.ReplaceText(0, [cust], [newText], new PdfFontSpec { Key = "orig", UseOriginal = true, Fallback = arial }, cust.Size, cust.Argb);
    Check("edit text", doc.GetText(0).Text.Contains("Jane Exampel"), how.ToString());
    Check(sample.Contains("type3") ? "Type 3 page: covered instead of rewritten" : "TrueType page: kept the PDF's own font", how == (sample.Contains("type3") ? TextEditResult.Covered : TextEditResult.KeptOriginalFont));
    Check("nothing else on the page was lost", doc.GetText(0).Text.Contains("Invoice 2026-0412") && doc.GetText(0).Text.Contains("Monthly use") && doc.GetText(0).Text.Contains("Total due"));
    // edit with a standard font
    var total = doc.GetTextLines(0).First(l => l.Text.StartsWith("Total"));
    doc.ReplaceText(0, [total], ["Total due: $2,480.00 by March 3, 2026"], helv, total.Size, total.Argb);
    Check("edit with Helvetica", doc.GetText(0).Text.Contains("$2,480.00") && (sample.Contains("type3") || !doc.GetText(0).Text.Contains("$1,240.00")));
    // add text with a Windows font, two lines
    doc.AddText(0, 72, 700, ["Paid in full — thank you!", "Second line"], arial, 14, 0xFF16A34A, 18);
    var t2 = doc.GetText(0).Text;
    Check("add text with Arial (embedded)", t2.Contains("Paid in full") && t2.Contains("Second line"), t2.Length > 400 ? t2[^200..].Replace("\n"," / ") : t2);
    var added = doc.GetTextLines(0).FirstOrDefault(l => l.Text.StartsWith("Paid"));
    Check("added text sits where asked", added != null && Math.Abs(added.First.OY - 700) < 0.5 && Math.Abs(added.Bounds.X - 72) < 3, added == null ? "" : $"{added.Bounds}");

    // white-out
    doc.AddRect(0, new VRect(300, 300, 100, 50), 0xFFFFFFFF);
    // redaction of the email on page 1
    var email = doc.Search("jane@example.com", false, false, false).First(h => h.Page == 0);
    var areas = new Dictionary<int, List<VRect>> { [0] = email.Rects.Select(x => x.Inflate(1)).ToList() };
    var res = new RedactResult();
    try { res = doc.Redact(areas, 0xFF000000); Check("redaction rewrites the page", !sample.Contains("type3")); }
    catch (UnsafeEditException ux)
    {
        Check("Type 3 page: redaction refuses to rewrite and leaves the page untouched", sample.Contains("type3") && ux.Page == 0 && doc.GetText(0).Text.Contains("jane@example.com"));
        doc.RedactAsPicture(areas, 0xFF000000);
        Check("redact as picture removes all text from that page", doc.GetText(0).Text.Trim().Length == 0);
    }
    var t3 = doc.GetText(0).Text;
    Check("redaction removes the text", !t3.Contains("jane@example.com") && !t3.Contains("example.com"), $"removed {res.TextRemoved} chars");
    if (!sample.Contains("type3")) Check("redaction keeps the rest of the line", t3.Contains("Phone 555-0100"));
    var rr = doc.Render(0, 1);
    var bx = email.Rects[0];
    Check("redaction box is drawn", Px(rr, (int)(bx.X + bx.W / 2), (int)(bx.Y + bx.H / 2)).R < 30);

    // markups
    var inv = doc.Search("Invoice", true, false, false).FirstOrDefault(h => h.Page == 0) ?? new SearchHit(0, 0, 7, [new VRect(63, 47, 100, 18)], "");
    doc.AddMarkup(0, new Markup { Kind = MarkKind.Highlight, Quads = inv.Rects, Color = 0xFFFFD400, Opacity = 1, Contents = "check number", Author = "Tester" });
    doc.AddMarkup(0, new Markup { Kind = MarkKind.Rect, Rect = new VRect(80, 400, 120, 60), Color = 0xFFE5484D, Width = 3 });
    doc.AddMarkup(0, new Markup { Kind = MarkKind.Ellipse, Rect = new VRect(250, 400, 120, 60), Color = 0xFF2563EB, Width = 2, Fill = 0x402563EB });
    doc.AddMarkup(0, new Markup { Kind = MarkKind.Pen, Strokes = [[new(400, 420), new(420, 440), new(450, 430)]], Color = 0xFF16A34A, Width = 3 });
    doc.AddMarkup(0, new Markup { Kind = MarkKind.Arrow, Strokes = [[new(80, 520), new(220, 560)]], Color = 0xFFE5484D, Width = 2 });
    doc.AddMarkup(0, new Markup { Kind = MarkKind.Cloud, Rect = new VRect(300, 500, 150, 70), Color = 0xFFE5484D, Width = 2 });
    doc.AddMarkup(0, new Markup { Kind = MarkKind.Note, Rect = new VRect(500, 100, 20, 20), Color = 0xFFFFD400, Contents = "A sticky note" });
    doc.AddMarkup(0, new Markup { Kind = MarkKind.Stamp, Rect = new VRect(380, 600, 180, 60), Color = 0xFF16A34A, Text = "APPROVED", SubText = "Tester · 2026-12-13" });
    doc.AddMarkup(0, new Markup { Kind = MarkKind.TextBox, Rect = new VRect(80, 620, 200, 50), Color = 0xFF111111, Width = 1, Text = "Text box line 1\nline 2", FontSize = 12, FontKey = "std:Helvetica" });
    doc.AddMarkup(0, new Markup { Kind = MarkKind.Underline, Quads = doc.Search("Phone", true, false, false).FirstOrDefault(h => h.Page == 0)?.Rects ?? [new VRect(72, 110, 60, 12)], Color = 0xFF2563EB });
    var annots = doc.GetAnnots(0);
    Check("10 markups added", annots.Count == 10, string.Join(", ", annots.Select(a => a.Type)));
    Check("markups remember what they are", annots.Count(a => a.Mine != null) == 10);
    var rm = doc.Render(0, 1);
    var hl = inv.Rects[0];
    var hp = Px(rm, (int)(hl.X + 2), (int)(hl.Y + hl.H / 2));
    Check("highlight is drawn", NonWhite(rm, (int)hl.X, (int)hl.Y, (int)hl.W, (int)hl.H) > hl.W * hl.H * 0.5, $"pixel {hp}");
    Check("rectangle is drawn", Px(rm, 80, 430).R > 150 && Px(rm, 80, 430).G < 120, $"{Px(rm, 80, 430)}");
    Check("stamp is drawn", NonWhite(rm, 390, 610, 160, 40) > 300);
    Check("text box is drawn", NonWhite(rm, 82, 622, 100, 30) > 50);
    var rect = annots.First(a => a.Mine?.Kind == MarkKind.Rect);
    doc.MoveAnnot(0, rect.Index, 50, 20);
    var moved = doc.GetAnnots(0).First(a => a.Mine?.Kind == MarkKind.Rect);
    Check("move a markup", Math.Abs(moved.Rect.X - rect.Rect.X - 50) < 0.5 && Math.Abs(moved.Rect.Y - rect.Rect.Y - 20) < 0.5, $"{rect.Rect} → {moved.Rect}");

    // undo / redo
    int before = doc.GetAnnots(0).Count;
    doc.DeleteAnnots(0, [0]);
    Check("delete a markup", doc.GetAnnots(0).Count == before - 1);
    doc.Undo();
    Check("undo brings it back", doc.GetAnnots(0).Count == before);
    doc.Redo();
    Check("redo deletes it again", doc.GetAnnots(0).Count == before - 1);
    doc.Undo();

    // save and reopen
    var bytes = doc.SaveToBytes();
    var re = PdfDoc.Open(bytes);
    Check("saved file reopens with markups", re.GetAnnots(0).Count == before);
    Check("saved file keeps edits", sample.Contains("type3") ? !re.GetText(0).Text.Contains("jane@example.com") : re.GetText(0).Text.Contains("Jane Exampel") && re.GetText(0).Text.Contains("Paid in full") && !re.GetText(0).Text.Contains("jane@example.com"));
    Check("page 2 untouched", re.GetText(1).Text.Contains("jane@example.com"));
    re.Dispose();

    // pages
    doc.RotatePages([1], 1);
    Check("turn page", doc.Geom(1).Rotation == 1 && Math.Abs(doc.Geom(1).Width - 792) < 1);
    var g1 = doc.Geom(1);
    var (px1, py1) = g1.ToPage(100, 50); var (vx1, vy1) = g1.ToView(px1, py1);
    Check("rotated page maps both ways", Math.Abs(vx1 - 100) < 0.01 && Math.Abs(vy1 - 50) < 0.01);
    try { doc.AddText(1, 72, 72, ["Upright on a turned page"], arial, 18, 0xFF000000, 20); } catch (UnsafeEditException) { Console.WriteLine("VERIFY: " + PdfDoc.LastVerifyProblem); throw; }
    var up = doc.GetTextLines(1).FirstOrDefault(l => l.Text.StartsWith("Upright"));
    Check("text on a turned page reads upright", up != null && Math.Abs(up.First.DirX - 1) < 0.01, up == null ? "" : $"dir {up.First.DirX:0.00},{up.First.DirY:0.00}");
    doc.InsertBlankPage(2, 612, 792);
    Check("insert blank page", doc.PageCount == 3);
    doc.MovePages([2], 0);
    Check("move page", doc.GetText(0).Text.Trim().Length == 0 && doc.GetObjects(0).Count == 0 && doc.GetObjects(1).Count > 0);
    var ex = PdfDoc.Open(doc.ExtractPages([1]));
    Check("extract a page", ex.PageCount == 1 && ex.GetObjects(0).Count == doc.GetObjects(1).Count);
    doc.DeletePages([0]);
    Check("delete page", doc.PageCount == 2);
    var other = PdfDoc.Open(bytes);
    doc.InsertPagesFrom(other, 2);
    Check("insert pages from another PDF", doc.PageCount == 4);
    // pictures
    var px = new byte[64 * 64 * 4];
    for (int i = 0; i < px.Length; i += 4) { px[i] = 255; px[i + 1] = 80; px[i + 2] = 20; px[i + 3] = 255; }
    doc.AddImage(0, new VRect(400, 680, 64, 64), new ImageData { Bgra = px, Width = 64, Height = 64 });
    var ri = doc.Render(0, 1);
    var ip = Px(ri, 432, 712);
    Check("add picture", ip.B > 200 && ip.R < 60, $"{ip}");
    bool Small(ObjInfo o) => o.Kind == ObjKind.Image && o.Bounds.W < 200;
    var imgObj = doc.GetObjects(0).Single(Small);
    doc.MoveObjects(0, [imgObj.Index], -100, 0);
    var mv = doc.GetObjects(0).Single(Small);
    Check("move picture", Math.Abs(mv.Bounds.X - 300) < 1, $"{mv.Bounds}");
    doc.ResizeObject(0, mv.Index, mv.Bounds, new VRect(300, 680, 128, 32));
    var rs = doc.GetObjects(0).Single(Small);
    Check("resize picture", Math.Abs(rs.Bounds.W - 128) < 1 && Math.Abs(rs.Bounds.H - 32) < 1, $"{rs.Bounds}");
    // image redaction clears pixels
    doc.Redact(new Dictionary<int, List<VRect>> { [0] = [new VRect(300, 680, 40, 32)] }, 0xFFFFFFFF);
    var rr2 = doc.Render(0, 1);
    var cp = Px(rr2, 320, 696);
    Check("redaction clears picture pixels", cp.R > 240 && cp.G > 240 && cp.B > 240, $"{cp}");
    // icon markup: drawn from glyph outline paths, no font embedded
    PdfDoc.GlyphResolver = (key, text) => ([new PathOp(PathVerb.Move, 0, 0), new PathOp(PathVerb.Line, 100, 0), new PathOp(PathVerb.Line, 100, 100), new PathOp(PathVerb.Line, 0, 100), new PathOp(PathVerb.Close)], new VRect(0, 0, 100, 100));
    doc.AddMarkup(0, new Markup { Kind = MarkKind.Icon, Rect = new VRect(450, 120, 40, 40), Color = 0xFF16A34A, FontKey = "icon:test", Text = "x" });
    var ric = doc.Render(0, 1);
    var icp = Px(ric, 470, 140);
    Check("icon markup is drawn", icp.G > 120 && icp.R < 60, $"{icp}");
    Check("icon markup is a stamp", doc.GetAnnots(0).Any(a => a.Mine?.Kind == MarkKind.Icon));
    // invisible OCR text: searchable but not visible
    doc.InsertBlankPage(doc.PageCount, 612, 792);
    int ocrPage = doc.PageCount - 1;
    doc.AddInvisibleText(ocrPage, [("Scanned", new VRect(72, 100, 80, 14)), ("receipt", new VRect(160, 100, 70, 14))], new PdfFontSpec { Key = "std:Helvetica", Standard = "Helvetica" });
    Check("OCR text layer is searchable", doc.GetText(ocrPage).Text.Contains("Scanned") && doc.Search("receipt", false, false, false).Any(h => h.Page == ocrPage));
    var rocr = doc.Render(ocrPage, 1);
    Check("OCR text layer is invisible", NonWhite(rocr, 0, 0, rocr.Width, rocr.Height) == 0);
    var ow = doc.Search("receipt", false, false, false).First(h => h.Page == ocrPage).Rects[0];
    Check("OCR word sits over its box", Math.Abs(ow.X - 160) < 4 && Math.Abs(ow.W - 70) < 6, $"{ow}");
    doc.DeletePages([ocrPage]);
    var save = Path.Combine(Path.GetTempPath(), "markup-test-" + sample);
    doc.SaveAs(save);
    Check("save to file", File.Exists(save) && PdfDoc.OpenFile(save).PageCount == 4);
    File.Copy(save, Path.Combine(dir, "..", "out-" + sample), true);
    doc.Dispose();
}
Console.WriteLine($"\n{pass} passed, {fail} failed");
return fail == 0 ? 0 : 1;
