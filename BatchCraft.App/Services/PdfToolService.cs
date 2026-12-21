using System.IO;
using PDFtoImage;
using PdfSharp.Drawing;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;
using SkiaSharp;

namespace BatchCraft.App.Services;

public enum RotationPageScope
{
    All,
    Odd,
    Even,
    Custom
}

public enum PdfImagePageSize
{
    Original,
    FitA4Auto,
    A4Portrait
}

public enum CompressPreset
{
    HighQuality,
    Balanced,
    Smallest
}

public enum PageNumberPosition
{
    TopLeft,
    TopCenter,
    TopRight,
    BottomLeft,
    BottomCenter,
    BottomRight
}

public enum WatermarkPosition
{
    Center,
    TopLeft,
    TopRight,
    BottomLeft,
    BottomRight
}

public enum StampStyle
{
    None,
    FramedDoubleBox,
    OfficialCertifiedWithDate,
    CircularSeal
}

public enum PageBorderStyle
{
    None,
    SingleLine,
    DoubleFormal,
    CornerMarks
}

public sealed record ToolProgress(int Current, int Total);

public sealed record CompressResult(int PageCount, long OriginalBytes, long CompressedBytes)
{
    public double ReductionPercent => OriginalBytes <= 0 ? 0 : Math.Round((1.0 - ((double)CompressedBytes / OriginalBytes)) * 100.0, 1);
}

public sealed record PageTransformSpec(int SourcePageIndex, int ExtraRotationDegrees);

public sealed record PdfMetadataInfo(
    string Title,
    string Author,
    string Subject,
    string Keywords,
    string Creator,
    int PageCount,
    long FileSizeBytes);

public sealed class WatermarkOptions
{
    public bool IsImageWatermark { get; set; }
    public string Text { get; set; } = "สำเนาถูกต้อง";
    public string ImagePath { get; set; } = string.Empty;
    public double FontSize { get; set; } = 48;
    public double ImageScalePercent { get; set; } = 35;
    public double Opacity { get; set; } = 0.30;
    public double AngleDegrees { get; set; } = 45;
    public XColor Color { get; set; } = XColors.Gray;
    public WatermarkPosition Position { get; set; } = WatermarkPosition.Center;
    public RotationPageScope Scope { get; set; } = RotationPageScope.All;
    public string? CustomRange { get; set; }
    public bool IsTiledPattern { get; set; }
    public double TileSpacingPt { get; set; } = 180;
    public StampStyle StampStyle { get; set; } = StampStyle.None;
    public string StampDateText { get; set; } = string.Empty;
}

public sealed partial class PdfToolService
{
    public static readonly string[] SupportedImageExtensions =
        [".jpg", ".jpeg", ".png", ".bmp", ".gif", ".tif", ".tiff", ".webp"];

    public static int GetPageCount(string pdfPath)
    {
        using var document = PdfReader.Open(pdfPath, PdfDocumentOpenMode.Import);
        return document.PageCount;
    }

    public static PdfMetadataInfo GetMetadata(string pdfPath)
    {
        var fi = new FileInfo(pdfPath);
        using var document = PdfReader.Open(pdfPath, PdfDocumentOpenMode.Import);
        return new PdfMetadataInfo(
            document.Info.Title ?? "",
            document.Info.Author ?? "",
            document.Info.Subject ?? "",
            document.Info.Keywords ?? "",
            document.Info.Creator ?? "",
            document.PageCount,
            fi.Exists ? fi.Length : 0);
    }

