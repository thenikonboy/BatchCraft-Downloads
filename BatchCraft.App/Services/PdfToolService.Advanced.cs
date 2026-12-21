using System.Globalization;
using System.IO;
using PDFtoImage;
using PdfSharp.Drawing;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;
using SkiaSharp;

namespace BatchCraft.App.Services;

public enum OverlayAnnotationKind
{
    SignatureOrImage,
    TextStamp,
    TrueRedaction
}

public sealed class PdfOverlayAnnotation
{
    public int PageIndex { get; set; }
    public OverlayAnnotationKind Kind { get; set; }
    /// <summary>Normalized 0..1 coordinates relative to visual page bounds</summary>
    public double NormX { get; set; }
    public double NormY { get; set; }
    public double NormW { get; set; }
    public double NormH { get; set; }
    public byte[]? ImagePngBytes { get; set; }
    public string Text { get; set; } = string.Empty;
    public string ColorHex { get; set; } = "#000000";
    public double FontSizePt { get; set; } = 14;
}

public sealed class PdfLayoutOptions
{
    public int NUpPagesPerSheet { get; set; } = 1; // 1 = Normalize to A4, 2 = 2-in-1, 4 = 4-in-1
    public bool AutoCropMargins { get; set; }
    public bool DrawCellBorders { get; set; }
    public double MarginMm { get; set; } = 10;
    public bool ForcePortrait { get; set; }
}

public sealed class WorkflowRecipeOptions
{
    public bool NormalizeToA4 { get; set; }
    public bool AutoCropMargins { get; set; }
    public bool ApplyWatermarkOrStamp { get; set; }
    public WatermarkOptions? Watermark { get; set; }
    public bool AddPageNumbers { get; set; }
    public string PageNumberFormat { get; set; } = "หน้า {page} / {total}";
    public PageBorderStyle PageBorder { get; set; } = PageBorderStyle.None;
    public bool CleanMetadata { get; set; }
    public bool CompressPdf { get; set; }
    public CompressPreset CompressPreset { get; set; } = CompressPreset.Balanced;
    public bool Grayscale { get; set; }
    public bool ProtectWithPassword { get; set; }
    public string Password { get; set; } = string.Empty;
}

public sealed partial class PdfToolService
{
    public static string GetThaiBuddhistDateString(DateTime? date = null)
    {
        var d = date ?? DateTime.Now;
        var beYear = d.Year >= 2400 ? d.Year : d.Year + 543;
        return $"วันที่ {d:dd/MM}/{beYear}";
    }

    /// <summary>
    /// ตัดพื้นหลังสีขาว/กระดาษออกจากภาพถ่ายลายเซ็นหรือตราประทับ ให้เป็น PNG พื้นใสอัตโนมัติ
    /// </summary>
    public static byte[] RemoveWhiteBackgroundToPng(string imagePath, byte whiteThreshold = 232)
    {
        using var src = SKBitmap.Decode(imagePath)
            ?? throw new InvalidDataException($"Cannot decode signature image: {Path.GetFileName(imagePath)}");
        return RemoveWhiteBackgroundFromBitmap(src, whiteThreshold);
    }

