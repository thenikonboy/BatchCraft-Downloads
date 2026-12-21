using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using PDFtoImage;
using SkiaSharp;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage.Streams;

namespace BatchCraft.App.Services;

public sealed record OcrExtractResult(int ProcessedPages, string ExtractedText, string LanguageUsed);

/// <summary>
/// ดึงข้อความจากไฟล์ PDF สแกน หรือไฟล์รูปภาพแบบออฟไลน์ 100% ด้วย Windows Media OCR Engine
/// </summary>
public sealed partial class OcrService
{
    public static IReadOnlyList<(string Tag, string DisplayName)> GetAvailableLanguages()
    {
        var list = new List<(string Tag, string DisplayName)>();
        try
        {
            foreach (var lang in OcrEngine.AvailableRecognizerLanguages)
                list.Add((lang.LanguageTag, $"{lang.DisplayName} ({lang.LanguageTag})"));
        }
        catch { }

        if (list.Count == 0)
            list.Add(("auto", "Auto (System Profile Languages)"));
        return list;
    }

    public async Task<OcrExtractResult> ExtractTextFromFileAsync(
        string inputPath,
        string? preferredLanguageTag = null,
        string? pageRanges = null,
        IProgress<ToolProgress>? progress = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(inputPath) || !File.Exists(inputPath))
            throw new FileNotFoundException("Input file for OCR not found.", inputPath);

        var engine = ResolveEngine(preferredLanguageTag)
            ?? throw new InvalidOperationException("ไม่พบชุดภาษา OCR ใน Windows เครื่องนี้ (สามารถเพิ่มชุดภาษา Thai/English OCR ได้ใน Windows Settings > Language)");

        var langLabel = engine.RecognizerLanguage.LanguageTag;
        var isPdf = Path.GetExtension(inputPath).Equals(".pdf", StringComparison.OrdinalIgnoreCase);

        if (!isPdf)
        {
            ct.ThrowIfCancellationRequested();
            var pngBytes = LoadImageAsPngBytes(inputPath);
            var text = await RecognizePngBytesAsync(engine, pngBytes);
            progress?.Report(new ToolProgress(1, 1));
            return new OcrExtractResult(1, CleanThaiSpacing(text), langLabel);
        }

        var totalPages = await Task.Run(() => PdfToolService.GetPageCount(inputPath), ct);
        if (totalPages == 0) throw new InvalidDataException("The PDF has no readable pages.");

        var selectedPages = string.IsNullOrWhiteSpace(pageRanges)
            ? Enumerable.Range(0, totalPages).ToList()
            : PdfToolService.ParsePageRanges(pageRanges, totalPages);
        if (selectedPages.Count == 0)
            throw new InvalidOperationException("No valid pages selected for OCR.");

        var renderOpts = new RenderOptions(Dpi: 240);
        var sb = new StringBuilder();

        for (var i = 0; i < selectedPages.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var pageIdx = selectedPages[i];
            var pngBytes = await Task.Run(() =>
            {
                using var fs = File.OpenRead(inputPath);
#pragma warning disable CA1416
                using var bmp = Conversion.ToImage(fs, page: pageIdx, options: renderOpts);
#pragma warning restore CA1416
                using var skImg = SKImage.FromBitmap(bmp);
                using var data = skImg.Encode(SKEncodedImageFormat.Png, 100);
                return data.ToArray();
            }, ct);

            var pageText = await RecognizePngBytesAsync(engine, pngBytes);
            if (selectedPages.Count > 1)
                sb.AppendLine($"===== หน้า {pageIdx + 1} =====");
            sb.AppendLine(string.IsNullOrWhiteSpace(pageText) ? "(ไม่พบข้อความในหน้านี้)" : CleanThaiSpacing(pageText));
            if (i < selectedPages.Count - 1)
                sb.AppendLine();

            progress?.Report(new ToolProgress(i + 1, selectedPages.Count));
        }

        return new OcrExtractResult(selectedPages.Count, sb.ToString().Trim(), langLabel);
    }

    private static OcrEngine? ResolveEngine(string? preferredTag)
    {
        if (!string.IsNullOrWhiteSpace(preferredTag) && !preferredTag.Equals("auto", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                var requested = new Language(preferredTag);
                if (OcrEngine.IsLanguageSupported(requested))
                    return OcrEngine.TryCreateFromLanguage(requested);

                var match = OcrEngine.AvailableRecognizerLanguages
                    .FirstOrDefault(l => l.LanguageTag.StartsWith(preferredTag, StringComparison.OrdinalIgnoreCase));
                if (match is not null)
                    return OcrEngine.TryCreateFromLanguage(match);
            }
            catch { }
        }

        // Prefer Thai if installed when auto, else user profile, else first available
        try
        {
            var th = OcrEngine.AvailableRecognizerLanguages
                .FirstOrDefault(l => l.LanguageTag.StartsWith("th", StringComparison.OrdinalIgnoreCase));
            if (th is not null)
            {
                var eng = OcrEngine.TryCreateFromLanguage(th);
                if (eng is not null) return eng;
            }
        }
        catch { }

        return OcrEngine.TryCreateFromUserProfileLanguages()
            ?? OcrEngine.AvailableRecognizerLanguages.Select(OcrEngine.TryCreateFromLanguage).FirstOrDefault(e => e is not null);
    }

    private static byte[] LoadImageAsPngBytes(string imagePath)
    {
        using var bmp = SKBitmap.Decode(imagePath)
            ?? throw new InvalidDataException($"Cannot decode image for OCR: {Path.GetFileName(imagePath)}");
        using var img = SKImage.FromBitmap(bmp);
        using var data = img.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    private static async Task<string> RecognizePngBytesAsync(OcrEngine engine, byte[] pngBytes)
    {
        using var ras = new InMemoryRandomAccessStream();
        using (var writer = new DataWriter(ras.GetOutputStreamAt(0)))
        {
            writer.WriteBytes(pngBytes);
            await writer.StoreAsync();
            await writer.FlushAsync();
            writer.DetachStream();
        }
        ras.Seek(0);

        var decoder = await BitmapDecoder.CreateAsync(ras);
        using var softwareBitmap = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied);
        var result = await engine.RecognizeAsync(softwareBitmap);

        if (result.Lines is null || result.Lines.Count == 0)
            return result.Text ?? string.Empty;

        return string.Join(Environment.NewLine, result.Lines.Select(l => l.Text));
    }

    internal static string CleanThaiSpacing(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        // Windows Thai OCR often inserts artificial spaces between adjacent Thai syllables on the same line
        return ThaiTokenSpaceRegex().Replace(raw, "");
    }

    [GeneratedRegex(@"(?<=[\u0E00-\u0E7F]) (?=[\u0E00-\u0E7F])")]
    private static partial Regex ThaiTokenSpaceRegex();
}