    public static IReadOnlyList<string> ExpandFilesAndFolders(IEnumerable<string> paths, IReadOnlyCollection<string> allowedExtensions, bool allowFolders = true)
    {
        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var raw in paths)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            if (File.Exists(raw))
            {
                var ext = Path.GetExtension(raw);
                if (allowedExtensions.Contains(ext, StringComparer.OrdinalIgnoreCase) && seen.Add(raw))
                    result.Add(raw);
            }
            else if (allowFolders && Directory.Exists(raw))
            {
                try
                {
                    var files = Directory.EnumerateFiles(raw, "*.*", SearchOption.AllDirectories)
                        .Where(f => allowedExtensions.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase))
                        .OrderBy(f => f, StringComparer.OrdinalIgnoreCase);
                    foreach (var f in files)
                    {
                        if (seen.Add(f)) result.Add(f);
                    }
                }
                catch { /* ignore inaccessible subfolders */ }
            }
        }
        return result;
    }

    public static string FormatFileSize(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024 * 1024) return $"{bytes / 1024.0:F1} KB";
        return $"{bytes / (1024.0 * 1024.0):F2} MB";
    }

    public Task<int> PdfToImagesAsync(
        string inputPdf,
        string outputFolder,
        bool jpeg,
        IProgress<ToolProgress>? progress = null,
        int dpi = 200,
        int jpegQuality = 90,
        bool grayscale = false,
        CancellationToken ct = default) =>
        MultiplePdfsToImagesAsync([inputPdf], outputFolder, jpeg, null, progress, dpi, jpegQuality, grayscale, ct);

    public Task<int> MultiplePdfsToImagesAsync(
        IReadOnlyList<string> inputPdfs,
        string outputFolder,
        bool jpeg,
        Func<string, string>? resolveDestinationPath = null,
        IProgress<ToolProgress>? progress = null,
        int dpi = 200,
        int jpegQuality = 90,
        bool grayscale = false,
        CancellationToken ct = default) => Task.Run(() =>
    {
        if (inputPdfs.Count == 0) throw new InvalidOperationException("Add at least one PDF file.");
        Directory.CreateDirectory(outputFolder);

        var docPageCounts = new List<(string PdfPath, string BaseName, int PageCount)>();
        var totalPages = 0;
        foreach (var pdf in inputPdfs)
        {
            ct.ThrowIfCancellationRequested();
            if (!File.Exists(pdf)) continue;
            using var document = PdfReader.Open(pdf, PdfDocumentOpenMode.Import);
            var count = document.PageCount;
            if (count > 0)
            {
                docPageCounts.Add((pdf, Path.GetFileNameWithoutExtension(pdf), count));
                totalPages += count;
            }
        }
        if (totalPages == 0) throw new InvalidDataException("No readable pages found in selected PDF files.");

        var renderOptions = new RenderOptions(Dpi: Math.Clamp(dpi, 72, 600));
        var quality = Math.Clamp(jpegQuality, 10, 100);
        var convertedCount = 0;

        foreach (var (pdfPath, baseName, count) in docPageCounts)
        {
            for (var page = 0; page < count; page++)
            {
                ct.ThrowIfCancellationRequested();
                var defaultOutput = Path.Combine(outputFolder, $"{baseName}-page-{page + 1:000}.{(jpeg ? "jpg" : "png")}");
                var finalOutput = resolveDestinationPath != null ? resolveDestinationPath(defaultOutput) : defaultOutput;
                var finalDir = Path.GetDirectoryName(finalOutput);
                if (!string.IsNullOrWhiteSpace(finalDir)) Directory.CreateDirectory(finalDir);

                using var input = File.OpenRead(pdfPath);
                if (!grayscale && (!jpeg || quality == 100))
                {
                    if (jpeg) Conversion.SaveJpeg(finalOutput, input, page: page, options: renderOptions);
                    else Conversion.SavePng(finalOutput, input, page: page, options: renderOptions);
                }
                else
                {
#pragma warning disable CA1416
                    using var rawBitmap = Conversion.ToImage(input, page: page, options: renderOptions);
#pragma warning restore CA1416
                    using var finalBitmap = grayscale ? ConvertToGrayscaleBitmap(rawBitmap) : rawBitmap;
                    using var image = SKImage.FromBitmap(finalBitmap);
                    using var data = image.Encode(jpeg ? SKEncodedImageFormat.Jpeg : SKEncodedImageFormat.Png, jpeg ? quality : 100);
                    using var fs = File.Create(finalOutput);
                    data.SaveTo(fs);
                }

                convertedCount++;
                progress?.Report(new ToolProgress(convertedCount, totalPages));
            }
        }
        return convertedCount;
    }, ct);

    public Task ImagesToPdfAsync(
        IReadOnlyList<string> images,
        string outputPdf,
        IProgress<ToolProgress>? progress = null,
        PdfImagePageSize pageSize = PdfImagePageSize.Original,
        double marginMm = 0,
        CancellationToken ct = default) => Task.Run(() =>
    {
        if (images.Count == 0) throw new InvalidOperationException("Add at least one image.");
        var outputDir = Path.GetDirectoryName(outputPdf);
        if (!string.IsNullOrWhiteSpace(outputDir)) Directory.CreateDirectory(outputDir);

        using var document = new PdfDocument();
        document.Info.Title = Path.GetFileNameWithoutExtension(outputPdf);
        var marginPt = XUnit.FromMillimeter(Math.Clamp(marginMm, 0, 30)).Point;

        for (var index = 0; index < images.Count; index++)
        {
            ct.ThrowIfCancellationRequested();
            using var loaded = LoadXImageSupportingWebp(images[index]);
            var image = loaded.Image;
            var page = document.AddPage();
            using var graphics = XGraphics.FromPdfPage(page);
            if (pageSize == PdfImagePageSize.Original)
            {
                page.Width = XUnit.FromPoint(image.PointWidth);
                page.Height = XUnit.FromPoint(image.PointHeight);
                graphics.DrawImage(image, 0, 0, page.Width.Point, page.Height.Point);
            }
            else
            {
                var landscape = pageSize == PdfImagePageSize.FitA4Auto && image.PointWidth > image.PointHeight;
                page.Width = XUnit.FromMillimeter(landscape ? 297 : 210);
                page.Height = XUnit.FromMillimeter(landscape ? 210 : 297);
                var availW = Math.Max(10, page.Width.Point - (2 * marginPt));
                var availH = Math.Max(10, page.Height.Point - (2 * marginPt));
                var scale = Math.Min(availW / image.PointWidth, availH / image.PointHeight);
                var drawW = image.PointWidth * scale;
                var drawH = image.PointHeight * scale;
                var x = (page.Width.Point - drawW) / 2.0;
                var y = (page.Height.Point - drawH) / 2.0;
                graphics.DrawImage(image, x, y, drawW, drawH);
            }
            progress?.Report(new ToolProgress(index + 1, images.Count));
        }
        document.Save(outputPdf);
    }, ct);

    public Task MergePdfsAsync(
        IReadOnlyList<string> pdfs,
        string outputPdf,
        IProgress<ToolProgress>? progress = null,
        CancellationToken ct = default) => Task.Run(() =>
    {
        if (pdfs.Count < 2) throw new InvalidOperationException("Add at least two PDF files.");
        var outputDir = Path.GetDirectoryName(outputPdf);
        if (!string.IsNullOrWhiteSpace(outputDir)) Directory.CreateDirectory(outputDir);

        using var output = new PdfDocument();
        for (var index = 0; index < pdfs.Count; index++)
        {
            ct.ThrowIfCancellationRequested();
            using var input = PdfReader.Open(pdfs[index], PdfDocumentOpenMode.Import);
            foreach (var page in input.Pages) output.AddPage(page);
            progress?.Report(new ToolProgress(index + 1, pdfs.Count));
        }
        output.Save(outputPdf);
    }, ct);

    public Task<int> SplitPdfAllPagesAsync(
        string inputPdf,
        string outputFolder,
        Func<string, string>? resolveDestinationPath = null,
        IProgress<ToolProgress>? progress = null,
        CancellationToken ct = default) => Task.Run(() =>
    {
        Directory.CreateDirectory(outputFolder);
        var baseName = Path.GetFileNameWithoutExtension(inputPdf);
        using var input = PdfReader.Open(inputPdf, PdfDocumentOpenMode.Import);
        var pageCount = input.PageCount;
        if (pageCount == 0) throw new InvalidDataException("The PDF has no readable pages.");

        for (var page = 0; page < pageCount; page++)
        {
            ct.ThrowIfCancellationRequested();
            var defaultOutput = Path.Combine(outputFolder, $"{baseName}-page-{page + 1:000}.pdf");
            var outputPdf = resolveDestinationPath != null ? resolveDestinationPath(defaultOutput) : defaultOutput;
            using var singlePageDoc = new PdfDocument();
            singlePageDoc.AddPage(input.Pages[page]);
            singlePageDoc.Save(outputPdf);
            progress?.Report(new ToolProgress(page + 1, pageCount));
        }
        return pageCount;
    }, ct);

    public Task<int> ExtractPdfPagesAsync(
        string inputPdf,
        string pageRanges,
        string outputPdf,
        IProgress<ToolProgress>? progress = null,
        CancellationToken ct = default) => Task.Run(() =>
    {
        using var input = PdfReader.Open(inputPdf, PdfDocumentOpenMode.Import);
        var pageCount = input.PageCount;
        if (pageCount == 0) throw new InvalidDataException("The PDF has no readable pages.");

        var selectedPages = ParsePageRanges(pageRanges, pageCount);
        if (selectedPages.Count == 0) throw new InvalidOperationException("No valid pages selected for extraction.");

        var outputDir = Path.GetDirectoryName(outputPdf);
        if (!string.IsNullOrWhiteSpace(outputDir)) Directory.CreateDirectory(outputDir);

        using var outputDoc = new PdfDocument();
        for (var i = 0; i < selectedPages.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            outputDoc.AddPage(input.Pages[selectedPages[i]]);
            progress?.Report(new ToolProgress(i + 1, selectedPages.Count));
        }
        outputDoc.Save(outputPdf);
        return selectedPages.Count;
    }, ct);

    public Task<int> DeletePdfPagesAsync(
        string inputPdf,
        string pagesToDeleteExpression,
        string outputPdf,
        IProgress<ToolProgress>? progress = null,
        CancellationToken ct = default) => Task.Run(() =>
    {
        using var input = PdfReader.Open(inputPdf, PdfDocumentOpenMode.Import);
        var pageCount = input.PageCount;
        if (pageCount == 0) throw new InvalidDataException("The PDF has no readable pages.");

        var deleteSet = ParsePageRanges(pagesToDeleteExpression, pageCount).ToHashSet();
        if (deleteSet.Count == 0) throw new InvalidOperationException("No valid pages selected for deletion.");

        var keepIndices = Enumerable.Range(0, pageCount).Where(i => !deleteSet.Contains(i)).ToList();
        if (keepIndices.Count == 0) throw new InvalidOperationException("Cannot delete all pages from the PDF.");

        var outputDir = Path.GetDirectoryName(outputPdf);
        if (!string.IsNullOrWhiteSpace(outputDir)) Directory.CreateDirectory(outputDir);

        using var outputDoc = new PdfDocument();
        for (var i = 0; i < keepIndices.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            outputDoc.AddPage(input.Pages[keepIndices[i]]);
            progress?.Report(new ToolProgress(i + 1, keepIndices.Count));
        }
        outputDoc.Save(outputPdf);
        return keepIndices.Count;
    }, ct);

    public Task<int> OrganizePdfPagesAsync(
        string inputPdf,
        IReadOnlyList<PageTransformSpec> pageSpecs,
        string outputPdf,
        IProgress<ToolProgress>? progress = null,
        CancellationToken ct = default) => Task.Run(() =>
    {
        if (pageSpecs.Count == 0) throw new InvalidOperationException("At least one page must remain in the PDF.");
        using var input = PdfReader.Open(inputPdf, PdfDocumentOpenMode.Import);
        var pageCount = input.PageCount;
        if (pageCount == 0) throw new InvalidDataException("The PDF has no readable pages.");

        var outputDir = Path.GetDirectoryName(outputPdf);
        if (!string.IsNullOrWhiteSpace(outputDir)) Directory.CreateDirectory(outputDir);

        using var outputDoc = new PdfDocument();
        for (var i = 0; i < pageSpecs.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var spec = pageSpecs[i];
            if (spec.SourcePageIndex < 0 || spec.SourcePageIndex >= pageCount) continue;
            var newPage = outputDoc.AddPage(input.Pages[spec.SourcePageIndex]);
            if (spec.ExtraRotationDegrees != 0)
            {
                var nextAngle = (newPage.Rotate + spec.ExtraRotationDegrees) % 360;
                if (nextAngle < 0) nextAngle += 360;
                newPage.Rotate = nextAngle;
            }
            progress?.Report(new ToolProgress(i + 1, pageSpecs.Count));
        }

        var savedCount = outputDoc.PageCount;
        if (savedCount == 0) throw new InvalidOperationException("No valid pages remained to save.");
        outputDoc.Save(outputPdf);
        return savedCount;
    }, ct);

    public Task<int> RotatePdfAsync(
        string inputPdf,
        string outputPdf,
        int angleDegrees,
        RotationPageScope scope,
        string? customRange = null,
        IProgress<ToolProgress>? progress = null,
        CancellationToken ct = default) => Task.Run(() =>
    {
        using var input = PdfReader.Open(inputPdf, PdfDocumentOpenMode.Import);
        var pageCount = input.PageCount;
        if (pageCount == 0) throw new InvalidDataException("The PDF has no readable pages.");

        var customPages = scope == RotationPageScope.Custom && !string.IsNullOrWhiteSpace(customRange)
            ? ParsePageRanges(customRange, pageCount).ToHashSet()
            : [];

        var outputDir = Path.GetDirectoryName(outputPdf);
        if (!string.IsNullOrWhiteSpace(outputDir)) Directory.CreateDirectory(outputDir);

        using var outputDoc = new PdfDocument();
        for (var pageIndex = 0; pageIndex < pageCount; pageIndex++)
        {
            ct.ThrowIfCancellationRequested();
            var shouldRotate = ShouldAffectPage(pageIndex, scope, customPages);
            var newPage = outputDoc.AddPage(input.Pages[pageIndex]);
            if (shouldRotate)
            {
                var newAngle = (newPage.Rotate + angleDegrees) % 360;
                if (newAngle < 0) newAngle += 360;
                newPage.Rotate = newAngle;
            }
            progress?.Report(new ToolProgress(pageIndex + 1, pageCount));
        }
        outputDoc.Save(outputPdf);
        return pageCount;
    }, ct);

    public Task<int> BatchRotatePdfsAsync(
        IReadOnlyList<string> inputPdfs,
        string outputFolder,
        int angleDegrees,
        RotationPageScope scope,
        string? customRange = null,
        Func<string, string>? resolveDestinationPath = null,
        IProgress<ToolProgress>? progress = null,
        CancellationToken ct = default) => Task.Run(async () =>
    {
        if (inputPdfs.Count == 0) throw new InvalidOperationException("Add at least one PDF file.");
        Directory.CreateDirectory(outputFolder);
        var done = 0;
        foreach (var pdf in inputPdfs)
        {
            ct.ThrowIfCancellationRequested();
            var defaultOut = Path.Combine(outputFolder, $"{Path.GetFileNameWithoutExtension(pdf)}-rotated.pdf");
            var finalOut = resolveDestinationPath != null ? resolveDestinationPath(defaultOut) : defaultOut;
            await RotatePdfAsync(pdf, finalOut, angleDegrees, scope, customRange, null, ct);
            done++;
            progress?.Report(new ToolProgress(done, inputPdfs.Count));
        }
        return done;
    }, ct);

    public Task<int> WatermarkPdfAsync(
        string inputPdf,
        string outputPdf,
        string watermarkText,
        double fontSize,
        double opacity,
        double angleDegrees,
        XColor color,
        RotationPageScope scope,
        string? customRange = null,
        IProgress<ToolProgress>? progress = null,
        CancellationToken ct = default) =>
        WatermarkPdfAsync(inputPdf, outputPdf, new WatermarkOptions
        {
            IsImageWatermark = false,
            Text = watermarkText,
            FontSize = fontSize,
            Opacity = opacity,
            AngleDegrees = angleDegrees,
            Color = color,
            Scope = scope,
            CustomRange = customRange
        }, progress, ct);

    public Task<int> WatermarkPdfAsync(
        string inputPdf,
        string outputPdf,
        WatermarkOptions options,
        IProgress<ToolProgress>? progress = null,
        CancellationToken ct = default) => Task.Run(() =>
    {
        using var input = PdfReader.Open(inputPdf, PdfDocumentOpenMode.Import);
        var pageCount = input.PageCount;
        if (pageCount == 0) throw new InvalidDataException("The PDF has no readable pages.");

        var customPages = options.Scope == RotationPageScope.Custom && !string.IsNullOrWhiteSpace(options.CustomRange)
            ? ParsePageRanges(options.CustomRange, pageCount).ToHashSet()
            : [];

        var outputDir = Path.GetDirectoryName(outputPdf);
        if (!string.IsNullOrWhiteSpace(outputDir)) Directory.CreateDirectory(outputDir);

        byte[]? preparedImagePng = null;
        if (options.IsImageWatermark)
        {
            if (string.IsNullOrWhiteSpace(options.ImagePath) || !File.Exists(options.ImagePath))
                throw new FileNotFoundException("Watermark image file not found.", options.ImagePath);
            preparedImagePng = PrepareImageWithOpacityPng(options.ImagePath, Math.Clamp(options.Opacity, 0.05, 1.0));
        }

        using var outputDoc = new PdfDocument();
        for (var pageIndex = 0; pageIndex < pageCount; pageIndex++)
        {
            ct.ThrowIfCancellationRequested();
            var shouldWatermark = ShouldAffectPage(pageIndex, options.Scope, customPages);
            var newPage = outputDoc.AddPage(input.Pages[pageIndex]);

            if (shouldWatermark)
            {
                using var gfx = XGraphics.FromPdfPage(newPage, XGraphicsPdfPageOptions.Append);
                var pageW = newPage.Width.Point;
                var pageH = newPage.Height.Point;
                DrawWatermarkOnPage(gfx, pageW, pageH, options, preparedImagePng);
            }
            progress?.Report(new ToolProgress(pageIndex + 1, pageCount));
        }

        outputDoc.Save(outputPdf);
        return pageCount;
    }, ct);

    public Task<int> BatchWatermarkPdfsAsync(
        IReadOnlyList<string> inputPdfs,
        string outputFolder,
        WatermarkOptions options,
        Func<string, string>? resolveDestinationPath = null,
        IProgress<ToolProgress>? progress = null,
        CancellationToken ct = default) => Task.Run(async () =>
    {
        if (inputPdfs.Count == 0) throw new InvalidOperationException("Add at least one PDF file.");
        Directory.CreateDirectory(outputFolder);
        var done = 0;
        foreach (var pdf in inputPdfs)
        {
            ct.ThrowIfCancellationRequested();
            var defaultOut = Path.Combine(outputFolder, $"{Path.GetFileNameWithoutExtension(pdf)}-watermarked.pdf");
            var finalOut = resolveDestinationPath != null ? resolveDestinationPath(defaultOut) : defaultOut;
            await WatermarkPdfAsync(pdf, finalOut, options, null, ct);
            done++;
            progress?.Report(new ToolProgress(done, inputPdfs.Count));
        }
        return done;
    }, ct);

    public Task<int> ProtectPdfAsync(
        string inputPdf,
        string outputPdf,
        string userPassword,
        string? ownerPassword = null,
        bool allowPrint = true,
        bool allowCopy = false,
        bool allowModify = false,
        IProgress<ToolProgress>? progress = null,
        CancellationToken ct = default) => Task.Run(() =>
    {
        if (string.IsNullOrEmpty(userPassword) && string.IsNullOrEmpty(ownerPassword))
            throw new InvalidOperationException("Provide at least one password.");

        using var input = PdfReader.Open(inputPdf, PdfDocumentOpenMode.Import);
        var pageCount = input.PageCount;
        if (pageCount == 0) throw new InvalidDataException("The PDF has no readable pages.");

        var outputDir = Path.GetDirectoryName(outputPdf);
        if (!string.IsNullOrWhiteSpace(outputDir)) Directory.CreateDirectory(outputDir);

        using var outputDoc = new PdfDocument();
        for (var i = 0; i < pageCount; i++)
        {
            ct.ThrowIfCancellationRequested();
            outputDoc.AddPage(input.Pages[i]);
            progress?.Report(new ToolProgress(i + 1, pageCount));
        }

        var security = outputDoc.SecuritySettings;
        security.OwnerPassword = string.IsNullOrEmpty(ownerPassword) ? userPassword : ownerPassword;
        if (!string.IsNullOrEmpty(userPassword))
            security.UserPassword = userPassword;
        security.PermitPrint = allowPrint;
        security.PermitFullQualityPrint = allowPrint;
        security.PermitExtractContent = allowCopy;
        security.PermitModifyDocument = allowModify;
        security.PermitAnnotations = allowModify;
        security.PermitFormsFill = allowModify;
        security.PermitAssembleDocument = allowModify;

        outputDoc.Save(outputPdf);
        return pageCount;
    }, ct);

    public Task<int> BatchProtectPdfsAsync(
        IReadOnlyList<string> inputPdfs,
        string outputFolder,
        string userPassword,
        string? ownerPassword = null,
        bool allowPrint = true,
        bool allowCopy = false,
        bool allowModify = false,
        Func<string, string>? resolveDestinationPath = null,
        IProgress<ToolProgress>? progress = null,
        CancellationToken ct = default) => Task.Run(async () =>
    {
        if (inputPdfs.Count == 0) throw new InvalidOperationException("Add at least one PDF file.");
        Directory.CreateDirectory(outputFolder);
        var done = 0;
        foreach (var pdf in inputPdfs)
        {
            ct.ThrowIfCancellationRequested();
            var defaultOut = Path.Combine(outputFolder, $"{Path.GetFileNameWithoutExtension(pdf)}-protected.pdf");
            var finalOut = resolveDestinationPath != null ? resolveDestinationPath(defaultOut) : defaultOut;
            await ProtectPdfAsync(pdf, finalOut, userPassword, ownerPassword, allowPrint, allowCopy, allowModify, null, ct);
            done++;
            progress?.Report(new ToolProgress(done, inputPdfs.Count));
        }
        return done;
    }, ct);

    public Task<int> UnlockPdfAsync(
        string inputPdf,
        string outputPdf,
        string password,
        IProgress<ToolProgress>? progress = null,
        CancellationToken ct = default) => Task.Run(() =>
    {
        using var input = PdfReader.Open(inputPdf, password, PdfDocumentOpenMode.Import);
        var pageCount = input.PageCount;
        if (pageCount == 0) throw new InvalidDataException("The PDF has no readable pages.");

        var outputDir = Path.GetDirectoryName(outputPdf);
        if (!string.IsNullOrWhiteSpace(outputDir)) Directory.CreateDirectory(outputDir);

        using var outputDoc = new PdfDocument();
        for (var i = 0; i < pageCount; i++)
        {
            ct.ThrowIfCancellationRequested();
            outputDoc.AddPage(input.Pages[i]);
            progress?.Report(new ToolProgress(i + 1, pageCount));
        }

        outputDoc.Save(outputPdf);
        return pageCount;
    }, ct);

    public Task<int> BatchUnlockPdfsAsync(
        IReadOnlyList<string> inputPdfs,
        string outputFolder,
        string password,
        Func<string, string>? resolveDestinationPath = null,
        IProgress<ToolProgress>? progress = null,
        CancellationToken ct = default) => Task.Run(async () =>
    {
        if (inputPdfs.Count == 0) throw new InvalidOperationException("Add at least one PDF file.");
        Directory.CreateDirectory(outputFolder);
        var done = 0;
        foreach (var pdf in inputPdfs)
        {
            ct.ThrowIfCancellationRequested();
            var defaultOut = Path.Combine(outputFolder, $"{Path.GetFileNameWithoutExtension(pdf)}-unlocked.pdf");
            var finalOut = resolveDestinationPath != null ? resolveDestinationPath(defaultOut) : defaultOut;
            await UnlockPdfAsync(pdf, finalOut, password, null, ct);
            done++;
            progress?.Report(new ToolProgress(done, inputPdfs.Count));
        }
        return done;
    }, ct);

    public Task<CompressResult> CompressPdfAsync(
        string inputPdf,
        string outputPdf,
        CompressPreset preset = CompressPreset.Balanced,
        bool grayscale = false,
        IProgress<ToolProgress>? progress = null,
        CancellationToken ct = default) => Task.Run(() =>
    {
        var originalBytes = new FileInfo(inputPdf).Length;
        using var inputMeta = PdfReader.Open(inputPdf, PdfDocumentOpenMode.Import);
        var pageCount = inputMeta.PageCount;
        if (pageCount == 0) throw new InvalidDataException("The PDF has no readable pages.");

        var (dpi, quality) = preset switch
        {
            CompressPreset.HighQuality => (150, 82),
            CompressPreset.Smallest => (85, 52),
            _ => (115, 68)
        };

        var outputDir = Path.GetDirectoryName(outputPdf);
        if (!string.IsNullOrWhiteSpace(outputDir)) Directory.CreateDirectory(outputDir);

        var renderOptions = new RenderOptions(Dpi: dpi);
        using var outputDoc = new PdfDocument();
        outputDoc.Options.FlateEncodeMode = PdfFlateEncodeMode.BestCompression;
        outputDoc.Options.CompressContentStreams = true;

        for (var i = 0; i < pageCount; i++)
        {
            ct.ThrowIfCancellationRequested();
            var srcPage = inputMeta.Pages[i];
            var isSwapped = srcPage.Rotate is 90 or 270;
            var pageW = isSwapped ? srcPage.Height.Point : srcPage.Width.Point;
            var pageH = isSwapped ? srcPage.Width.Point : srcPage.Height.Point;

            using var inputStream = File.OpenRead(inputPdf);
#pragma warning disable CA1416
            using var bitmap = Conversion.ToImage(inputStream, page: i, options: renderOptions);
#pragma warning restore CA1416
            using var processed = grayscale ? ConvertToGrayscaleBitmap(bitmap) : bitmap;
            using var skImage = SKImage.FromBitmap(processed);
            using var jpegData = skImage.Encode(SKEncodedImageFormat.Jpeg, quality);
            using var ms = new MemoryStream(jpegData.ToArray());
            using var xImg = XImage.FromStream(ms);

            var outPage = outputDoc.AddPage();
            outPage.Width = XUnit.FromPoint(pageW);
            outPage.Height = XUnit.FromPoint(pageH);
            using var gfx = XGraphics.FromPdfPage(outPage);
            gfx.DrawImage(xImg, 0, 0, pageW, pageH);

            progress?.Report(new ToolProgress(i + 1, pageCount));
        }

        outputDoc.Save(outputPdf);
        var compressedBytes = new FileInfo(outputPdf).Length;
        return new CompressResult(pageCount, originalBytes, compressedBytes);
    }, ct);

    public Task<int> ConvertPdfToGrayscaleAsync(
        string inputPdf,
        string outputPdf,
        int dpi = 160,
        IProgress<ToolProgress>? progress = null,
        CancellationToken ct = default) => Task.Run(async () =>
    {
        var result = await CompressPdfAsync(
            inputPdf,
            outputPdf,
            dpi >= 150 ? CompressPreset.HighQuality : CompressPreset.Balanced,
            grayscale: true,
            progress,
            ct);
        return result.PageCount;
    }, ct);

    public Task<int> AddPageNumbersAsync(
        string inputPdf,
        string outputPdf,
        PageNumberPosition position = PageNumberPosition.BottomCenter,
        string format = "หน้า {page} / {total}",
        int startNumber = 1,
        bool skipFirstPage = false,
        double fontSize = 11,
        double marginMm = 12,
        XColor? color = null,
        IProgress<ToolProgress>? progress = null,
        CancellationToken ct = default,
        PageBorderStyle borderStyle = PageBorderStyle.None,
        string? headerText = null,
        bool drawHeaderFooterBar = false) => Task.Run(() =>
    {
        using var input = PdfReader.Open(inputPdf, PdfDocumentOpenMode.Import);
        var pageCount = input.PageCount;
        if (pageCount == 0) throw new InvalidDataException("The PDF has no readable pages.");

        var outputDir = Path.GetDirectoryName(outputPdf);
        if (!string.IsNullOrWhiteSpace(outputDir)) Directory.CreateDirectory(outputDir);

        var marginPt = XUnit.FromMillimeter(Math.Clamp(marginMm, 4, 40)).Point;
        var baseColor = color ?? XColors.DarkSlateGray;
        var brush = new XSolidBrush(baseColor);
        var font = new XFont("Segoe UI", Math.Clamp(fontSize, 7, 36), XFontStyleEx.Regular);
        var headerFont = new XFont("Segoe UI", Math.Clamp(fontSize - 1, 7, 28), XFontStyleEx.Regular);
        var safeFormat = string.IsNullOrWhiteSpace(format) ? "{page} / {total}" : format;
        var totalDisplayed = startNumber + pageCount - 1;

        using var outputDoc = new PdfDocument();
        for (var i = 0; i < pageCount; i++)
        {
            ct.ThrowIfCancellationRequested();
            var newPage = outputDoc.AddPage(input.Pages[i]);
            if (!(skipFirstPage && i == 0))
            {
                using var gfx = XGraphics.FromPdfPage(newPage, XGraphicsPdfPageOptions.Append);
                var w = newPage.Width.Point;
                var h = newPage.Height.Point;

                if (borderStyle != PageBorderStyle.None)
                    DrawDecorativePageBorder(gfx, w, h, marginPt * 0.75, borderStyle, baseColor);

                if (drawHeaderFooterBar)
                {
                    var linePen = new XPen(XColor.FromArgb(95, baseColor.R, baseColor.G, baseColor.B), 0.75);
                    if (!string.IsNullOrWhiteSpace(headerText))
                        gfx.DrawLine(linePen, marginPt, marginPt + fontSize + 6, w - marginPt, marginPt + fontSize + 6);
                    var isBottom = position is PageNumberPosition.BottomLeft or PageNumberPosition.BottomCenter or PageNumberPosition.BottomRight;
                    var barY = isBottom ? h - marginPt - fontSize - 5 : marginPt + fontSize + 6;
                    gfx.DrawLine(linePen, marginPt, barY, w - marginPt, barY);
                }

                if (!string.IsNullOrWhiteSpace(headerText))
                {
                    var hdrSize = gfx.MeasureString(headerText, headerFont);
                    gfx.DrawString(headerText, headerFont, brush, (w - hdrSize.Width) / 2.0, marginPt + hdrSize.Height * 0.85);
                }

                var displayPage = startNumber + i;
                var label = safeFormat
                    .Replace("{page}", displayPage.ToString(), StringComparison.OrdinalIgnoreCase)
                    .Replace("{total}", totalDisplayed.ToString(), StringComparison.OrdinalIgnoreCase);

                var textSize = gfx.MeasureString(label, font);
                var x = position switch
                {
                    PageNumberPosition.TopLeft or PageNumberPosition.BottomLeft => marginPt,
                    PageNumberPosition.TopRight or PageNumberPosition.BottomRight => Math.Max(marginPt, w - marginPt - textSize.Width),
                    _ => (w - textSize.Width) / 2.0
                };
                var y = position switch
                {
                    PageNumberPosition.TopLeft or PageNumberPosition.TopCenter or PageNumberPosition.TopRight => marginPt + textSize.Height,
                    _ => Math.Max(textSize.Height, h - marginPt)
                };

                gfx.DrawString(label, font, brush, x, y);
            }
            progress?.Report(new ToolProgress(i + 1, pageCount));
        }

        outputDoc.Save(outputPdf);
        return pageCount;
    }, ct);

    public Task<int> UpdateMetadataAsync(
        string inputPdf,
        string outputPdf,
        bool cleanAll,
        string? title = null,
        string? author = null,
        string? subject = null,
        string? keywords = null,
        IProgress<ToolProgress>? progress = null,
        CancellationToken ct = default) => Task.Run(() =>
    {
        using var input = PdfReader.Open(inputPdf, PdfDocumentOpenMode.Import);
        var pageCount = input.PageCount;
        if (pageCount == 0) throw new InvalidDataException("The PDF has no readable pages.");

        var outputDir = Path.GetDirectoryName(outputPdf);
        if (!string.IsNullOrWhiteSpace(outputDir)) Directory.CreateDirectory(outputDir);

        using var outputDoc = new PdfDocument();
        for (var i = 0; i < pageCount; i++)
        {
            ct.ThrowIfCancellationRequested();
            outputDoc.AddPage(input.Pages[i]);
            progress?.Report(new ToolProgress(i + 1, pageCount));
        }

        if (cleanAll)
        {
            outputDoc.Info.Title = "";
            outputDoc.Info.Author = "";
            outputDoc.Info.Subject = "";
            outputDoc.Info.Keywords = "";
            outputDoc.Info.Creator = "";
        }
        else
        {
            outputDoc.Info.Title = title ?? "";
            outputDoc.Info.Author = author ?? "";
            outputDoc.Info.Subject = subject ?? "";
            outputDoc.Info.Keywords = keywords ?? "";
            outputDoc.Info.Creator = "BatchCraft PRO";
        }

        outputDoc.Save(outputPdf);
        return pageCount;
    }, ct);

    public static string GetNonConflictingPath(string path)
    {
        if (!File.Exists(path)) return path;
        var dir = Path.GetDirectoryName(path) ?? "";
        var baseName = Path.GetFileNameWithoutExtension(path);
        var ext = Path.GetExtension(path);
        var counter = 1;
        string candidate;
        do
        {
            candidate = Path.Combine(dir, $"{baseName} ({counter}){ext}");
            counter++;
        } while (File.Exists(candidate));
        return candidate;
    }

    public static List<int> ParsePageRanges(string expression, int maxPages)
    {
        if (string.IsNullOrWhiteSpace(expression)) return [];
        var result = new List<int>();
        var seen = new HashSet<int>();

        var parts = expression.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var part in parts)
        {
            if (part.Contains('-'))
            {
                var rangeParts = part.Split('-', StringSplitOptions.TrimEntries);
                if (rangeParts.Length == 2)
                {
                    var startParsed = int.TryParse(rangeParts[0], out var start);
                    var endParsed = int.TryParse(rangeParts[1], out var end);

                    if (startParsed && endParsed)
                    {
                        var from = Math.Min(start, end);
                        var to = Math.Max(start, end);
                        for (var p = from; p <= to; p++)
                        {
                            if (p >= 1 && p <= maxPages && seen.Add(p - 1))
                                result.Add(p - 1);
                        }
                    }
                    else if (startParsed && string.IsNullOrEmpty(rangeParts[1]))
                    {
                        for (var p = start; p <= maxPages; p++)
                        {
                            if (p >= 1 && seen.Add(p - 1))
                                result.Add(p - 1);
                        }
                    }
                }
            }
            else if (int.TryParse(part, out var singlePage))
            {
                if (singlePage >= 1 && singlePage <= maxPages && seen.Add(singlePage - 1))
                    result.Add(singlePage - 1);
            }
        }
        return result;
    }

    private static bool ShouldAffectPage(int pageIndex, RotationPageScope scope, HashSet<int> customPages)
    {
        var pageNumber = pageIndex + 1;
        return scope switch
        {
            RotationPageScope.All => true,
            RotationPageScope.Odd => pageNumber % 2 != 0,
            RotationPageScope.Even => pageNumber % 2 == 0,
            RotationPageScope.Custom => customPages.Contains(pageIndex),
            _ => true
        };
    }

    private static (double Cx, double Cy) GetWatermarkCenterPoint(
        double pageW, double pageH, double itemW, double itemH, WatermarkPosition pos)
    {
        var pad = 36.0;
        return pos switch
        {
            WatermarkPosition.TopLeft => (pad + itemW / 2.0, pad + itemH / 2.0),
            WatermarkPosition.TopRight => (Math.Max(pad, pageW - pad - itemW / 2.0), pad + itemH / 2.0),
            WatermarkPosition.BottomLeft => (pad + itemW / 2.0, Math.Max(pad, pageH - pad - itemH / 2.0)),
            WatermarkPosition.BottomRight => (Math.Max(pad, pageW - pad - itemW / 2.0), Math.Max(pad, pageH - pad - itemH / 2.0)),
            _ => (pageW / 2.0, pageH / 2.0)
        };
    }

    private static SKBitmap ConvertToGrayscaleBitmap(SKBitmap source)
    {
        var gray = new SKBitmap(source.Width, source.Height, source.ColorType, source.AlphaType);
        using var canvas = new SKCanvas(gray);
        using var paint = new SKPaint
        {
            ColorFilter = SKColorFilter.CreateColorMatrix(
            [
                0.299f, 0.587f, 0.114f, 0, 0,
                0.299f, 0.587f, 0.114f, 0, 0,
                0.299f, 0.587f, 0.114f, 0, 0,
                0,      0,      0,      1, 0
            ])
        };
        using var srcImg = SKImage.FromBitmap(source);
        canvas.DrawImage(srcImg, 0, 0, SKSamplingOptions.Default, paint);
        return gray;
    }

    private static byte[] PrepareImageWithOpacityPng(string imagePath, double opacity)
    {
        using var src = SKBitmap.Decode(imagePath)
            ?? throw new InvalidDataException($"Cannot decode watermark image: {Path.GetFileName(imagePath)}");
        using var target = new SKBitmap(src.Width, src.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var canvas = new SKCanvas(target);
        canvas.Clear(SKColors.Transparent);
        using var paint = new SKPaint
        {
            Color = new SKColor(255, 255, 255, (byte)Math.Clamp((int)Math.Round(opacity * 255), 1, 255))
        };
        using var srcImg = SKImage.FromBitmap(src);
        canvas.DrawImage(srcImg, 0, 0, SKSamplingOptions.Default, paint);
        using var img = SKImage.FromBitmap(target);
        using var data = img.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    private static LoadedXImage LoadXImageSupportingWebp(string filePath)
    {
        var ext = Path.GetExtension(filePath);
        if (ext.Equals(".webp", StringComparison.OrdinalIgnoreCase))
        {
            using var bitmap = SKBitmap.Decode(filePath)
                ?? throw new InvalidDataException($"Cannot decode WebP image: {Path.GetFileName(filePath)}");
            using var skImage = SKImage.FromBitmap(bitmap);
            using var pngData = skImage.Encode(SKEncodedImageFormat.Png, 100);
            var ms = new MemoryStream(pngData.ToArray());
            return new LoadedXImage(XImage.FromStream(ms), ms);
        }
        return new LoadedXImage(XImage.FromFile(filePath), null);
    }

    private sealed class LoadedXImage(XImage image, MemoryStream? ownedStream) : IDisposable
    {
        public XImage Image { get; } = image;
        public void Dispose()
        {
            Image.Dispose();
            ownedStream?.Dispose();
        }
    }
}
