using System.Security.Cryptography;
using BatchCraft.App.Services;

var failures = new List<string>();
void Assert(bool condition, string name) { if (!condition) failures.Add(name); else Console.WriteLine($"PASS {name}"); }
void Throws<T>(Action action, string name) where T : Exception { try { action(); failures.Add(name); } catch (T) { Console.WriteLine($"PASS {name}"); } }

var bytes = "BatchCraft update integrity test"u8.ToArray();
var file = Path.Combine(Path.GetTempPath(), $"batchcraft-test-{Guid.NewGuid():N}.bin");
await File.WriteAllBytesAsync(file, bytes);
var digest = "sha256:" + Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
UpdateService.ValidateDigest(digest);
await UpdateService.VerifyDigestAsync(file, digest);
Assert(File.Exists(file), "valid SHA-256 accepted");
Throws<InvalidDataException>(() => UpdateService.ValidateDigest(null), "missing digest rejected");
Throws<InvalidDataException>(() => UpdateService.ValidateDigest("sha256:1234"), "short digest rejected");

var releaseJson = $$"""{"tag_name":"v9.9.0","html_url":"https://example.test/release","assets":[{"name":"BatchCraft-Setup-v9.9.0-win-x64.exe","browser_download_url":"https://example.test/setup.exe","digest":"sha256:{{new string('a', 64)}}"},{"name":"BatchCraft-v9.9.0-win-x64.zip","browser_download_url":"https://example.test/portable.zip","digest":"sha256:{{new string('b', 64)}}"}]}""";
var uninstallerMarker = Path.Combine(AppContext.BaseDirectory, "unins000.exe");
try
{
    if (File.Exists(uninstallerMarker)) File.Delete(uninstallerMarker);
    var portableUpdate = await new UpdateService(new HttpClient(new JsonHandler(releaseJson))).CheckAsync();
    Assert(portableUpdate?.Kind == UpdatePackageKind.Portable && portableUpdate.AssetName.EndsWith(".zip"), "portable build selects ZIP");
    await File.WriteAllTextAsync(uninstallerMarker, "test marker");
    var installedUpdate = await new UpdateService(new HttpClient(new JsonHandler(releaseJson))).CheckAsync();
    Assert(installedUpdate?.Kind == UpdatePackageKind.Installer && installedUpdate.AssetName.Contains("Setup"), "installed build selects Setup EXE");
}
finally { try { File.Delete(uninstallerMarker); } catch { } }

await File.WriteAllBytesAsync(file, bytes);
try { await UpdateService.VerifyDigestAsync(file, "sha256:" + new string('0', 64)); failures.Add("mismatched digest rejected"); }
catch (InvalidDataException) { Assert(!File.Exists(file), "mismatched download deleted"); }