    public static byte[] RemoveWhiteBackgroundFromBitmap(SKBitmap src, byte whiteThreshold = 232)
    {
        using var dst = new SKBitmap(src.Width, src.Height, SKColorType.Bgra8888, SKAlphaType.Unpremul);
        var featherFloor = Math.Max(0, whiteThreshold - 32);

        for (var y = 0; y < src.Height; y++)
        {
            for (var x = 0; x < src.Width; x++)
            {
                var c = src.GetPixel(x, y);
                if (c.Alpha == 0)
                {
                    dst.SetPixel(x, y, SKColors.Transparent);
                    continue;
                }

                var minChannel = Math.Min(c.Red, Math.Min(c.Green, c.Blue));
                var lum = (int)(0.299 * c.Red + 0.587 * c.Green + 0.114 * c.Blue);
                var whiteness = (minChannel + lum) / 2;

                if (whiteness >= whiteThreshold)
                {
                    dst.SetPixel(x, y, SKColors.Transparent);
                }
                else if (whiteness > featherFloor)
                {
                    var factor = (whiteThreshold - whiteness) / (double)(whiteThreshold - featherFloor);
                    var alpha = (byte)Math.Clamp((int)Math.Round(c.Alpha * factor), 0, 255);
                    dst.SetPixel(x, y, new SKColor(c.Red, c.Green, c.Blue, alpha));
                }
                else
                {
                    dst.SetPixel(x, y, c);
                }
            }
        }

        using var img = SKImage.FromBitmap(dst);
        using var data = img.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    /// <summary>
    /// ฝังลายเซ็นอิเล็กทรอนิกส์ ข้อความวันที่ และทำ True PDF Redaction (เผาทับพิกเซลถาวรสำหรับหน้าที่มีการคาดดำ)
    /// </summary>
    public Task<int> ApplySignaturesAndRedactionsAsync(
        string inputPdf,
        string outputPdf,
        IReadOnlyList<PdfOverlayAnnotation> annotations,
        IProgress<ToolProgress>? progress = null,
        CancellationToken ct = default) => Task.Run(() =>
    {
        using var input = PdfReader.Open(inputPdf, PdfDocumentOpenMode.Import);
        var pageCount = input.PageCount;
        if (pageCount == 0) throw new InvalidDataException("The PDF has no readable pages.");

        var outputDir = Path.GetDirectoryName(outputPdf);
        if (!string.IsNullOrWhiteSpace(outputDir)) Directory.CreateDirectory(outputDir);

        var byPage = annotations
            .Where(a => a.PageIndex >= 0 && a.PageIndex < pageCount)
            .GroupBy(a => a.PageIndex)
            .ToDictionary(g => g.Key, g => g.ToList());

        var rasterOpts = new RenderOptions(Dpi: 220);
        using var outputDoc = new PdfDocument();

        for (var i = 0; i < pageCount; i++)
        {
            ct.ThrowIfCancellationRequested();
            byPage.TryGetValue(i, out var pageAnns);
            var hasTrueRedaction = pageAnns?.Any(a => a.Kind == OverlayAnnotationKind.TrueRedaction) == true;

            if (hasTrueRedaction && pageAnns is not null)
            {
                // TRUE REDACTION: Rasterize page + burn redaction boxes & overlays directly into pixels so hidden text cannot be copied!
                var srcPage = input.Pages[i];
                var swapped = srcPage.Rotate is 90 or 270;
                var pageW = swapped ? srcPage.Height.Point : srcPage.Width.Point;
                var pageH = swapped ? srcPage.Width.Point : srcPage.Height.Point;

                using var fs = File.OpenRead(inputPdf);
#pragma warning disable CA1416
                using var bitmap = Conversion.ToImage(fs, page: i, options: rasterOpts);
#pragma warning restore CA1416
                using (var canvas = new SKCanvas(bitmap))
                {
                    foreach (var ann in pageAnns)
                    {
                        var rx = (float)(ann.NormX * bitmap.Width);
                        var ry = (float)(ann.NormY * bitmap.Height);
                        var rw = Math.Max(4f, (float)(ann.NormW * bitmap.Width));
                        var rh = Math.Max(4f, (float)(ann.NormH * bitmap.Height));

                        if (ann.Kind == OverlayAnnotationKind.TrueRedaction)
                        {
                            var skCol = SKColor.TryParse(ann.ColorHex, out var parsed) ? parsed : SKColors.Black;
                            using var redactPaint = new SKPaint { Color = skCol.WithAlpha(255), Style = SKPaintStyle.Fill, IsAntialias = false };
                            canvas.DrawRect(rx, ry, rw, rh, redactPaint);
                        }
                        else if (ann.Kind == OverlayAnnotationKind.SignatureOrImage && ann.ImagePngBytes is { Length: > 0 })
                        {
                            using var sigBmp = SKBitmap.Decode(ann.ImagePngBytes);
                            if (sigBmp is not null)
                            {
                                using var sigImg = SKImage.FromBitmap(sigBmp);
                                canvas.DrawImage(sigImg, new SKRect(rx, ry, rx + rw, ry + rh), new SKSamplingOptions(SKFilterMode.Linear));
                            }
                        }
                        else if (ann.Kind == OverlayAnnotationKind.TextStamp && !string.IsNullOrWhiteSpace(ann.Text))
                        {
                            var skCol = SKColor.TryParse(ann.ColorHex, out var parsed) ? parsed : new SKColor(30, 58, 138);
                            using var tf = SKTypeface.FromFamilyName("Segoe UI", SKFontStyle.Bold);
                            using var skFont = new SKFont(tf, Math.Max(14f, rh * 0.68f));
                            using var txtPaint = new SKPaint { Color = skCol, IsAntialias = true };
                            canvas.DrawText(ann.Text, rx + 2, ry + rh * 0.78f, SKTextAlign.Left, skFont, txtPaint);
                        }
                    }
                }

                using var flatImg = SKImage.FromBitmap(bitmap);
                using var jpegData = flatImg.Encode(SKEncodedImageFormat.Jpeg, 88);
                using var ms = new MemoryStream(jpegData.ToArray());
                using var xImg = XImage.FromStream(ms);

                var outPage = outputDoc.AddPage();
                outPage.Width = XUnit.FromPoint(pageW);
                outPage.Height = XUnit.FromPoint(pageH);
                using var gfx = XGraphics.FromPdfPage(outPage);
                gfx.DrawImage(xImg, 0, 0, pageW, pageH);
            }
            else
            {
                // Preserve crisp original vector PDF page and append signature/text overlays
                var newPage = outputDoc.AddPage(input.Pages[i]);
                if (pageAnns is { Count: > 0 })
                {
                    using var gfx = XGraphics.FromPdfPage(newPage, XGraphicsPdfPageOptions.Append);
                    var pageW = newPage.Width.Point;
                    var pageH = newPage.Height.Point;

                    foreach (var ann in pageAnns)
                    {
                        var x = ann.NormX * pageW;
                        var y = ann.NormY * pageH;
                        var w = Math.Max(8, ann.NormW * pageW);
                        var h = Math.Max(8, ann.NormH * pageH);

                        if (ann.Kind == OverlayAnnotationKind.SignatureOrImage && ann.ImagePngBytes is { Length: > 0 })
                        {
                            using var ms = new MemoryStream(ann.ImagePngBytes);
                            using var xImg = XImage.FromStream(ms);
                            gfx.DrawImage(xImg, x, y, w, h);
                        }
                        else if (ann.Kind == OverlayAnnotationKind.TextStamp && !string.IsNullOrWhiteSpace(ann.Text))
                        {
                            var col = ParseXColorHex(ann.ColorHex, XColors.MidnightBlue);
                            var font = new XFont("Segoe UI", Math.Clamp(ann.FontSizePt > 0 ? ann.FontSizePt : h * 0.65, 8, 72), XFontStyleEx.Bold);
                            gfx.DrawString(ann.Text, font, new XSolidBrush(col), x, y + h * 0.78);
                        }
                    }
                }
            }

            progress?.Report(new ToolProgress(i + 1, pageCount));
        }

        outputDoc.Save(outputPdf);
        return pageCount;
    }, ct);

    /// <summary>
    /// ปรับทุกหน้าให้เป็น A4 มาตรฐานเท่ากันทั้งเล่ม, ตัดขอบขาว/ขอบดำสแกนอัตโนมัติ (Auto-Crop), หรือเรียง 2-in-1 / 4-in-1 (N-up)
    /// </summary>
    public Task<int> NormalizeAndLayoutPdfAsync(
        string inputPdf,
        string outputPdf,
        PdfLayoutOptions options,
        IProgress<ToolProgress>? progress = null,
        CancellationToken ct = default) => Task.Run(() =>
    {
        using var inputMeta = PdfReader.Open(inputPdf, PdfDocumentOpenMode.Import);
        var srcCount = inputMeta.PageCount;
        if (srcCount == 0) throw new InvalidDataException("The PDF has no readable pages.");

        var outputDir = Path.GetDirectoryName(outputPdf);
        if (!string.IsNullOrWhiteSpace(outputDir)) Directory.CreateDirectory(outputDir);

        var nUp = options.NUpPagesPerSheet is 2 or 4 ? options.NUpPagesPerSheet : 1;
        var marginPt = XUnit.FromMillimeter(Math.Clamp(options.MarginMm, 0, 30)).Point;
        var sheetCount = (int)Math.Ceiling(srcCount / (double)nUp);

        using var outputDoc = new PdfDocument();
        using var pdfForm = !options.AutoCropMargins ? XPdfForm.FromFile(inputPdf) : null;
        var cropRenderOpts = new RenderOptions(Dpi: 185);

        for (var sheetIdx = 0; sheetIdx < sheetCount; sheetIdx++)
        {
            ct.ThrowIfCancellationRequested();
            var startSrc = sheetIdx * nUp;
            var firstPage = inputMeta.Pages[startSrc];
            var firstLandscape = (firstPage.Rotate is 90 or 270 ? firstPage.Height.Point : firstPage.Width.Point) >
                                 (firstPage.Rotate is 90 or 270 ? firstPage.Width.Point : firstPage.Height.Point);

            // N-up 2-in-1 looks best on A4 Landscape (side-by-side) unless forced portrait; 4-in-1 matches first page or portrait
            var useLandscape = !options.ForcePortrait && (nUp == 2 || (nUp == 1 && firstLandscape));
            var outPage = outputDoc.AddPage();
            outPage.Width = XUnit.FromMillimeter(useLandscape ? 297 : 210);
            outPage.Height = XUnit.FromMillimeter(useLandscape ? 210 : 297);

            using var gfx = XGraphics.FromPdfPage(outPage);
            var availW = Math.Max(40, outPage.Width.Point - 2 * marginPt);
            var availH = Math.Max(40, outPage.Height.Point - 2 * marginPt);

            var (cols, rows) = nUp switch
            {
                2 => useLandscape ? (2, 1) : (1, 2),
                4 => (2, 2),
                _ => (1, 1)
            };

            var gap = nUp > 1 ? 10.0 : 0.0;
            var cellW = (availW - gap * (cols - 1)) / cols;
            var cellH = (availH - gap * (rows - 1)) / rows;
            var borderPen = new XPen(XColor.FromArgb(110, 148, 163, 184), 0.65);

            for (var slot = 0; slot < nUp; slot++)
            {
                var srcIdx = startSrc + slot;
                if (srcIdx >= srcCount) break;

                var col = slot % cols;
                var row = slot / cols;
                var cellX = marginPt + col * (cellW + gap);
                var cellY = marginPt + row * (cellH + gap);

                if (options.AutoCropMargins)
                {
                    using var fs = File.OpenRead(inputPdf);
#pragma warning disable CA1416
                    using var rawBmp = Conversion.ToImage(fs, page: srcIdx, options: cropRenderOpts);
#pragma warning restore CA1416
                    using var croppedBmp = AutoCropScannerBitmap(rawBmp);
                    using var skImg = SKImage.FromBitmap(croppedBmp);
                    using var jpeg = skImg.Encode(SKEncodedImageFormat.Jpeg, 86);
                    using var ms = new MemoryStream(jpeg.ToArray());
                    using var xImg = XImage.FromStream(ms);

                    DrawFittedXImage(gfx, xImg, cellX, cellY, cellW, cellH);
                }
                else if (pdfForm is not null)
                {
                    pdfForm.PageNumber = srcIdx + 1;
                    DrawFittedXImage(gfx, pdfForm, cellX, cellY, cellW, cellH);
                }

                if (options.DrawCellBorders && nUp > 1)
                    gfx.DrawRectangle(borderPen, cellX, cellY, cellW, cellH);
            }

            progress?.Report(new ToolProgress(sheetIdx + 1, sheetCount));
        }

        var finalPages = outputDoc.PageCount;
        outputDoc.Save(outputPdf);
        return finalPages;
    }, ct);

    /// <summary>
    /// รันสูตรลัดคลิกเดียวจบ (One-Click Workflow Recipe) ต่อเนื่องหลายขั้นตอนอัตโนมัติในครั้งเดียว
    /// </summary>
    public Task<int> RunWorkflowRecipeAsync(
        IReadOnlyList<string> inputPdfs,
        string outputFolder,
        WorkflowRecipeOptions recipe,
        Func<string, string>? resolveDestinationPath = null,
        IProgress<ToolProgress>? progress = null,
        CancellationToken ct = default) => Task.Run(async () =>
    {
        if (inputPdfs.Count == 0) throw new InvalidOperationException("Add at least one PDF file.");
        Directory.CreateDirectory(outputFolder);

        var tempDir = Path.Combine(Path.GetTempPath(), "BatchCraft", "Recipes", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);

        try
        {
            var completed = 0;
            foreach (var srcPdf in inputPdfs)
            {
                ct.ThrowIfCancellationRequested();
                var currentPath = srcPdf;
                var stepCounter = 0;

                string NextStagePath() => Path.Combine(tempDir, $"{completed}_{++stepCounter}.pdf");

                if (recipe.NormalizeToA4 || recipe.AutoCropMargins)
                {
                    var next = NextStagePath();
                    await NormalizeAndLayoutPdfAsync(currentPath, next, new PdfLayoutOptions
                    {
                        NUpPagesPerSheet = 1,
                        AutoCropMargins = recipe.AutoCropMargins,
                        MarginMm = 8
                    }, null, ct);
                    currentPath = next;
                }

                if (recipe.ApplyWatermarkOrStamp && recipe.Watermark is not null)
                {
                    var next = NextStagePath();
                    await WatermarkPdfAsync(currentPath, next, recipe.Watermark, null, ct);
                    currentPath = next;
                }

                if (recipe.AddPageNumbers || recipe.PageBorder != PageBorderStyle.None)
                {
                    var next = NextStagePath();
                    var fmt = recipe.AddPageNumbers ? recipe.PageNumberFormat : " ";
                    await AddPageNumbersAsync(currentPath, next, PageNumberPosition.BottomCenter, fmt, 1, false, 10.5, 11, null, null, ct, recipe.PageBorder);
                    currentPath = next;
                }

                if (recipe.CleanMetadata)
                {
                    var next = NextStagePath();
                    await UpdateMetadataAsync(currentPath, next, cleanAll: true, progress: null, ct: ct);
                    currentPath = next;
                }

                if (recipe.CompressPdf || recipe.Grayscale)
                {
                    var next = NextStagePath();
                    var preset = recipe.CompressPdf ? recipe.CompressPreset : CompressPreset.HighQuality;
                    await CompressPdfAsync(currentPath, next, preset, recipe.Grayscale, null, ct);
                    currentPath = next;
                }

                if (recipe.ProtectWithPassword && !string.IsNullOrWhiteSpace(recipe.Password))
                {
                    var next = NextStagePath();
                    await ProtectPdfAsync(currentPath, next, recipe.Password, recipe.Password, allowPrint: true, allowCopy: false, allowModify: false, null, ct);
                    currentPath = next;
                }

                var defaultDest = Path.Combine(outputFolder, $"{Path.GetFileNameWithoutExtension(srcPdf)}-workflow.pdf");
                var finalDest = resolveDestinationPath != null ? resolveDestinationPath(defaultDest) : defaultDest;
                var destDir = Path.GetDirectoryName(finalDest);
                if (!string.IsNullOrWhiteSpace(destDir)) Directory.CreateDirectory(destDir);

                File.Copy(currentPath, finalDest, overwrite: true);
                completed++;
                progress?.Report(new ToolProgress(completed, inputPdfs.Count));
            }
            return completed;
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }, ct);

    // === INTERNAL DRAWING HELPERS FOR TILED WATERMARKS, RUBBER STAMPS & BORDERS ===

    private static void DrawWatermarkOnPage(
        XGraphics gfx,
        double pageW,
        double pageH,
        WatermarkOptions options,
        byte[]? preparedImagePng)
    {
        if (options.IsTiledPattern)
        {
            var stepX = Math.Clamp(options.TileSpacingPt, 100, 380);
            var stepY = stepX * 0.82;
            var row = 0;
            for (var y = 45.0; y < pageH + stepY * 0.4; y += stepY, row++)
            {
                var offsetX = (row % 2 == 1) ? stepX * 0.5 : 0;
                for (var x = 55.0 + offsetX; x < pageW + stepX * 0.4; x += stepX)
                {
                    DrawSingleWatermarkUnit(gfx, pageW, pageH, x, y, options, preparedImagePng, isTileUnit: true);
                }
            }
            return;
        }

        var (estW, estH) = EstimateWatermarkBox(gfx, pageW, options, preparedImagePng);
        var (cx, cy) = GetWatermarkCenterPoint(pageW, pageH, estW, estH, options.Position);
        DrawSingleWatermarkUnit(gfx, pageW, pageH, cx, cy, options, preparedImagePng, isTileUnit: false);
    }

    private static (double W, double H) EstimateWatermarkBox(XGraphics gfx, double pageW, WatermarkOptions options, byte[]? preparedImagePng)
    {
        if (options.IsImageWatermark && preparedImagePng is not null)
        {
            using var ms = new MemoryStream(preparedImagePng);
            using var img = XImage.FromStream(ms);
            var w = pageW * (Math.Clamp(options.ImageScalePercent, 5, 100) / 100.0);
            var ratio = img.PointWidth > 0 ? img.PointHeight / img.PointWidth : 1.0;
            return (w, w * ratio);
        }
        if (options.StampStyle == StampStyle.CircularSeal)
        {
            var d = Math.Clamp(options.FontSize * 3.1, 86, 260);
            return (d, d);
        }
        var font = new XFont("Segoe UI", Math.Clamp(options.FontSize, 8, 160), XFontStyleEx.Bold);
        var sz = gfx.MeasureString(string.IsNullOrWhiteSpace(options.Text) ? "STAMP" : options.Text, font);
        return options.StampStyle switch
        {
            StampStyle.FramedDoubleBox => (sz.Width + 36, sz.Height + 22),
            StampStyle.OfficialCertifiedWithDate => (Math.Max(sz.Width + 44, 185), sz.Height + 58),
            _ => (sz.Width, sz.Height)
        };
    }

    private static void DrawSingleWatermarkUnit(
        XGraphics gfx,
        double pageW,
        double pageH,
        double cx,
        double cy,
        WatermarkOptions options,
        byte[]? preparedImagePng,
        bool isTileUnit)
    {
        var state = gfx.Save();
        gfx.TranslateTransform(cx, cy);
        gfx.RotateTransform(-options.AngleDegrees);

        if (options.IsImageWatermark && preparedImagePng is not null)
        {
            using var ms = new MemoryStream(preparedImagePng);
            using var img = XImage.FromStream(ms);
            var scalePct = isTileUnit ? Math.Min(options.ImageScalePercent, 26) : options.ImageScalePercent;
            var targetW = pageW * (Math.Clamp(scalePct, 5, 100) / 100.0);
            var ratio = img.PointWidth > 0 ? img.PointHeight / img.PointWidth : 1.0;
            var targetH = targetW * ratio;
            gfx.DrawImage(img, -targetW / 2.0, -targetH / 2.0, targetW, targetH);
        }
        else if (options.StampStyle != StampStyle.None)
        {
            DrawRubberStamp(gfx, options, isTileUnit);
        }
        else if (!string.IsNullOrWhiteSpace(options.Text))
        {
            var fSize = isTileUnit ? Math.Min(options.FontSize, 30) : options.FontSize;
            var font = new XFont("Segoe UI", Math.Clamp(fSize, 8, 160), XFontStyleEx.Bold);
            var size = gfx.MeasureString(options.Text, font);
            var alpha = (int)(Math.Clamp(options.Opacity, 0.05, 1.0) * 255);
            var brush = new XSolidBrush(XColor.FromArgb(alpha, options.Color.R, options.Color.G, options.Color.B));
            gfx.DrawString(options.Text, font, brush, -size.Width / 2.0, size.Height / 4.0);
        }

        gfx.Restore(state);
    }

    private static void DrawRubberStamp(XGraphics gfx, WatermarkOptions options, bool compact)
    {
        var label = string.IsNullOrWhiteSpace(options.Text) ? "สำเนาถูกต้อง" : options.Text.Trim();
        var alpha = (int)(Math.Clamp(options.Opacity, 0.08, 1.0) * 255);
        var strokeColor = XColor.FromArgb(alpha, options.Color.R, options.Color.G, options.Color.B);
        var brush = new XSolidBrush(strokeColor);
        var outerPen = new XPen(strokeColor, 2.2);
        var innerPen = new XPen(strokeColor, 0.9);
        var baseSize = compact ? Math.Clamp(options.FontSize * 0.65, 11, 24) : Math.Clamp(options.FontSize * 0.72, 13, 46);
        var mainFont = new XFont("Segoe UI", baseSize, XFontStyleEx.Bold);

        if (options.StampStyle == StampStyle.CircularSeal)
        {
            var txtSz = gfx.MeasureString(label, mainFont);
            var radius = Math.Max(txtSz.Width * 0.64, baseSize * 1.65);
            gfx.DrawEllipse(outerPen, -radius, -radius, radius * 2, radius * 2);
            gfx.DrawEllipse(innerPen, -(radius - 4.5), -(radius - 4.5), (radius - 4.5) * 2, (radius - 4.5) * 2);

            var subFont = new XFont("Segoe UI", Math.Max(8, baseSize * 0.42), XFontStyleEx.Bold);
            var dateStr = string.IsNullOrWhiteSpace(options.StampDateText) ? GetThaiBuddhistDateString() : options.StampDateText;
            var dateSz = gfx.MeasureString(dateStr, subFont);

            gfx.DrawString("★ BATCHCRAFT SEAL ★", subFont, brush, -gfx.MeasureString("★ BATCHCRAFT SEAL ★", subFont).Width / 2.0, -radius * 0.42);
            gfx.DrawLine(innerPen, -radius * 0.74, -baseSize * 0.62, radius * 0.74, -baseSize * 0.62);
            gfx.DrawString(label, mainFont, brush, -txtSz.Width / 2.0, baseSize * 0.28);
            gfx.DrawLine(innerPen, -radius * 0.74, baseSize * 0.56, radius * 0.74, baseSize * 0.56);
            gfx.DrawString(dateStr, subFont, brush, -dateSz.Width / 2.0, radius * 0.58);
            return;
        }

        if (options.StampStyle == StampStyle.OfficialCertifiedWithDate)
        {
            var subFont = new XFont("Segoe UI", Math.Max(9, baseSize * 0.52), XFontStyleEx.Regular);
            var dateStr = string.IsNullOrWhiteSpace(options.StampDateText) ? GetThaiBuddhistDateString() : options.StampDateText;
            var signLine = "ลงชื่อ........................................";
            var mainSz = gfx.MeasureString(label, mainFont);
            var signSz = gfx.MeasureString(signLine, subFont);
            var dateSz = gfx.MeasureString(dateStr, subFont);

            var boxW = Math.Max(mainSz.Width, Math.Max(signSz.Width, dateSz.Width)) + 32;
            var boxH = mainSz.Height + subFont.Height * 2 + 28;
            var left = -boxW / 2.0;
            var top = -boxH / 2.0;

            DrawRoundedRect(gfx, outerPen, left, top, boxW, boxH, 6);
            DrawRoundedRect(gfx, innerPen, left + 3.5, top + 3.5, boxW - 7, boxH - 7, 4);

            var y1 = top + 11 + mainSz.Height * 0.78;
            gfx.DrawString(label, mainFont, brush, -mainSz.Width / 2.0, y1);
            var y2 = y1 + subFont.Height + 6;
            gfx.DrawString(signLine, subFont, brush, -signSz.Width / 2.0, y2);
            var y3 = y2 + subFont.Height + 4;
            gfx.DrawString(dateStr, subFont, brush, -dateSz.Width / 2.0, y3);
            return;
        }

        // FramedDoubleBox
        var sz = gfx.MeasureString(label, mainFont);
        var w = sz.Width + 30;
        var h = sz.Height + 18;
        DrawRoundedRect(gfx, outerPen, -w / 2.0, -h / 2.0, w, h, 5);
        DrawRoundedRect(gfx, innerPen, -w / 2.0 + 3.2, -h / 2.0 + 3.2, w - 6.4, h - 6.4, 3.5);
        gfx.DrawString(label, mainFont, brush, -sz.Width / 2.0, sz.Height * 0.28);
    }

    private static void DrawRoundedRect(XGraphics gfx, XPen pen, double x, double y, double w, double h, double r)
    {
        gfx.DrawRoundedRectangle(pen, x, y, w, h, r * 2, r * 2);
    }

    private static void DrawDecorativePageBorder(XGraphics gfx, double pageW, double pageH, double inset, PageBorderStyle style, XColor baseColor)
    {
        var pad = Math.Clamp(inset, 12, 42);
        var x = pad;
        var y = pad;
        var w = Math.Max(20, pageW - 2 * pad);
        var h = Math.Max(20, pageH - 2 * pad);
        var outerPen = new XPen(XColor.FromArgb(145, baseColor.R, baseColor.G, baseColor.B), 1.1);

        if (style == PageBorderStyle.SingleLine)
        {
            gfx.DrawRectangle(outerPen, x, y, w, h);
        }
        else if (style == PageBorderStyle.DoubleFormal)
        {
            var thickPen = new XPen(XColor.FromArgb(165, baseColor.R, baseColor.G, baseColor.B), 1.6);
            var thinPen = new XPen(XColor.FromArgb(120, baseColor.R, baseColor.G, baseColor.B), 0.65);
            gfx.DrawRectangle(thickPen, x, y, w, h);
            gfx.DrawRectangle(thinPen, x + 3.5, y + 3.5, Math.Max(10, w - 7), Math.Max(10, h - 7));
        }
        else if (style == PageBorderStyle.CornerMarks)
        {
            var arm = 22.0;
            var pen = new XPen(XColor.FromArgb(175, baseColor.R, baseColor.G, baseColor.B), 1.5);
            // Top-Left
            gfx.DrawLine(pen, x, y, x + arm, y);
            gfx.DrawLine(pen, x, y, x, y + arm);
            // Top-Right
            gfx.DrawLine(pen, x + w - arm, y, x + w, y);
            gfx.DrawLine(pen, x + w, y, x + w, y + arm);
            // Bottom-Left
            gfx.DrawLine(pen, x, y + h - arm, x, y + h);
            gfx.DrawLine(pen, x, y + h, x + arm, y + h);
            // Bottom-Right
            gfx.DrawLine(pen, x + w - arm, y + h, x + w, y + h);
            gfx.DrawLine(pen, x + w, y + h - arm, x + w, y + h);
        }
    }

    private static void DrawFittedXImage(XGraphics gfx, XImage img, double cellX, double cellY, double cellW, double cellH)
    {
        if (img.PointWidth <= 0 || img.PointHeight <= 0) return;
        var scale = Math.Min(cellW / img.PointWidth, cellH / img.PointHeight);
        var drawW = img.PointWidth * scale;
        var drawH = img.PointHeight * scale;
        var dx = cellX + (cellW - drawW) / 2.0;
        var dy = cellY + (cellH - drawH) / 2.0;
        gfx.DrawImage(img, dx, dy, drawW, drawH);
    }

    private static SKBitmap AutoCropScannerBitmap(SKBitmap src)
    {
        var w = src.Width;
        var h = src.Height;
        if (w < 40 || h < 40) return src.Copy();

        // Ignore outer 1.5% edge band where scanner shadow artifacts live, then find non-white content bounds
        var edgeSkipX = Math.Max(2, (int)(w * 0.015));
        var edgeSkipY = Math.Max(2, (int)(h * 0.015));
        int minX = w, minY = h, maxX = 0, maxY = 0;

        for (var y = edgeSkipY; y < h - edgeSkipY; y += 2)
        {
            for (var x = edgeSkipX; x < w - edgeSkipX; x += 2)
            {
                var p = src.GetPixel(x, y);
                var lum = (0.299 * p.Red + 0.587 * p.Green + 0.114 * p.Blue);
                if (lum < 242) // Non-white ink/content pixel
                {
                    if (x < minX) minX = x;
                    if (y < minY) minY = y;
                    if (x > maxX) maxX = x;
                    if (y > maxY) maxY = y;
                }
            }
        }

        if (maxX <= minX + 20 || maxY <= minY + 20)
            return src.Copy();

        var pad = Math.Max(12, (int)(Math.Min(w, h) * 0.02));
        var cropLeft = Math.Max(0, minX - pad);
        var cropTop = Math.Max(0, minY - pad);
        var cropRight = Math.Min(w, maxX + pad);
        var cropBottom = Math.Min(h, maxY + pad);

        var subset = new SKBitmap();
        if (src.ExtractSubset(subset, new SKRectI(cropLeft, cropTop, cropRight, cropBottom)))
            return subset;
        subset.Dispose();
        return src.Copy();
    }

    private static XColor ParseXColorHex(string hex, XColor fallback)
    {
        if (string.IsNullOrWhiteSpace(hex)) return fallback;
        var clean = hex.Trim().TrimStart('#');
        if (clean.Length == 6 &&
            byte.TryParse(clean[..2], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var r) &&
            byte.TryParse(clean[2..4], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var g) &&
            byte.TryParse(clean[4..6], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var b))
        {
            return XColor.FromArgb(r, g, b);
        }
        return fallback;
    }
}
