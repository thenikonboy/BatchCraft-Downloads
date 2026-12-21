using System.Collections.ObjectModel;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using BatchCraft.App.Services;
using BatchCraft.App.Views;
using PdfSharp.Drawing;

namespace BatchCraft.App;

public partial class MainWindow
{
    public ObservableCollection<FileListItem> WorkflowPdfFiles { get; } = [];

    private void InitProTools()
    {
        WorkflowPdfList.ItemsSource = WorkflowPdfFiles;
        OcrLanguageCombo.Items.Clear();
        OcrLanguageCombo.Items.Add(new ComboBoxItem { Content = "อัตโนมัติ (ไทย / อังกฤษตามเครื่อง)", Tag = "auto", IsSelected = true });
        foreach (var (tag, display) in OcrService.GetAvailableLanguages())
        {
            if (tag == "auto") continue;
            OcrLanguageCombo.Items.Add(new ComboBoxItem { Content = display, Tag = tag });
        }
    }

    private void ProSubTool_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string tagStr } && int.TryParse(tagStr, out var idx))
            SelectProSubTool(idx);
    }

    private void SelectProSubTool(int index)
    {
        if (!IsInitialized) return;
        CompressSubPanel.Visibility = index == 0 ? Visibility.Visible : Visibility.Collapsed;
        PageNumbersSubPanel.Visibility = index == 1 ? Visibility.Visible : Visibility.Collapsed;
        SignRedactSubPanel.Visibility = index == 2 ? Visibility.Visible : Visibility.Collapsed;
        LayoutSubPanel.Visibility = index == 3 ? Visibility.Visible : Visibility.Collapsed;
        OcrSubPanel.Visibility = index == 4 ? Visibility.Visible : Visibility.Collapsed;
        WorkflowSubPanel.Visibility = index == 5 ? Visibility.Visible : Visibility.Collapsed;
        MetadataSubPanel.Visibility = index == 6 ? Visibility.Visible : Visibility.Collapsed;

        SetChoice(SubCompressBtn, index == 0);
        SetChoice(SubPageNumBtn, index == 1);
        SetChoice(SubSignRedactBtn, index == 2);
        SetChoice(SubLayoutBtn, index == 3);
        SetChoice(SubOcrBtn, index == 4);
        SetChoice(SubWorkflowBtn, index == 5);
        SetChoice(SubMetaBtn, index == 6);
    }

    // === SUB 0: COMPRESS PDF ===
    private void PickCompressPdf_Click(object s, RoutedEventArgs e)
    {
        var files = PickFiles("PDF files (*.pdf)|*.pdf", false, settings.LastInputFolder);
        if (files.Length > 0) SetCompressPdfInput(files[0]);
    }

    private void CompressPdf_Drop(object s, System.Windows.DragEventArgs e)
    {
        ResetDropZoneGlow(s);
        var pdf = DroppedFiles(e).FirstOrDefault(IsPdf);
        if (pdf is null) { ShowError(T("พื้นที่นี้รับเฉพาะไฟล์ PDF", "Only PDF files are accepted here.")); return; }
        SetCompressPdfInput(pdf);
    }

    private void SetCompressPdfInput(string file)
    {
        CompressInputText.Text = file;
        CompressResultCard.Visibility = Visibility.Collapsed;
        RememberInputFolder(file);
        _ = LoadPdfPreviewAsync(file, 0, CompressPreviewImage, CompressPreviewEmpty);
    }

    private async void StartCompress_Click(object s, RoutedEventArgs e)
    {
        if (!RequirePro(ProFeature.CompressPdf)) return;
        var inputPdf = CompressInputText.Text;
        if (!File.Exists(inputPdf)) { ShowError(T("กรุณาเลือกไฟล์ PDF ก่อน", "Please select a PDF file first.")); return; }

        var outputPdf = PickOutputPdf($"{Path.GetFileNameWithoutExtension(inputPdf)}-compressed.pdf");
        if (outputPdf is null) return;

        var preset = CompressHighOption.IsChecked == true ? CompressPreset.HighQuality
                   : CompressSmallestOption.IsChecked == true ? CompressPreset.Smallest
                   : CompressPreset.Balanced;
        var grayscale = CompressGrayscaleCheck.IsChecked == true;

        await RunTool(async (progress, ct) =>
        {
            var res = await PdfTools.CompressPdfAsync(inputPdf, outputPdf, preset, grayscale, progress, ct);
            var origStr = PdfToolService.FormatFileSize(res.OriginalBytes);
            var compStr = PdfToolService.FormatFileSize(res.CompressedBytes);
            var msg = T(
                $"✓ บีบอัดสำเร็จ {res.PageCount} หน้า • {origStr} → {compStr} (ลดลง {res.ReductionPercent:F1}%)",
                $"✓ Compressed {res.PageCount} page(s) • {origStr} → {compStr} ({res.ReductionPercent:F1}% saved)");
            Dispatcher.Invoke(() =>
            {
                CompressResultText.Text = msg;
                CompressResultCard.Visibility = Visibility.Visible;
            });
            return new ToolResult(res.PageCount, Path.GetDirectoryName(outputPdf)!, msg);
        });
    }

    // === SUB 1: PAGE NUMBERS, HEADER & DECORATIVE PAGE BORDERS ===
    private void PickPageNumPdf_Click(object s, RoutedEventArgs e)
    {
        var files = PickFiles("PDF files (*.pdf)|*.pdf", false, settings.LastInputFolder);
        if (files.Length > 0) SetPageNumPdfInput(files[0]);
    }

    private void PageNumPdf_Drop(object s, System.Windows.DragEventArgs e)
    {
        ResetDropZoneGlow(s);
        var pdf = DroppedFiles(e).FirstOrDefault(IsPdf);
        if (pdf is null) { ShowError(T("พื้นที่นี้รับเฉพาะไฟล์ PDF", "Only PDF files are accepted here.")); return; }
        SetPageNumPdfInput(pdf);
    }

    private void SetPageNumPdfInput(string file)
    {
        PageNumInputText.Text = file;
        RememberInputFolder(file);
        _ = LoadPdfPreviewAsync(file, 0, PageNumPreviewImage, PageNumPreviewEmpty);
    }

    private void PageNumPreset_Click(object s, RoutedEventArgs e)
    {
        if (s is System.Windows.Controls.Button { Content: string txt })
            PageNumFormatText.Text = txt;
    }

    private async void StartPageNumbers_Click(object s, RoutedEventArgs e)
    {
        if (!RequirePro(ProFeature.PageNumbers)) return;
        var inputPdf = PageNumInputText.Text;
        if (!File.Exists(inputPdf)) { ShowError(T("กรุณาเลือกไฟล์ PDF ก่อน", "Please select a PDF file first.")); return; }

        var outputPdf = PickOutputPdf($"{Path.GetFileNameWithoutExtension(inputPdf)}-numbered.pdf");
        if (outputPdf is null) return;

        var pos = PageNumPositionCombo.SelectedIndex switch
        {
            1 => PageNumberPosition.BottomRight,
            2 => PageNumberPosition.BottomLeft,
            3 => PageNumberPosition.TopCenter,
            4 => PageNumberPosition.TopRight,
            5 => PageNumberPosition.TopLeft,
            _ => PageNumberPosition.BottomCenter
        };
        var borderStyle = PageBorderStyleCombo.SelectedIndex switch
        {
            1 => PageBorderStyle.SingleLine,
            2 => PageBorderStyle.DoubleFormal,
            3 => PageBorderStyle.CornerMarks,
            _ => PageBorderStyle.None
        };
        var format = PageNumFormatText.Text;
        var headerText = PageHeaderText.Text?.Trim();
        var drawDivider = PageNumDividerBarCheck.IsChecked == true;
        if (!int.TryParse(PageNumStartText.Text.Trim(), out var startNum)) startNum = 1;
        if (!double.TryParse(PageNumFontSizeText.Text.Trim(), out var fontSize)) fontSize = 11;
        var skipFirst = PageNumSkipFirstCheck.IsChecked == true;

        await RunTool(async (progress, ct) =>
        {
            var count = await PdfTools.AddPageNumbersAsync(
                inputPdf, outputPdf, pos, format, startNum, skipFirst, fontSize, 12, null, progress, ct,
                borderStyle, headerText, drawDivider);
            return new ToolResult(count, Path.GetDirectoryName(outputPdf)!);
        });
    }

    // === SUB 2: INTERACTIVE SIGN & TRUE REDACT STUDIO ===
    private void PickSignRedactPdf_Click(object s, RoutedEventArgs e)
    {
        var files = PickFiles("PDF files (*.pdf)|*.pdf", false, settings.LastInputFolder);
        if (files.Length > 0) SetSignRedactPdfInput(files[0]);
    }

    private void SignRedactPdf_Drop(object s, System.Windows.DragEventArgs e)
    {
        ResetDropZoneGlow(s);
        var pdf = DroppedFiles(e).FirstOrDefault(IsPdf);
        if (pdf is null) { ShowError(T("พื้นที่นี้รับเฉพาะไฟล์ PDF", "Only PDF files are accepted here.")); return; }
        SetSignRedactPdfInput(pdf);
    }

    private void SetSignRedactPdfInput(string file)
    {
        SignRedactInputText.Text = file;
        RememberInputFolder(file);
        _ = LoadPdfPreviewAsync(file, 0, SignRedactPreviewImage, SignRedactPreviewEmpty);
    }

    private void OpenSignRedactStudio_Click(object s, RoutedEventArgs e)
    {
        if (!RequirePro(ProFeature.SignAndRedact)) return;
        var inputPdf = SignRedactInputText.Text;
        if (!File.Exists(inputPdf)) { ShowError(T("กรุณาเลือกไฟล์ PDF ก่อนเปิดสตูดิโอเซ็นเอกสาร", "Please select a PDF file first.")); return; }

        var win = new SignRedactWindow(inputPdf, PdfTools, PickOutputPdf, ThemeService.Resolve(settings.Theme)) { Owner = this };
        if (win.ShowDialog() == true && !string.IsNullOrWhiteSpace(win.SavedOutputPath))
        {
            latestOutputFolder = Path.GetDirectoryName(win.SavedOutputPath);
            OpenOutputButton.Visibility = Visibility.Visible;
            var msg = T($"✓ บันทึกไฟล์ที่เซ็น/คาดดำแล้ว: {Path.GetFileName(win.SavedOutputPath)}", $"✓ Saved signed/redacted PDF: {Path.GetFileName(win.SavedOutputPath)}");
            GlobalStatus.Text = msg;
            ShowSuccessToast(msg);
        }
    }

    // === SUB 3: NORMALIZE A4, AUTO-CROP & N-UP (2-IN-1 / 4-IN-1) ===
    private void PickLayoutPdf_Click(object s, RoutedEventArgs e)
    {
        var files = PickFiles("PDF files (*.pdf)|*.pdf", false, settings.LastInputFolder);
        if (files.Length > 0) SetLayoutPdfInput(files[0]);
    }

    private void LayoutPdf_Drop(object s, System.Windows.DragEventArgs e)
    {
        ResetDropZoneGlow(s);
        var pdf = DroppedFiles(e).FirstOrDefault(IsPdf);
        if (pdf is null) { ShowError(T("พื้นที่นี้รับเฉพาะไฟล์ PDF", "Only PDF files are accepted here.")); return; }
        SetLayoutPdfInput(pdf);
    }

    private void SetLayoutPdfInput(string file)
    {
        LayoutInputText.Text = file;
        RememberInputFolder(file);
        _ = LoadPdfPreviewAsync(file, 0, LayoutPreviewImage, LayoutPreviewEmpty);
    }

    private async void StartLayoutPdf_Click(object s, RoutedEventArgs e)
    {
        if (!RequirePro(ProFeature.PageLayoutAndCrop)) return;
        var inputPdf = LayoutInputText.Text;
        if (!File.Exists(inputPdf)) { ShowError(T("กรุณาเลือกไฟล์ PDF ก่อน", "Please select a PDF file first.")); return; }

        var nUp = Layout4UpOption.IsChecked == true ? 4 : Layout2UpOption.IsChecked == true ? 2 : 1;
        var suffix = nUp == 1 ? "-a4.pdf" : $"-{nUp}up.pdf";
        var outputPdf = PickOutputPdf($"{Path.GetFileNameWithoutExtension(inputPdf)}{suffix}");
        if (outputPdf is null) return;

        var opts = new PdfLayoutOptions
        {
            NUpPagesPerSheet = nUp,
            AutoCropMargins = LayoutAutoCropCheck.IsChecked == true,
            DrawCellBorders = LayoutDrawCellBorderCheck.IsChecked == true,
            ForcePortrait = LayoutForcePortraitCheck.IsChecked == true,
            MarginMm = 10
        };

        await RunTool(async (progress, ct) =>
        {
            var sheets = await PdfTools.NormalizeAndLayoutPdfAsync(inputPdf, outputPdf, opts, progress, ct);
            return new ToolResult(sheets, Path.GetDirectoryName(outputPdf)!, T($"✓ จัดหน้า A4 สำเร็จ ({sheets} แผ่น)", $"✓ Formatted A4 layout ({sheets} sheet(s))"));
        });
    }

    // === SUB 4: OFFLINE THAI/ENGLISH OCR ===
    private void PickOcrFile_Click(object s, RoutedEventArgs e)
    {
        var files = PickFiles("PDF & Image files|*.pdf;*.png;*.jpg;*.jpeg;*.webp;*.bmp;*.tif;*.tiff", false, settings.LastInputFolder);
        if (files.Length > 0) SetOcrFileInput(files[0]);
    }

    private void OcrFile_Drop(object s, System.Windows.DragEventArgs e)
    {
        ResetDropZoneGlow(s);
        var file = DroppedFiles(e).FirstOrDefault(f => IsPdf(f) || PdfToolService.SupportedImageExtensions.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase));
        if (file is null) { ShowError(T("รองรับไฟล์ PDF หรือรูปภาพเท่านั้น", "Only PDF or image files are accepted.")); return; }
        SetOcrFileInput(file);
    }

    private void SetOcrFileInput(string file)
    {
        OcrInputText.Text = file;
        RememberInputFolder(file);
    }

    private async void StartOcr_Click(object s, RoutedEventArgs e)
    {
        if (!RequirePro(ProFeature.OfflineOcr)) return;
        var input = OcrInputText.Text;
        if (!File.Exists(input)) { ShowError(T("กรุณาเลือกไฟล์ PDF หรือรูปภาพก่อน", "Please select a PDF or image file first.")); return; }

        var langTag = (OcrLanguageCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "auto";
        var range = OcrPageRangeText.Text?.Trim();

        await RunTool(async (progress, ct) =>
        {
            var res = await ocrService.ExtractTextFromFileAsync(input, langTag, range, progress, ct);
            Dispatcher.Invoke(() => OcrOutputBox.Text = res.ExtractedText);
            return new ToolResult(res.ProcessedPages, Path.GetDirectoryName(input)!,
                T($"✓ ดึงข้อความ OCR สำเร็จ {res.ProcessedPages} หน้า (ภาษา: {res.LanguageUsed})", $"✓ Extracted OCR text from {res.ProcessedPages} page(s) ({res.LanguageUsed})"));
        });
    }

    private void CopyOcrText_Click(object s, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(OcrOutputBox.Text)) return;
        try
        {
            System.Windows.Clipboard.SetText(OcrOutputBox.Text);
            ShowSuccessToast(T("คัดลอกข้อความ OCR ลงคลิปบอร์ดแล้ว", "Copied OCR text to clipboard"));
        }
        catch { }
    }

    private void SaveOcrText_Click(object s, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(OcrOutputBox.Text)) return;
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Filter = "Text files (*.txt)|*.txt",
            FileName = string.IsNullOrWhiteSpace(OcrInputText.Text)
                ? "ocr-extracted.txt"
                : $"{Path.GetFileNameWithoutExtension(OcrInputText.Text)}-ocr.txt",
            DefaultExt = ".txt",
            InitialDirectory = PreferredOutputFolder()
        };
        if (dlg.ShowDialog() != true) return;
        File.WriteAllText(dlg.FileName, OcrOutputBox.Text, Encoding.UTF8);
        latestOutputFolder = Path.GetDirectoryName(dlg.FileName);
        ShowSuccessToast(T($"บันทึกไฟล์ข้อความแล้ว: {Path.GetFileName(dlg.FileName)}", $"Saved text: {Path.GetFileName(dlg.FileName)}"));
    }

    // === SUB 5: ONE-CLICK WORKFLOW RECIPES ===
    private void PickWorkflowPdfs_Click(object s, RoutedEventArgs e) => AddWorkflowPdfs(PickFiles("PDF files (*.pdf)|*.pdf", true, settings.LastInputFolder));

    private void WorkflowPdf_Drop(object s, System.Windows.DragEventArgs e)
    {
        ResetDropZoneGlow(s);
        var pdfs = PdfToolService.ExpandFilesAndFolders(DroppedFiles(e), [".pdf"], allowFolders: true);
        if (pdfs.Count == 0) { ShowError(T("วางไฟล์ PDF เท่านั้น", "Drop PDF file(s) only.")); return; }
        AddWorkflowPdfs(pdfs);
    }

    private void AddWorkflowPdfs(IEnumerable<string> files)
    {
        var accepted = files.Where(IsPdf).ToList();
        AddUniqueItems(WorkflowPdfFiles, accepted, isPdf: true);
        if (accepted.Count > 0) RememberInputFolder(accepted[0]);
    }

    private void RemoveWorkflowItem_Click(object s, RoutedEventArgs e) => RemoveSelectedItems(WorkflowPdfFiles, WorkflowPdfList);
    private void ClearWorkflowItems_Click(object s, RoutedEventArgs e) => WorkflowPdfFiles.Clear();

    private void RecipeGov_Click(object s, RoutedEventArgs e)
    {
        WfNormalizeA4Check.IsChecked = true;
        WfStampCheck.IsChecked = true;
        WfStampText.Text = "สำเนาถูกต้อง";
        WfOfficialStampCheck.IsChecked = true;
        WfTiledStampCheck.IsChecked = false;
        WfPageNumbersCheck.IsChecked = false;
        WfFormalBorderCheck.IsChecked = false;
        WfCleanMetaCheck.IsChecked = true;
        WfCompressCheck.IsChecked = true;
        WfProtectCheck.IsChecked = false;
    }

    private void RecipeReport_Click(object s, RoutedEventArgs e)
    {
        WfNormalizeA4Check.IsChecked = true;
        WfStampCheck.IsChecked = false;
        WfPageNumbersCheck.IsChecked = true;
        WfFormalBorderCheck.IsChecked = true;
        WfCleanMetaCheck.IsChecked = true;
        WfCompressCheck.IsChecked = false;
        WfProtectCheck.IsChecked = false;
    }

    private void RecipeSecret_Click(object s, RoutedEventArgs e)
    {
        WfNormalizeA4Check.IsChecked = false;
        WfStampCheck.IsChecked = true;
        WfStampText.Text = "CONFIDENTIAL";
        WfOfficialStampCheck.IsChecked = false;
        WfTiledStampCheck.IsChecked = true;
        WfPageNumbersCheck.IsChecked = true;
        WfFormalBorderCheck.IsChecked = false;
        WfCleanMetaCheck.IsChecked = true;
        WfCompressCheck.IsChecked = false;
        WfProtectCheck.IsChecked = true;
    }

    private async void RunWorkflow_Click(object s, RoutedEventArgs e)
    {
        if (!RequirePro(ProFeature.WorkflowRecipes)) return;
        if (WorkflowPdfFiles.Count == 0) { ShowError(T("กรุณาเพิ่มไฟล์ PDF อย่างน้อย 1 ไฟล์", "Please add at least one PDF file.")); return; }
        if (WfProtectCheck.IsChecked == true && string.IsNullOrWhiteSpace(WfPasswordBox.Password))
        {
            ShowError(T("กรุณากรอกรหัสผ่านสำหรับขั้นตอนล็อกไฟล์ PDF", "Please enter a password for the PDF lock step."));
            return;
        }

        var outDir = PickFolder(PreferredOutputFolder());
        if (outDir is null) return;

        var paths = WorkflowPdfFiles.Select(x => x.FilePath).ToList();
        var res = CheckDuplicatePrompt(paths.Select(p => Path.Combine(outDir, $"{Path.GetFileNameWithoutExtension(p)}-workflow.pdf")).ToList());
        if (res == DuplicateResolution.Cancel) return;
        Func<string, string>? resolver = res == DuplicateResolution.AutoRename ? PdfToolService.GetNonConflictingPath : null;

        var officialStamp = WfOfficialStampCheck.IsChecked == true;
        var tiled = WfTiledStampCheck.IsChecked == true;

        var recipe = new WorkflowRecipeOptions
        {
            NormalizeToA4 = WfNormalizeA4Check.IsChecked == true,
            ApplyWatermarkOrStamp = WfStampCheck.IsChecked == true,
            Watermark = new WatermarkOptions
            {
                IsImageWatermark = false,
                Text = WfStampText.Text.Trim(),
                FontSize = officialStamp ? 26 : 36,
                Opacity = officialStamp ? 0.72 : 0.25,
                AngleDegrees = officialStamp ? 0 : 45,
                Color = officialStamp ? XColors.RoyalBlue : XColors.Crimson,
                Position = officialStamp ? WatermarkPosition.BottomRight : WatermarkPosition.Center,
                StampStyle = officialStamp ? StampStyle.OfficialCertifiedWithDate : StampStyle.None,
                IsTiledPattern = tiled
            },
            AddPageNumbers = WfPageNumbersCheck.IsChecked == true,
            PageBorder = WfFormalBorderCheck.IsChecked == true ? PageBorderStyle.DoubleFormal : PageBorderStyle.None,
            CleanMetadata = WfCleanMetaCheck.IsChecked == true,
            CompressPdf = WfCompressCheck.IsChecked == true,
            CompressPreset = CompressPreset.Balanced,
            ProtectWithPassword = WfProtectCheck.IsChecked == true,
            Password = WfPasswordBox.Password
        };

        await RunTool(async (progress, ct) =>
        {
            var count = await PdfTools.RunWorkflowRecipeAsync(paths, outDir, recipe, resolver, progress, ct);
            return new ToolResult(count, outDir, T($"✓ รันสูตรลัดสำเร็จครบ {count} ไฟล์!", $"✓ Completed workflow pipeline on {count} file(s)!"));
        });
    }

    // === SUB 6: METADATA & GRAYSCALE ===
    private void PickMetaPdf_Click(object s, RoutedEventArgs e)
    {
        var files = PickFiles("PDF files (*.pdf)|*.pdf", false, settings.LastInputFolder);
        if (files.Length > 0) SetMetaPdfInput(files[0]);
    }

    private void MetaPdf_Drop(object s, System.Windows.DragEventArgs e)
    {
        ResetDropZoneGlow(s);
        var pdf = DroppedFiles(e).FirstOrDefault(IsPdf);
        if (pdf is null) { ShowError(T("พื้นที่นี้รับเฉพาะไฟล์ PDF", "Only PDF files are accepted here.")); return; }
        SetMetaPdfInput(pdf);
    }

    private void SetMetaPdfInput(string file)
    {
        MetaInputText.Text = file;
        RememberInputFolder(file);
        try
        {
            var info = PdfToolService.GetMetadata(file);
            MetaTitleBox.Text = info.Title;
            MetaAuthorBox.Text = info.Author;
            MetaSubjectBox.Text = info.Subject;
            MetaKeywordsBox.Text = info.Keywords;
            MetaSummaryText.Text = T(
                $"จำนวนหน้า: {info.PageCount} หน้า • ขนาดไฟล์: {PdfToolService.FormatFileSize(info.FileSizeBytes)} • Creator เดิม: {(string.IsNullOrWhiteSpace(info.Creator) ? "-" : info.Creator)}",
                $"Pages: {info.PageCount} • Size: {PdfToolService.FormatFileSize(info.FileSizeBytes)} • Creator: {(string.IsNullOrWhiteSpace(info.Creator) ? "-" : info.Creator)}");
        }
        catch (Exception ex)
        {
            MetaSummaryText.Text = ex.Message;
        }
        _ = LoadPdfPreviewAsync(file, 0, MetaPreviewImage, MetaPreviewEmpty);
    }

    private async void CleanMetadata_Click(object s, RoutedEventArgs e)
    {
        if (!RequirePro(ProFeature.MetadataAndGrayscale)) return;
        var inputPdf = MetaInputText.Text;
        if (!File.Exists(inputPdf)) { ShowError(T("กรุณาเลือกไฟล์ PDF ก่อน", "Please select a PDF file first.")); return; }
        var outputPdf = PickOutputPdf($"{Path.GetFileNameWithoutExtension(inputPdf)}-cleaned.pdf");
        if (outputPdf is null) return;

        await RunTool(async (progress, ct) =>
        {
            var count = await PdfTools.UpdateMetadataAsync(inputPdf, outputPdf, cleanAll: true, progress: progress, ct: ct);
            return new ToolResult(count, Path.GetDirectoryName(outputPdf)!, T("✓ ล้าง Metadata แฝงทั้งหมดเรียบร้อยแล้ว", "✓ Cleaned all PDF metadata"));
        });
    }

    private async void SaveMetadata_Click(object s, RoutedEventArgs e)
    {
        if (!RequirePro(ProFeature.MetadataAndGrayscale)) return;
        var inputPdf = MetaInputText.Text;
        if (!File.Exists(inputPdf)) { ShowError(T("กรุณาเลือกไฟล์ PDF ก่อน", "Please select a PDF file first.")); return; }
        var outputPdf = PickOutputPdf($"{Path.GetFileNameWithoutExtension(inputPdf)}-meta.pdf");
        if (outputPdf is null) return;

        var title = MetaTitleBox.Text.Trim();
        var author = MetaAuthorBox.Text.Trim();
        var subject = MetaSubjectBox.Text.Trim();
        var keywords = MetaKeywordsBox.Text.Trim();

        await RunTool(async (progress, ct) =>
        {
            var count = await PdfTools.UpdateMetadataAsync(inputPdf, outputPdf, cleanAll: false, title, author, subject, keywords, progress, ct);
            return new ToolResult(count, Path.GetDirectoryName(outputPdf)!, T("✓ บันทึก Metadata ใหม่เรียบร้อยแล้ว", "✓ Saved updated PDF metadata"));
        });
    }

    private async void ConvertGrayscalePdf_Click(object s, RoutedEventArgs e)
    {
        if (!RequirePro(ProFeature.MetadataAndGrayscale)) return;
        var inputPdf = MetaInputText.Text;
        if (!File.Exists(inputPdf)) { ShowError(T("กรุณาเลือกไฟล์ PDF ก่อน", "Please select a PDF file first.")); return; }
        var outputPdf = PickOutputPdf($"{Path.GetFileNameWithoutExtension(inputPdf)}-grayscale.pdf");
        if (outputPdf is null) return;

        await RunTool(async (progress, ct) =>
        {
            var count = await PdfTools.ConvertPdfToGrayscaleAsync(inputPdf, outputPdf, 150, progress, ct);
            return new ToolResult(count, Path.GetDirectoryName(outputPdf)!, T($"✓ แปลง PDF ขาวดำสำเร็จ {count} หน้า", $"✓ Converted {count} page(s) to Grayscale PDF"));
        });
    }
}