var service = new PdfToolService();
var work = Path.Combine(Path.GetTempPath(), $"batchcraft-pdf-test-{Guid.NewGuid():N}");
Directory.CreateDirectory(work);
try
{
    var image1 = Path.Combine(work, "ภาพ 1.png"); var image2 = Path.Combine(work, "image 2.png");
    using (var bitmap = new System.Drawing.Bitmap(120, 80)) { using var g = System.Drawing.Graphics.FromImage(bitmap); g.Clear(System.Drawing.Color.CornflowerBlue); bitmap.Save(image1); }
    using (var bitmap = new System.Drawing.Bitmap(80, 120)) { using var g = System.Drawing.Graphics.FromImage(bitmap); g.Clear(System.Drawing.Color.Orange); bitmap.Save(image2); }
    var pdf = Path.Combine(work, "รวมรูป.pdf"); await service.ImagesToPdfAsync([image1, image2], pdf);
    Assert(File.Exists(pdf) && new FileInfo(pdf).Length > 0, "images to PDF with Thai and spaces");
    var pngFolder = Path.Combine(work, "png"); var count = await service.PdfToImagesAsync(pdf, pngFolder, false);
    Assert(count == 2 && Directory.GetFiles(pngFolder, "*.png").Length == 2, "PDF to PNG page count");
    var merged = Path.Combine(work, "merged.pdf"); await service.MergePdfsAsync([pdf, pdf], merged);
    using var mergedDocument = PdfSharp.Pdf.IO.PdfReader.Open(merged, PdfSharp.Pdf.IO.PdfDocumentOpenMode.Import);
    Assert(mergedDocument.PageCount == 4, "PDF merge order and page count");

    // Test ParsePageRanges
    var parsed = PdfToolService.ParsePageRanges("1, 3-4", 4);
    Assert(parsed.SequenceEqual([0, 2, 3]), "parse page ranges 1, 3-4");

    // Test Split All Pages
    var splitFolder = Path.Combine(work, "split");
    var splitCount = await service.SplitPdfAllPagesAsync(merged, splitFolder);
    Assert(splitCount == 4 && Directory.GetFiles(splitFolder, "*.pdf").Length == 4, "split all pages into separate PDFs");

    // Test Extract Page Range
    var extractedPdf = Path.Combine(work, "extracted.pdf");
    var extractCount = await service.ExtractPdfPagesAsync(merged, "1, 3", extractedPdf);
    using var extractDoc = PdfSharp.Pdf.IO.PdfReader.Open(extractedPdf, PdfSharp.Pdf.IO.PdfDocumentOpenMode.Import);
    Assert(extractCount == 2 && extractDoc.PageCount == 2, "extract specific page range");

    // Test Rotate PDF (90 degrees clockwise for odd pages)
    var rotatedPdf = Path.Combine(work, "rotated.pdf");
    var rotateCount = await service.RotatePdfAsync(merged, rotatedPdf, 90, RotationPageScope.Odd);
    using var rotateDoc = PdfSharp.Pdf.IO.PdfReader.Open(rotatedPdf, PdfSharp.Pdf.IO.PdfDocumentOpenMode.Import);
    Assert(rotateCount == 4 && rotateDoc.Pages[0].Rotate == 90 && rotateDoc.Pages[1].Rotate == 0, "rotate PDF odd pages by 90 degrees");

    // Test Multiple PDFs to JPG
    var multiJpgFolder = Path.Combine(work, "multi_jpg");
    var multiJpgCount = await service.MultiplePdfsToImagesAsync([pdf, rotatedPdf], multiJpgFolder, true);
    Assert(multiJpgCount == 6 && Directory.GetFiles(multiJpgFolder, "*.jpg").Length == 6, "convert multiple PDFs to JPG");

    // Test Watermark PDF
    var watermarkedPdf = Path.Combine(work, "watermarked.pdf");
    var wmCount = await service.WatermarkPdfAsync(merged, watermarkedPdf, "สำเนาถูกต้อง", 48, 0.3, 45, PdfSharp.Drawing.XColors.Red, RotationPageScope.All);
    using var wmDoc = PdfSharp.Pdf.IO.PdfReader.Open(watermarkedPdf, PdfSharp.Pdf.IO.PdfDocumentOpenMode.Import);
    Assert(wmCount == 4 && wmDoc.PageCount == 4, "apply watermark with Thai text to PDF");

    // Test GetNonConflictingPath (duplicate prevention)
    var testDupPath = Path.Combine(work, "dup_test.txt");
    await File.WriteAllTextAsync(testDupPath, "first");
    var nonConflicting = PdfToolService.GetNonConflictingPath(testDupPath);
    Assert(nonConflicting.EndsWith("dup_test (1).txt"), "auto-rename duplicate filename");

    // Test ThemeService presets & color parsing
    Assert(ThemeService.All.Count == 8, "8 theme presets registered");
    Assert(ThemeService.Resolve("dark").Id == "midnight", "legacy dark resolves to midnight");
    Assert(ThemeService.Resolve("light").Id == "daylight", "legacy light resolves to daylight");
    Assert(ThemeService.Resolve("unknown").Id == "midnight", "unknown theme falls back to midnight");
    var resDict = new System.Windows.ResourceDictionary();
    foreach (var theme in ThemeService.All) ThemeService.Apply(resDict, theme);
    Assert(resDict.Contains("TabActiveShadow") && resDict.Contains("AccentHoverBrush"), "theme brushes and tab shadow applied");

    // Test Images to PDF with Fit A4 Auto + 10mm margin
    var a4Pdf = Path.Combine(work, "a4_fitted.pdf");
    await service.ImagesToPdfAsync([image1, image2], a4Pdf, null, PdfImagePageSize.FitA4Auto, 10.0);
    using var a4Doc = PdfSharp.Pdf.IO.PdfReader.Open(a4Pdf, PdfSharp.Pdf.IO.PdfDocumentOpenMode.Import);
    var p0 = a4Doc.Pages[0];
    var p1 = a4Doc.Pages[1];
    Assert(a4Doc.PageCount == 2 && Math.Abs(p0.Width.Millimeter - 297) < 1 && Math.Abs(p0.Height.Millimeter - 210) < 1 && Math.Abs(p1.Width.Millimeter - 210) < 1 && Math.Abs(p1.Height.Millimeter - 297) < 1, "images to PDF fits wide/tall images to A4 auto orientation");

    // Test DPI control in MultiplePdfsToImagesAsync
    var dpi150Dir = Path.Combine(work, "dpi150");
    var dpi300Dir = Path.Combine(work, "dpi300");
    await service.MultiplePdfsToImagesAsync([a4Pdf], dpi150Dir, false, null, null, 150);
    await service.MultiplePdfsToImagesAsync([a4Pdf], dpi300Dir, false, null, null, 300);
    using var bmp150 = new System.Drawing.Bitmap(Directory.GetFiles(dpi150Dir, "*.png")[0]);
    using var bmp300 = new System.Drawing.Bitmap(Directory.GetFiles(dpi300Dir, "*.png")[0]);
    Assert(bmp300.Width > bmp150.Width && bmp300.Height > bmp150.Height, "higher DPI outputs higher resolution PNG");

    // Test Protect & Unlock PDF
    var protectedPdf = Path.Combine(work, "protected.pdf");
    await service.ProtectPdfAsync(a4Pdf, protectedPdf, "secret123", "owner456", allowPrint: true, allowCopy: false, allowModify: false);
    Throws<Exception>(() => PdfSharp.Pdf.IO.PdfReader.Open(protectedPdf, PdfSharp.Pdf.IO.PdfDocumentOpenMode.Import), "protected PDF rejects opening without password");
    using (var openedProtected = PdfSharp.Pdf.IO.PdfReader.Open(protectedPdf, "secret123", PdfSharp.Pdf.IO.PdfDocumentOpenMode.Import))
    {
        Assert(openedProtected.PageCount == 2, "protected PDF opens with user password");
    }
    var unlockedPdf = Path.Combine(work, "unlocked.pdf");
    var unlockPages = await service.UnlockPdfAsync(protectedPdf, unlockedPdf, "secret123");
    using var openedUnlocked = PdfSharp.Pdf.IO.PdfReader.Open(unlockedPdf, PdfSharp.Pdf.IO.PdfDocumentOpenMode.Import);
    Assert(unlockPages == 2 && openedUnlocked.PageCount == 2, "unlocked PDF opens without password");

    // === v2.3.0 NEW FEATURE TESTS ===

    // 1. Compress PDF + Grayscale
    var compressedPdf = Path.Combine(work, "compressed.pdf");
    var compRes = await service.CompressPdfAsync(merged, compressedPdf, CompressPreset.Balanced, grayscale: true);
    using (var compDoc = PdfSharp.Pdf.IO.PdfReader.Open(compressedPdf, PdfSharp.Pdf.IO.PdfDocumentOpenMode.Import))
        Assert(compRes.PageCount == 4 && compDoc.PageCount == 4 && compRes.CompressedBytes > 0, "compress PDF with grayscale succeeds");

    // 2. Add Page Numbers (skip first page)
    var numberedPdf = Path.Combine(work, "numbered.pdf");
    var numPages = await service.AddPageNumbersAsync(merged, numberedPdf, PageNumberPosition.BottomCenter, "หน้า {page} / {total}", 1, skipFirstPage: true);
    using (var numDoc = PdfSharp.Pdf.IO.PdfReader.Open(numberedPdf, PdfSharp.Pdf.IO.PdfDocumentOpenMode.Import))
        Assert(numPages == 4 && numDoc.PageCount == 4, "add page numbers with Thai format");

    // 3. Delete PDF Pages
    var deletedPdf = Path.Combine(work, "deleted.pdf");
    var keptPages = await service.DeletePdfPagesAsync(merged, "2, 4", deletedPdf);
    using (var delDoc = PdfSharp.Pdf.IO.PdfReader.Open(deletedPdf, PdfSharp.Pdf.IO.PdfDocumentOpenMode.Import))
        Assert(keptPages == 2 && delDoc.PageCount == 2, "delete specific PDF pages");

    // 4. Visual Organize PDF Pages (reorder + rotate)
    var organizedPdf = Path.Combine(work, "organized.pdf");
    var orgPages = await service.OrganizePdfPagesAsync(merged, [new PageTransformSpec(3, 90), new PageTransformSpec(0, 180)], organizedPdf);
    using (var orgDoc = PdfSharp.Pdf.IO.PdfReader.Open(organizedPdf, PdfSharp.Pdf.IO.PdfDocumentOpenMode.Import))
        Assert(orgPages == 2 && orgDoc.PageCount == 2 && orgDoc.Pages[0].Rotate == 90 && orgDoc.Pages[1].Rotate == 180, "organize PDF reorders and rotates pages");

    // 5. Image Watermark (PNG logo with opacity) & Batch Watermark
    var imgWmDir = Path.Combine(work, "batch_wm");
    var wmOpts = new WatermarkOptions { IsImageWatermark = true, ImagePath = image1, ImageScalePercent = 30, Opacity = 0.4, AngleDegrees = 0, Position = WatermarkPosition.BottomRight };
    var batchWmCount = await service.BatchWatermarkPdfsAsync([pdf, a4Pdf], imgWmDir, wmOpts);
    Assert(batchWmCount == 2 && Directory.GetFiles(imgWmDir, "*-watermarked.pdf").Length == 2, "batch image watermark on multiple PDFs");

    // 6. Batch Rotate & Batch Protect/Unlock
    var batchRotDir = Path.Combine(work, "batch_rot");
    var batchRotCount = await service.BatchRotatePdfsAsync([pdf, a4Pdf], batchRotDir, 90, RotationPageScope.All);
    Assert(batchRotCount == 2 && Directory.GetFiles(batchRotDir, "*-rotated.pdf").Length == 2, "batch rotate multiple PDFs");

    var batchProtDir = Path.Combine(work, "batch_prot");
    var batchProtCount = await service.BatchProtectPdfsAsync([pdf, a4Pdf], batchProtDir, "pass999");
    var protFiles = Directory.GetFiles(batchProtDir, "*-protected.pdf");
    Assert(batchProtCount == 2 && protFiles.Length == 2, "batch protect multiple PDFs");

    var batchUnlDir = Path.Combine(work, "batch_unl");
    var batchUnlCount = await service.BatchUnlockPdfsAsync(protFiles, batchUnlDir, "pass999");
    Assert(batchUnlCount == 2 && Directory.GetFiles(batchUnlDir, "*-unlocked.pdf").Length == 2, "batch unlock multiple PDFs");

    // 7. Metadata Edit & Clean
    var metaPdf = Path.Combine(work, "meta.pdf");
    await service.UpdateMetadataAsync(pdf, metaPdf, cleanAll: false, title: "Test Doc", author: "Nikon", subject: "QA", keywords: "pdf");
    var metaRead = PdfToolService.GetMetadata(metaPdf);
    Assert(metaRead.Title == "Test Doc" && metaRead.Author == "Nikon", "update and read PDF metadata");

    var cleanedPdf = Path.Combine(work, "cleaned.pdf");
    await service.UpdateMetadataAsync(metaPdf, cleanedPdf, cleanAll: true);
    var cleanedRead = PdfToolService.GetMetadata(cleanedPdf);
    Assert(string.IsNullOrEmpty(cleanedRead.Title) && string.IsNullOrEmpty(cleanedRead.Author), "clean PDF metadata removes sensitive fields");

    // 8. WebP Image -> PDF + Folder Expansion
    var webpPath = Path.Combine(work, "sample.webp");
    using (var skBmp = new SkiaSharp.SKBitmap(100, 100))
    {
        skBmp.Erase(SkiaSharp.SKColors.Teal);
        using var skImg = SkiaSharp.SKImage.FromBitmap(skBmp);
        using var webpData = skImg.Encode(SkiaSharp.SKEncodedImageFormat.Webp, 85);
        await File.WriteAllBytesAsync(webpPath, webpData.ToArray());
    }
    var webpPdf = Path.Combine(work, "webp.pdf");
    await service.ImagesToPdfAsync([webpPath], webpPdf);
    Assert(File.Exists(webpPdf) && PdfToolService.GetPageCount(webpPdf) == 1, "WebP image converts to PDF");
    var expanded = PdfToolService.ExpandFilesAndFolders([work], [".webp"], allowFolders: true);
    Assert(expanded.Count == 1 && expanded[0].EndsWith("sample.webp"), "folder expansion discovers nested files");

    // 9. CancellationToken support
    using (var cts = new CancellationTokenSource())
    {
        cts.Cancel();
        var cancelled = false;
        try { await service.MultiplePdfsToImagesAsync([merged], Path.Combine(work, "cancel_out"), true, ct: cts.Token); }
        catch (OperationCanceledException) { cancelled = true; }
        Assert(cancelled, "CancellationToken aborts PDF conversion");
    }

    // 10. LicenseVault ECDSA P-256 Offline Verifier + Machine ID
    using (var testEcdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256))
    {
        var pubPem = testEcdsa.ExportSubjectPublicKeyInfoPem();
        var localMid = LicenseVerifier.GetMachineId();
        var payloadJson = $$"""{"v":1,"id":"BCPRO-20261128-TEST01","app":"BatchCraft","tier":"PRO","name":"คุณทดสอบ","mid":"{{localMid}}","iat":"2026-11-28","exp":null}""";
        var payloadB64 = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(payloadJson)).Replace('+', '-').Replace('/', '_').TrimEnd('=');
        var sig = testEcdsa.SignData(System.Text.Encoding.UTF8.GetBytes(payloadB64), HashAlgorithmName.SHA256);
        var sigB64 = Convert.ToBase64String(sig).Replace('+', '-').Replace('/', '_').TrimEnd('=');
        var signedKey = $"BCPRO-{payloadB64}.{sigB64}";

        var ok = LicenseVerifier.Verify(signedKey, localMid, pubPem);
        Assert(ok.IsPro && ok.SupporterName == "คุณทดสอบ" && ok.Serial == "BCPRO-20261128-TEST01", "LicenseVault ECDSA P-256 valid key unlocks PRO");

        var wrongMid = LicenseVerifier.Verify(signedKey, "AAAA-BBBB-CCCC-DDDD", pubPem);
        Assert(!wrongMid.IsPro, "LicenseVault key rejects mismatched Machine ID");

        var tampered = LicenseVerifier.Verify(signedKey[..^2] + "XX", localMid, pubPem);
        Assert(!tampered.IsPro, "LicenseVault key rejects tampered signature");

        var wrongPrefix = LicenseVerifier.Verify($"LLPRO-{payloadB64}.{sigB64}", localMid, pubPem);
        Assert(!wrongPrefix.IsPro, "LicenseVault key rejects wrong app prefix");
    }

    // 11. PromptPay QR (฿199) + FeedbackService
    var ppPayload = PromptPayQrService.BuildPayload(DonationConfig.PromptPayId, 199m);
    var ppPng = PromptPayQrService.GenerateQrPngBytes(DonationConfig.PromptPayId, 199m, 8);
    Assert(ppPayload.Contains("5406199.00") && ppPng is { Length: > 100 }, "PromptPay ฿199 QR payload and PNG generated");

    var fbLogPath = Path.Combine(work, "error.log");
    var fbSvc = new FeedbackService(new HttpClient(new JsonHandler("""{"success":true,"message":"ok"}""")), fbLogPath);
    fbSvc.AppendErrorLog("UnitTest", new InvalidOperationException("Simulated error"));
    Assert(fbSvc.GetDiagnosticLogTail(10).Contains("Simulated error"), "FeedbackService logs and reads error diagnostics");
    var fbRes = await fbSvc.SubmitFeedbackAsync(new FeedbackSubmission { Title = "Test", Description = "Body" }, "https://example.test/webhook");
    Assert(fbRes.Success, "FeedbackService submits feedback payload");
    var slipRes = await fbSvc.SubmitProKeyRequestAsync(new ProKeyRequestSubmission { SupporterName = "Test", ContactEmailOrLine = "test@example.com", PaidAmountThb = 199m, MachineId = "1111-2222-3333-4444", SlipBase64 = "AAAA" }, "https://example.test/webhook");
    Assert(slipRes.Success, "FeedbackService submits ฿199 PRO slip request");

    // 12. ThemeService Dot-Grid Canvas & Paper Shadow resources
    Assert(resDict.Contains("CanvasDotGridBrush") && resDict.Contains("PaperDropShadow"), "theme dot-grid canvas brush and paper shadow applied");

    // 13. Tiled Watermark + Official Thai Certified Stamp + Circular Seal
    var tiledStampPdf = Path.Combine(work, "tiled_stamp.pdf");
    await service.WatermarkPdfAsync(merged, tiledStampPdf, new WatermarkOptions
    {
        Text = "สำเนาถูกต้อง",
        StampStyle = StampStyle.OfficialCertifiedWithDate,
        IsTiledPattern = true,
        Color = PdfSharp.Drawing.XColors.RoyalBlue,
        Opacity = 0.5
    });
    Assert(PdfToolService.GetPageCount(tiledStampPdf) == 4 && PdfToolService.GetThaiBuddhistDateString(new DateTime(2026, 12, 21)).Contains("2569"), "tiled official Thai rubber stamp with Buddhist Era date");

    var sealPdf = Path.Combine(work, "circular_seal.pdf");
    await service.WatermarkPdfAsync(pdf, sealPdf, new WatermarkOptions
    {
        Text = "PAID",
        StampStyle = StampStyle.CircularSeal,
        Color = PdfSharp.Drawing.XColors.Crimson
    });
    Assert(PdfToolService.GetPageCount(sealPdf) == 2, "circular rubber seal stamp");

    // 14. Page Numbers with Decorative Double Formal Border & Header Bar
    var borderedPdf = Path.Combine(work, "bordered.pdf");
    await service.AddPageNumbersAsync(merged, borderedPdf, PageNumberPosition.BottomRight, "หน้า {page}/{total}", 1, false, 11, 14, null, null, default, PageBorderStyle.DoubleFormal, "บริษัท ทดสอบ จำกัด", drawHeaderFooterBar: true);
    Assert(PdfToolService.GetPageCount(borderedPdf) == 4, "page numbers with formal double border and header bar");

    // 15. White-Background Signature Removal + Interactive Sign & True PDF Redaction
    var sigRawPath = Path.Combine(work, "raw_sig.png");
    using (var sigBmp = new SkiaSharp.SKBitmap(120, 60))
    {
        sigBmp.Erase(SkiaSharp.SKColors.White);
        using (var c = new SkiaSharp.SKCanvas(sigBmp))
        using (var p = new SkiaSharp.SKPaint { Color = new SkiaSharp.SKColor(20, 50, 180), StrokeWidth = 5, Style = SkiaSharp.SKPaintStyle.Stroke })
            c.DrawLine(15, 30, 105, 30, p);
        using var img = SkiaSharp.SKImage.FromBitmap(sigBmp);
        await File.WriteAllBytesAsync(sigRawPath, img.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100).ToArray());
    }
    var transparentSigBytes = PdfToolService.RemoveWhiteBackgroundToPng(sigRawPath);
    using (var checkSig = SkiaSharp.SKBitmap.Decode(transparentSigBytes))
        Assert(checkSig.GetPixel(2, 2).Alpha == 0 && checkSig.GetPixel(60, 30).Alpha > 200, "signature white background auto-removed to transparent PNG");

    var signedRedactedPdf = Path.Combine(work, "signed_redacted.pdf");
    await service.ApplySignaturesAndRedactionsAsync(pdf, signedRedactedPdf, [
        new PdfOverlayAnnotation { PageIndex = 0, Kind = OverlayAnnotationKind.SignatureOrImage, NormX = 0.5, NormY = 0.7, NormW = 0.3, NormH = 0.15, ImagePngBytes = transparentSigBytes },
        new PdfOverlayAnnotation { PageIndex = 1, Kind = OverlayAnnotationKind.TrueRedaction, NormX = 0.25, NormY = 0.25, NormW = 0.5, NormH = 0.5, ColorHex = "#000000" }
    ]);
    Assert(PdfToolService.GetPageCount(signedRedactedPdf) == 2, "apply signature and true redaction");
    using (var fsRed = File.OpenRead(signedRedactedPdf))
    {
#pragma warning disable CA1416
        using var redCheckBmp = PDFtoImage.Conversion.ToImage(fsRed, page: 1);
#pragma warning restore CA1416
        var centerPx = redCheckBmp.GetPixel(redCheckBmp.Width / 2, redCheckBmp.Height / 2);
        Assert(centerPx.Red < 10 && centerPx.Green < 10 && centerPx.Blue < 10, "true redaction burns solid black over target pixel area");
    }

    // 16. Normalize to A4, Auto-Crop & N-up (2-in-1 and 4-in-1)
    var nup2Pdf = Path.Combine(work, "nup2.pdf");
    var nup2Sheets = await service.NormalizeAndLayoutPdfAsync(merged, nup2Pdf, new PdfLayoutOptions { NUpPagesPerSheet = 2, DrawCellBorders = true });
    var nup4Pdf = Path.Combine(work, "nup4.pdf");
    var nup4Sheets = await service.NormalizeAndLayoutPdfAsync(merged, nup4Pdf, new PdfLayoutOptions { NUpPagesPerSheet = 4, AutoCropMargins = true, DrawCellBorders = true });
    Assert(nup2Sheets == 2 && PdfToolService.GetPageCount(nup2Pdf) == 2 && nup4Sheets == 1 && PdfToolService.GetPageCount(nup4Pdf) == 1, "2-in-1 and 4-in-1 N-up layout with auto-crop");

    // 17. One-Click Workflow Recipe Pipeline
    var wfOutDir = Path.Combine(work, "workflow_out");
    var wfCount = await service.RunWorkflowRecipeAsync([pdf], wfOutDir, new WorkflowRecipeOptions
    {
        NormalizeToA4 = true,
        ApplyWatermarkOrStamp = true,
        Watermark = new WatermarkOptions { Text = "สำเนาถูกต้อง", StampStyle = StampStyle.FramedDoubleBox },
        AddPageNumbers = true,
        PageBorder = PageBorderStyle.CornerMarks,
        CleanMetadata = true,
        CompressPdf = true,
        CompressPreset = CompressPreset.Balanced,
        ProtectWithPassword = true,
        Password = "wf199"
    });
    var wfFile = Path.Combine(wfOutDir, "รวมรูป-workflow.pdf");
    using (var wfDoc = PdfSharp.Pdf.IO.PdfReader.Open(wfFile, "wf199", PdfSharp.Pdf.IO.PdfDocumentOpenMode.Import))
        Assert(wfCount == 1 && wfDoc.PageCount == 2, "one-click workflow pipeline executes all chained steps and encrypts output");

    // 18. Offline OCR Thai spacing cleaner & live Windows Media OCR
    Assert(OcrService.CleanThaiSpacing("สำ เนา ถูก ต้อง 123") == "สำเนาถูกต้อง 123", "Thai OCR spacing cleaner merges split Thai syllables");
    if (OcrService.GetAvailableLanguages().Any(l => l.Tag != "auto"))
    {
        var ocrImgPath = Path.Combine(work, "ocr_sample.png");
        using (var ocrBmp = new SkiaSharp.SKBitmap(420, 120))
        {
            ocrBmp.Erase(SkiaSharp.SKColors.White);
            using var canvas = new SkiaSharp.SKCanvas(ocrBmp);
            using var tf = SkiaSharp.SKTypeface.FromFamilyName("Arial", SkiaSharp.SKFontStyle.Bold);
            using var font = new SkiaSharp.SKFont(tf, 44);
            using var paint = new SkiaSharp.SKPaint { Color = SkiaSharp.SKColors.Black, IsAntialias = true };
            canvas.DrawText("BATCHCRAFT 2026", 24, 76, SkiaSharp.SKTextAlign.Left, font, paint);
            using var skImg = SkiaSharp.SKImage.FromBitmap(ocrBmp);
            await File.WriteAllBytesAsync(ocrImgPath, skImg.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100).ToArray());
        }
        var ocrRes = await new OcrService().ExtractTextFromFileAsync(ocrImgPath, "en");
        Assert(ocrRes.ExtractedText.Contains("2026", StringComparison.OrdinalIgnoreCase) || ocrRes.ExtractedText.Contains("BATCH", StringComparison.OrdinalIgnoreCase), "Windows Media Offline OCR extracts text from image");
    }
}
finally { try { Directory.Delete(work, true); } catch { } }

if (failures.Count == 0) { Console.WriteLine("ALL TESTS PASSED"); return 0; }
Console.Error.WriteLine("FAILED: " + string.Join(", ", failures)); return 1;

file sealed class JsonHandler(string json) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent(json) });
}
