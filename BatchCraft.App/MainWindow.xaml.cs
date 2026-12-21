using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using BatchCraft.App.Services;
using BatchCraft.App.Views;
using PDFtoImage;
using PdfSharp.Drawing;
using SkiaSharp;
using Forms = System.Windows.Forms;

namespace BatchCraft.App;

public sealed class FileListItem
{
    public string FilePath { get; }
    public string FileName { get; }
    public string Icon { get; }
    public string MetaText { get; }

    public FileListItem(string filePath, bool isPdf)
    {
        FilePath = filePath;
        FileName = Path.GetFileName(filePath);
        Icon = isPdf ? "📄" : "🖼️";
        var size = File.Exists(filePath) ? PdfToolService.FormatFileSize(new FileInfo(filePath).Length) : "";
        if (isPdf && File.Exists(filePath))
        {
            try
            {
                var pages = PdfToolService.GetPageCount(filePath);
                MetaText = $"{pages} หน้า • {size}";
            }
            catch
            {
                MetaText = $"🔒 • {size}";
            }
        }
        else
        {
            MetaText = size;
        }
    }
}

public partial class MainWindow : Window
{
    private static readonly string[] FreeImageExtensions = [".jpg", ".jpeg", ".png", ".bmp", ".gif", ".tif", ".tiff"];
    private static readonly string[] AllImageExtensions = PdfToolService.SupportedImageExtensions;

    private readonly UpdateService updater = new();
    private readonly UserSettingsService settingsService = new();
    private readonly LicenseStateService licenseService = new();
    private readonly FeedbackService feedbackService = new();
    private readonly UserSettings settings;

    private PdfToolService? pdfTools;
    private readonly OcrService ocrService = new();
    private DispatcherTimer? toastTimer;
    private CancellationTokenSource? activeWorkCts;
    private bool applyingSettings;
    private string? latestOutputFolder;

    private System.Windows.Point dragStartPoint;
    private FileListItem? draggedFileItem;
    private System.Windows.Controls.ListBox? draggedSourceList;

    private string? pdfToImagesPath;
    private int pdfToImagesPage;
    private int pdfToImagesTotalPages;

    private string? mergePdfPath;
    private int mergePdfPage;
    private int mergePdfTotalPages;

    private string? splitPdfPath;
    private int splitPdfPage;
    private int splitPdfTotalPages;

    private string? rotatePdfPath;
    private int rotatePdfPage;
    private int rotatePdfTotalPages;

    private string? watermarkPdfPath;
    private int watermarkPdfPage;
    private int watermarkPdfTotalPages;

    private string? protectPdfPath;
    private int protectPdfPage;
    private int protectPdfTotalPages;

    private string lastDarkThemeId = ThemeService.DefaultThemeId;
    private string lastLightThemeId = ThemeService.DefaultLightThemeId;

    private PdfToolService PdfTools => pdfTools ??= new PdfToolService();
    private bool IsThai => settings.Language == "th";
    private bool IsPro => licenseService.IsPro;

    public ObservableCollection<FileListItem> PdfToImagesFiles { get; } = [];
    public ObservableCollection<FileListItem> ImageFiles { get; } = [];
    public ObservableCollection<FileListItem> PdfFiles { get; } = [];
    public ObservableCollection<FileListItem> RotatePdfFiles { get; } = [];
    public ObservableCollection<FileListItem> WatermarkPdfFiles { get; } = [];
    public ObservableCollection<FileListItem> ProtectPdfFiles { get; } = [];

    public MainWindow()
    {
        settings = settingsService.Load();
        if (settings.Language is not ("th" or "en")) settings.Language = "th";

        // Load saved BatchCraft PRO license key (LicenseVault BCPRO-...)
        if (!string.IsNullOrWhiteSpace(settings.SupporterLicenseKey))
            licenseService.ApplyKey(settings.SupporterLicenseKey);
        licenseService.LicenseChanged += _ => Dispatcher.Invoke(RefreshLicenseUi);

        var initialTheme = ThemeService.Resolve(settings.Theme);
        if (!IsPro && !LicenseStateService.IsFreeTheme(initialTheme.Id))
            initialTheme = ThemeService.Resolve(ThemeService.DefaultThemeId);
        settings.Theme = initialTheme.Id;
        if (initialTheme.IsDark) lastDarkThemeId = initialTheme.Id;
        else lastLightThemeId = initialTheme.Id;

        InitializeComponent();
        WindowChromeHelper.AttachAndApply(this, initialTheme);

        PdfToImagesList.ItemsSource = PdfToImagesFiles;
        ImageList.ItemsSource = ImageFiles;
        PdfList.ItemsSource = PdfFiles;
        RotatePdfList.ItemsSource = RotatePdfFiles;
        WatermarkPdfList.ItemsSource = WatermarkPdfFiles;
        ProtectPdfList.ItemsSource = ProtectPdfFiles;
        InitProTools();

        ApplyTheme();
        ApplyLanguage();
        RefreshLicenseUi();
        SyncSettingsControls();
        SelectProSubTool(0);
        UpdateWatermarkLiveOverlay();

        Loaded += async (_, _) => await CheckForUpdatesAsync(true);
    }

    public void HandleExternalFiles(string[] args)
    {
        if (args.Length == 0) return;
        var validPaths = args.Where(p => File.Exists(p) || Directory.Exists(p)).ToArray();
        if (validPaths.Length == 0) return;

        var pdfs = PdfToolService.ExpandFilesAndFolders(validPaths, [".pdf"], allowFolders: IsPro);
        var images = PdfToolService.ExpandFilesAndFolders(validPaths, IsPro ? AllImageExtensions : FreeImageExtensions, allowFolders: IsPro);

        if (images.Count > 0 && pdfs.Count == 0)
        {
            MainTabs.SelectedItem = ImagesToPdfTab;
            AddImages(images);
        }
        else if (pdfs.Count >= 2)
        {
            MainTabs.SelectedItem = MergePdfTab;
            AddPdfs(pdfs);
        }
        else if (pdfs.Count == 1)
        {
            MainTabs.SelectedItem = PdfToImagesTab;
            AddPdfToImages(pdfs);
        }
    }

    private string T(string thai, string english) => IsThai ? thai : english;

    private bool RequirePro(ProFeature feature)
    {
        if (licenseService.IsFeatureUnlocked(feature)) return true;
        var title = LicenseStateService.GetFeatureTitle(feature, IsThai);
        OpenDonateUnlockWindow(title);
        return licenseService.IsFeatureUnlocked(feature);
    }

    private void OpenDonateUnlockWindow(string? featurePrompt = null)
    {
        var activeTheme = ThemeService.Resolve(settings.Theme);
        var win = new DonateUnlockWindow(licenseService, feedbackService, savedKey =>
        {
            settings.SupporterLicenseKey = savedKey;
            SaveSettings();
        }, activeTheme, featurePrompt)
        {
            Owner = this
        };
        win.ShowDialog();
        RefreshLicenseUi();
    }

    private void UpgradePro_Click(object sender, RoutedEventArgs e) => OpenDonateUnlockWindow();
    private void UpgradePro_Click(object sender, MouseButtonEventArgs e) => OpenDonateUnlockWindow();

    private void Feedback_Click(object sender, RoutedEventArgs e)
    {
        var win = new FeedbackWindow(feedbackService, licenseService, ThemeService.Resolve(settings.Theme)) { Owner = this };
        win.ShowDialog();
    }

    private void RefreshLicenseUi()
    {
        if (!IsInitialized) return;
        SetDisplayedProductVersion();

        if (IsPro)
        {
            UpgradeProButton.Content = T($"✓ PRO • {licenseService.Current.SupporterName}", $"✓ PRO • {licenseService.Current.SupporterName}");
            UpgradeProButton.Background = ThemeService.CreateBrush("#059669");
            VersionBadgeBorder.Background = ThemeService.CreateBrush("#064E3B");
            VersionBadgeBorder.BorderBrush = ThemeService.CreateBrush("#10B981");
            VersionText.Foreground = ThemeService.CreateBrush("#6EE7B7");
            ProToolsLockBanner.Visibility = Visibility.Collapsed;
            SettingsLicenseStatusText.Text = T(
                $"✓ เปิดใช้งาน BatchCraft PRO แล้ว ({licenseService.Current.SupporterName}) • รหัสเครื่อง: {licenseService.MachineId}",
                $"✓ BatchCraft PRO Active ({licenseService.Current.SupporterName}) • Machine ID: {licenseService.MachineId}");
        }
        else
        {
            UpgradeProButton.Content = T("💎 อัปเกรด PRO ฿199", "💎 Upgrade PRO ฿199");
            UpgradeProButton.Background = ThemeService.CreateBrush("#D97706");
            VersionBadgeBorder.Background = (System.Windows.Media.Brush)FindResource("BadgeBgBrush");
            VersionBadgeBorder.BorderBrush = (System.Windows.Media.Brush)FindResource("BadgeBorderBrush");
            VersionText.Foreground = (System.Windows.Media.Brush)FindResource("BadgeTextBrush");
            ProToolsLockBanner.Visibility = Visibility.Visible;
            SettingsLicenseStatusText.Text = T(
                $"เวอร์ชันฟรี (Free Edition) • ปลดล็อกฟีเจอร์ PRO ทั้งหมดตลอดชีพเพียง ฿199 • รหัสเครื่อง: {licenseService.MachineId}",
                $"Free Edition • Unlock all PRO tools lifetime for ฿199 • Machine ID: {licenseService.MachineId}");
        }
        UpdateThemeSelectors();
    }

    private void SetDisplayedProductVersion()
    {
        var version = Assembly.GetExecutingAssembly().GetName().Version;
        var ver = $"{version?.Major}.{version?.Minor}.{version?.Build}";
        var tierTag = IsPro ? "PRO" : "FREE";
        Title = $"BatchCraft {tierTag} {ver}";
        VersionText.Text = $"{tierTag} v{ver}";
    }

    private void ApplyLanguage()
    {
        SetDisplayedProductVersion();
        SubtitleText.Text = T("เครื่องมือจัดการ PDF ความเร็วสูง ออฟไลน์ ปลอดภัย 100%", "High-speed, offline & 100% private PDF utility suite");
        EngineStatusText.Text = T("เอนจิน: PDFium + SkiaSharp", "Engine: PDFium + SkiaSharp");
        SettingsButton.Content = T("⚙ ตั้งค่า", "⚙ Settings");
        FeedbackButton.Content = T("💬 แจ้งปัญหา", "💬 Feedback");
        CancelWorkButton.Content = T("✕ ยกเลิก", "✕ Cancel");

        // Tab Headers
        PdfToImagesTabHeader.Text = T("PDF → รูปภาพ", "PDF → Images");
        ImagesToPdfTabHeader.Text = T("รูปภาพ → PDF", "Images → PDF");
        MergePdfTabHeader.Text = T("รวม PDF", "Merge PDF");
        SplitPdfTabHeader.Text = T("แยก/จัดหน้า", "Split/Organize");
        RotatePdfTabHeader.Text = T("หมุน PDF", "Rotate");
        WatermarkPdfTabHeader.Text = T("ใส่ลายน้ำ", "Watermark");
        ProtectPdfTabHeader.Text = T("ล็อก PDF", "Protect");
        ProToolsTabHeader.Text = T("เครื่องมือ PRO", "PRO Tools");
        SettingsTabHeader.Text = T("ตั้งค่า", "Settings");
        AboutTabHeader.Text = T("เกี่ยวกับ", "About");

        // 1. PDF -> Images
        PdfToImagesTitle.Text = T("แปลงหน้า PDF เป็นรูปภาพ", "Convert PDF pages to images");
        PdfToImagesHint.Text = T("ฟรี: 1 ไฟล์ (150–200 DPI) • PRO: ทำทีละหลายไฟล์/ทั้งโฟลเดอร์ + 300–600 DPI + ปรับคุณภาพ JPG & ขาวดำ", "Free: 1 file (150–200 DPI) • PRO: Unlimited batch/folders + 300–600 DPI + JPG quality & Grayscale");
        DropPdfText.Text = T("วางไฟล์ PDF หรือโฟลเดอร์ที่นี่", "Drop PDF file(s) or folder here");
        PickPdfButton.Content = T("เลือก PDF", "Select PDF");
        AddMorePdfsButton.Content = T("เพิ่มไฟล์ PDF…", "Add PDFs…");
        RemovePdfItemButton.Content = T("ลบที่เลือก", "Remove");
        ClearPdfItemsButton.Content = T("ล้างทั้งหมด", "Clear all");
        ImageOutputLabel.Text = T("โฟลเดอร์เก็บรูป", "Image output folder");
        PickImageOutputButton.Content = T("เลือกโฟลเดอร์…", "Select folder…");
        DpiLabel.Text = T("ความละเอียด:", "Resolution:");
        PngOption.Content = T("PNG (คมชัด)", "PNG (high quality)");
        JpegOption.Content = T("JPG (ไฟล์เล็ก)", "JPG (smaller files)");
        ConvertPdfButton.Content = T("เริ่มแปลง PDF เป็นรูปภาพ", "Convert PDF to images");
        PdfPreviewEmpty.Text = T("เลือก PDF เพื่อดู\nตัวอย่างหน้า", "Select a PDF to preview\npages");

        // 2. Images -> PDF
        ImagesToPdfTitle.Text = T("รวมรูปหลายรูปเป็น PDF ไฟล์เดียว", "Combine images into one PDF");
        ImagesToPdfHint.Text = T("ลากรูปหรือโฟลเดอร์มาวาง • ลากรายการด้วยเมาส์เพื่อสลับลำดับได้ทันที (PRO รองรับ .webp)", "Drop images or folder • Drag items to reorder (PRO supports .webp)");
        DropImagesText.Text = T("วางไฟล์รูปภาพที่นี่", "Drop image files here");
        DropImagesSubtext.Text = T("รองรับ JPG, PNG, BMP, GIF, TIFF (PRO รองรับ WebP & ลากทั้งโฟลเดอร์)", "Supports JPG, PNG, BMP, GIF, TIFF (PRO adds WebP & Folder drop)");
        AddImagesButton.Content = T("เลือกหลายรูป", "Select images");
        ImagePageSizeLabel.Text = T("ขนาดหน้า:", "Page size:");
        ImageSizeOriginalOption.Content = T("ขนาดตามรูปต้นฉบับ", "Original size");
        ImageSizeA4AutoOption.Content = T("พอดี A4 (อัตโนมัติ)", "Fit A4 (Auto)");
        ImageSizeA4PortraitOption.Content = T("A4 แนวตั้ง", "A4 Portrait");
        ImageMarginCheck.Content = T("เว้นขอบ 10 มม.", "10 mm margin");
        ImagePreviewEmpty.Text = T("เลือกรูปจากรายการ\nเพื่อดูภาพตัวอย่าง", "Select an image from the list\nto preview it");

        // 3. Merge PDF
        MergePdfTitle.Text = T("รวม PDF หลายไฟล์เป็นไฟล์เดียว", "Combine multiple PDFs into one file");
        MergePdfHint.Text = T("ฟรี: รวมได้สูงสุด 3 ไฟล์ • PRO: รวมได้ไม่จำกัดจำนวนไฟล์และลากวางทั้งโฟลเดอร์ได้", "Free: up to 3 files • PRO: unlimited files & folder drop");
        DropPdfsText.Text = T("วางไฟล์ PDF ที่นี่", "Drop PDF files here");
        AddPdfsButton.Content = T("เลือกหลายไฟล์ PDF", "Select PDFs");
        MergePreviewEmpty.Text = T("เลือก PDF เพื่อดู\nตัวอย่างหน้า", "Select a PDF to preview\npages");

        // 4. Split / Delete / Organize
        SplitPdfTitle.Text = T("แยก ลบ หรือจัดเรียงหน้า PDF", "Split, delete, or organize PDF pages");
        SplitPdfHint.Text = T("แยกทุกหน้า / ดึงเฉพาะช่วงหน้า (ฟรี) • ลบหน้าที่ระบุ / จัดเรียงแบบตารางภาพ (PRO)", "Split all / Extract range (Free) • Delete pages / Visual Organizer (PRO)");
        DropSplitPdfText.Text = T("วางไฟล์ PDF ที่นี่", "Drop a PDF here");
        PickSplitPdfButton.Content = T("เลือก PDF", "Select PDF");
        SplitSelectedFileLabel.Text = T("ไฟล์ที่เลือก", "Selected file");
        SplitModeLabel.Text = T("รูปแบบการทำงาน", "Operation mode");
        SplitAllOption.Content = T("แยกทุกหน้า (1 หน้า/ไฟล์)", "Split all pages");
        ExtractRangeOption.Content = T("ดึงเฉพาะช่วงหน้า", "Extract range");
        DeletePagesOption.Content = T("ลบหน้าที่ระบุ (PRO)", "Delete pages (PRO)");
        PageRangeLabel.Text = T("ระบุเลขหน้าหรือช่วง (เช่น 1-3, 5, 8-10)", "Page numbers or ranges (e.g. 1-3, 5, 8-10)");
        PageRangeHint.Text = T("คั่นด้วยเครื่องหมายจุลภาค (,)", "Separated by commas");
        SplitOutputLabel.Text = T("โฟลเดอร์ผลลัพธ์", "Output folder");
        PickSplitOutputButton.Content = T("เลือกโฟลเดอร์…", "Select folder…");
        StartSplitButton.Content = T("เริ่มดำเนินการ", "Start");
        SplitPreviewEmpty.Text = T("เลือก PDF เพื่อดู\nตัวอย่างหน้า", "Select a PDF to preview\npages");

        // 5. Rotate PDF
        RotatePdfTitle.Text = T("หมุนหน้าเอกสาร PDF", "Rotate PDF pages");
        RotatePdfHint.Text = T("ฟรี: ทีละ 1 ไฟล์ • PRO: หมุนหลายไฟล์พร้อมกัน (Batch Mode)", "Free: 1 file • PRO: Batch rotate multiple PDFs");
        DropRotatePdfText.Text = T("วางไฟล์ PDF ที่นี่", "Drop PDF file(s) here");
        PickRotatePdfButton.Content = T("เลือก PDF", "Select PDF");
        RotateAngleLabel.Text = T("มุมที่ต้องการหมุน", "Rotation angle");
        Rotate90Option.Content = T("90° ตามเข็ม", "90° Clockwise");
        Rotate180Option.Content = T("180° กลับหัว", "180° Flip");
        Rotate270Option.Content = T("270° ทวนเข็ม", "270° Counter-clockwise");
        RotateScopeLabel.Text = T("หน้าที่ต้องการหมุน", "Pages to rotate");
        RotateAllPagesOption.Content = T("ทุกหน้า", "All pages");
        RotateOddPagesOption.Content = T("หน้าคี่", "Odd");
        RotateEvenPagesOption.Content = T("หน้าคู่", "Even");
        RotateCustomPagesOption.Content = T("กำหนดเอง", "Custom");
        RotateCustomRangeLabel.Text = T("หน้าที่ต้องการหมุน (เช่น 1, 3-5)", "Pages to rotate (e.g. 1, 3-5)");
        StartRotateButton.Content = T("บันทึก PDF ที่หมุนแล้ว", "Save rotated PDF");
        RotatePreviewEmpty.Text = T("เลือก PDF เพื่อดู\nตัวอย่างหน้า", "Select a PDF to preview\npages");

        // 6. Watermark PDF
        WatermarkPdfTitle.Text = T("ใส่ลายน้ำบนเอกสาร PDF (พร้อมพรีวิวเรียลไทม์)", "Add watermark to PDF (Live preview)");
        WatermarkPdfHint.Text = T("ฟรี: ลายน้ำข้อความ 1 ไฟล์ • PRO: ลายน้ำโลโก้/ลายเซ็น PNG + ทำหลายไฟล์พร้อมกัน (Batch)", "Free: Text watermark 1 file • PRO: Image/Logo PNG + Batch mode");
        DropWatermarkPdfText.Text = T("วางไฟล์ PDF ที่นี่", "Drop PDF file(s) here");
        PickWatermarkPdfButton.Content = T("เลือก PDF", "Select PDF");
        WatermarkTextLabel.Text = T("ข้อความลายน้ำ", "Watermark text");
        WatermarkFontSizeLabel.Text = T("ขนาดตัวอักษร", "Font size");
        WatermarkOpacityLabel.Text = T("ความโปร่งแสง", "Opacity");
        WatermarkAngleLabel.Text = T("มุมเอียง", "Angle");
        WatermarkColorLabel.Text = T("สีข้อความ", "Color");
        WatermarkColorGray.Content = T("เทา", "Gray");
        WatermarkColorRed.Content = T("แดง", "Red");
        WatermarkColorBlue.Content = T("น้ำเงิน", "Blue");
        WatermarkScopeLabel.Text = T("หน้าที่ต้องการใส่ลายน้ำ", "Target pages");
        WatermarkAllPagesOption.Content = T("ทุกหน้า", "All pages");
        WatermarkOddPagesOption.Content = T("หน้าคี่", "Odd");
        WatermarkEvenPagesOption.Content = T("หน้าคู่", "Even");
        WatermarkCustomPagesOption.Content = T("กำหนดเอง", "Custom");
        WatermarkCustomRangeLabel.Text = T("หน้าที่ต้องการใส่ (เช่น 1, 3-5)", "Pages to watermark (e.g. 1, 3-5)");
        WatermarkOutputLabel.Text = T("โฟลเดอร์ผลลัพธ์", "Output folder");
        PickWatermarkOutputButton.Content = T("เลือกโฟลเดอร์…", "Select folder…");
        StartWatermarkButton.Content = T("บันทึก PDF พร้อมลายน้ำ", "Save watermarked PDF");
        WatermarkPreviewEmpty.Text = T("เลือก PDF เพื่อดู\nตัวอย่างพร้อมลายน้ำ", "Select a PDF to preview\nwith live watermark");

        // 7. Protect / Unlock PDF
        ProtectPdfTitle.Text = T("ใส่รหัสผ่าน / ปลดล็อก PDF (PRO)", "Protect or Unlock PDF (PRO)");
        ProtectPdfHint.Text = T("ตั้งรหัสเปิดไฟล์ จำกัดสิทธิ์ หรือปลดรหัสผ่านได้ทั้งแบบไฟล์เดี่ยวและทีละหลายไฟล์ (Batch)", "Encrypt or unlock single or multiple PDFs in batch");
        DropProtectPdfText.Text = T("วางไฟล์ PDF ที่นี่ (รองรับหลายไฟล์)", "Drop PDF file(s) here");
        PickProtectPdfButton.Content = T("เลือก PDF", "Select PDF");
        ProtectModeLabel.Text = T("โหมดการทำงาน", "Operation mode");
        LockPdfOption.Content = T("🔒 ล็อกด้วยรหัสผ่าน (Protect)", "🔒 Lock with password");
        UnlockPdfOption.Content = T("🔓 ปลดล็อกรหัสผ่าน (Unlock)", "🔓 Unlock PDF");
        ProtectUserPassLabel.Text = T("รหัสผ่านสำหรับเปิดไฟล์ (Open Password)", "Password to open PDF");
        ProtectOwnerPassLabel.Text = T("รหัสผ่านผู้ดูแล (Owner Password — ไม่บังคับ)", "Owner password (optional)");
        ProtectPermissionsLabel.Text = T("สิทธิ์การใช้งานเอกสาร", "Document permissions");
        AllowPrintCheck.Content = T("อนุญาตให้พิมพ์", "Allow printing");
        AllowCopyCheck.Content = T("อนุญาตให้คัดลอกข้อความ", "Allow copying");
        AllowModifyCheck.Content = T("อนุญาตให้แก้ไข", "Allow modifying");
        UnlockPassLabel.Text = T("กรอกรหัสผ่านปัจจุบันของไฟล์ PDF", "Current PDF password");
        ProtectOutputLabel.Text = T("โฟลเดอร์ผลลัพธ์", "Output folder");
        PickProtectOutputButton.Content = T("เลือกโฟลเดอร์…", "Select folder…");
        UpdateProtectButtonText();
        ProtectPreviewEmpty.Text = T("เลือก PDF เพื่อดู\nตัวอย่างหน้า", "Select a PDF to preview\npages");

        // Common Buttons
        RemoveImageButton.Content = RemovePdfButton.Content = T("ลบ", "Remove");
        ImageUpButton.Content = PdfUpButton.Content = T("↑ ขึ้น", "↑ Up");
        ImageDownButton.Content = PdfDownButton.Content = T("↓ ลง", "↓ Down");
        ClearImagesButton.Content = ClearPdfsButton.Content = T("ล้างทั้งหมด", "Clear all");
        CreatePdfButton.Content = T("สร้าง PDF", "Create PDF");
        MergePdfsButton.Content = T("รวมเป็น PDF เดียว", "Merge PDFs");

        // Settings
        SettingsTitle.Text = T("ตั้งค่า", "Settings");
        SettingsHint.Text = T("BatchCraft จะจำค่าที่เลือกไว้สำหรับครั้งถัดไป", "BatchCraft remembers these choices for the next launch");
        ThemeLabel.Text = T("สไตล์ธีม (2 ธีมฟรี + 6 ธีม PRO)", "Theme Styles (2 Free + 6 PRO)");
        LanguageLabel.Text = T("ภาษา", "Language");
        DefaultFolderLabel.Text = T("โฟลเดอร์ผลลัพธ์เริ่มต้น", "Default output folder");
        PickDefaultFolderButton.Content = T("เลือกโฟลเดอร์…", "Select folder…");
        SettingsUpdateButton.Content = T("ตรวจอัปเดต", "Check updates");

        // About
        AboutTitle.Text = T("เกี่ยวกับ BatchCraft", "About BatchCraft");
        AboutPurposeTitle.Text = T("จุดประสงค์", "Purpose");
        AboutPurposeText.Text = T("BatchCraft สร้างขึ้นเพื่อให้ผู้ใช้จัดการงาน PDF ประจำวันได้ง่าย รวดเร็ว ปลอดภัย และไม่ต้องส่งเอกสารขึ้นเว็บไซต์ภายนอก ใช้งานฟีเจอร์พื้นฐานได้ฟรีตลอดไป หรือสนับสนุนผู้พัฒนาครั้งเดียว ฿199 เพื่อปลดล็อกฟีเจอร์ PRO ครบทุกเครื่องมือตลอดชีพ", "BatchCraft helps users complete PDF tasks quickly and 100% offline. Core tools are free forever, or support once (฿199) to unlock all PRO features for life.");
        AboutPrivacyTitle.Text = T("ความเป็นส่วนตัว", "Privacy");
        AboutPrivacyText.Text = T("การประมวลผลไฟล์ PDF ทั้งหมดทำงานภายในเครื่อง 100% โปรแกรมเชื่อมต่ออินเทอร์เน็ตเฉพาะเมื่อตรวจอัปเดต หรือเมื่อคุณกดส่งรายงานปัญหา/สลิปด้วยตนเองเท่านั้น", "All PDF processing happens 100% locally. Internet is only used when checking updates or when you manually submit feedback/slip.");
        ProjectPageButton.Content = T("เปิดหน้าโปรเจกต์", "Open project page");
        CoffeeTitle.Text = T("สนับสนุนผู้พัฒนา & ปลดล็อก PRO", "Support & Unlock PRO");
        CoffeeText.Text = T("สนับสนุนครั้งเดียว ฿199 รับคีย์ปลดล็อก BatchCraft PRO ตลอดชีพ (ผ่านระบบ LicenseVault)", "One-time ฿199 support unlocks BatchCraft PRO forever via LicenseVault.");
        CoffeeButton.Content = T("💎 สนับสนุน ฿199 / แนบสลิป & ใส่คีย์ PRO", "💎 Support ฿199 / Submit Slip & Activate");
        OpenOutputButton.Content = T("เปิดโฟลเดอร์ผลลัพธ์", "Open output folder");

        RefreshLicenseUi();
        UpdateChoiceButtons();
        if (string.IsNullOrWhiteSpace(GlobalStatus.Text)) GlobalStatus.Text = T("พร้อมใช้งาน", "Ready");
    }

    private void ApplyTheme()
    {
        var theme = ThemeService.Resolve(settings.Theme);
        settings.Theme = theme.Id;
        if (theme.IsDark) lastDarkThemeId = theme.Id;
        else lastLightThemeId = theme.Id;
        ThemeService.Apply(Resources, theme);
        if (System.Windows.Application.Current is not null)
            ThemeService.Apply(System.Windows.Application.Current.Resources, theme);
        WindowChromeHelper.Apply(this, theme);
        UpdateThemeSelectors();
        UpdateChoiceButtons();
    }

    private void UpdateThemeSelectors()
    {
        if (!IsInitialized) return;
        var activeTheme = ThemeService.Resolve(settings.Theme);
        HeaderThemeName.Text = IsThai ? activeTheme.NameTh : activeTheme.NameEn;
        HeaderThemeButton.ToolTip = T("เลือกสไตล์ธีม", "Choose theme style");
        HeaderDarkButton.ToolTip = T("สลับเป็นโหมดมืด", "Switch to dark theme");
        HeaderLightButton.ToolTip = T("สลับเป็นโหมดสว่าง", "Switch to light theme");

        ThemeCardsPanel.Children.Clear();
        HeaderThemeListPanel.Children.Clear();
        foreach (var theme in ThemeService.All)
        {
            var isSelected = theme.Id == activeTheme.Id;
            ThemeCardsPanel.Children.Add(CreateThemeCard(theme, isSelected));
            HeaderThemeListPanel.Children.Add(CreateHeaderThemeItem(theme, isSelected));
        }
    }

    private System.Windows.Controls.Button CreateThemeCard(AppTheme theme, bool isSelected)
    {
        var locked = !IsPro && !LicenseStateService.IsFreeTheme(theme.Id);
        var swatchRow = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        swatchRow.Children.Add(CreateColorDot(theme.Window, 14, theme.Border));
        swatchRow.Children.Add(CreateColorDot(theme.Panel, 14, theme.Border));
        swatchRow.Children.Add(CreateColorDot(theme.Accent, 14));

        var modeBadge = new TextBlock
        {
            Text = locked ? "🔒 PRO" : (theme.IsDark ? "🌙" : "☀"),
            FontSize = 10.5,
            Foreground = (System.Windows.Media.Brush)FindResource(locked ? "AccentBrush" : "MutedBrush"),
            HorizontalAlignment = System.Windows.HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center
        };

        var topGrid = new Grid { Margin = new Thickness(0, 0, 0, 8) };
        topGrid.Children.Add(swatchRow);
        topGrid.Children.Add(modeBadge);

        var titleText = new TextBlock
        {
            Text = IsThai ? theme.NameTh : theme.NameEn,
            FontWeight = isSelected ? FontWeights.Bold : FontWeights.SemiBold,
            FontSize = 12,
            Foreground = (System.Windows.Media.Brush)FindResource("TextBrush"),
            TextTrimming = TextTrimming.CharacterEllipsis
        };

        var subText = new TextBlock
        {
            Text = isSelected ? T("✓ ใช้งานอยู่", "✓ Active") : (locked ? "PRO ฿199" : (theme.IsDark ? T("โทนมืด", "Dark") : T("โทนสว่าง", "Light"))),
            FontSize = 10.5,
            Margin = new Thickness(0, 2, 0, 0),
            Foreground = (System.Windows.Media.Brush)FindResource(isSelected ? "AccentBrush" : "MutedBrush"),
            FontWeight = isSelected ? FontWeights.SemiBold : FontWeights.Normal
        };

        var body = new StackPanel();
        body.Children.Add(topGrid);
        body.Children.Add(titleText);
        body.Children.Add(subText);

        var card = new System.Windows.Controls.Button
        {
            Content = body,
            Margin = new Thickness(0, 0, 10, 10),
            Padding = new Thickness(12, 10, 12, 10),
            HorizontalContentAlignment = System.Windows.HorizontalAlignment.Stretch,
            Background = (System.Windows.Media.Brush)FindResource(isSelected ? "DropBrush" : "InputBrush"),
            BorderBrush = (System.Windows.Media.Brush)FindResource(isSelected ? "AccentBrush" : "BorderBrush"),
            BorderThickness = new Thickness(isSelected ? 2 : 1)
        };
        card.Click += (_, _) => SelectTheme(theme.Id);
        return card;
    }

    private System.Windows.Controls.Button CreateHeaderThemeItem(AppTheme theme, bool isSelected)
    {
        var locked = !IsPro && !LicenseStateService.IsFreeTheme(theme.Id);
        var row = new DockPanel { LastChildFill = true };
        var dot = CreateColorDot(theme.Accent, 10);
        dot.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(dot, Dock.Left);
        row.Children.Add(dot);

        var tag = new TextBlock
        {
            Text = isSelected ? "✓" : (locked ? "🔒" : (theme.IsDark ? "🌙" : "☀")),
            FontSize = 11,
            Foreground = (System.Windows.Media.Brush)FindResource(isSelected ? "AccentTextBrush" : "MutedBrush"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 0, 0)
        };
        DockPanel.SetDock(tag, Dock.Right);
        row.Children.Add(tag);

        row.Children.Add(new TextBlock
        {
            Text = IsThai ? theme.NameTh : theme.NameEn,
            FontSize = 12,
            FontWeight = isSelected ? FontWeights.SemiBold : FontWeights.Normal,
            Foreground = (System.Windows.Media.Brush)FindResource(isSelected ? "AccentTextBrush" : "TextBrush"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(4, 0, 0, 0)
        });

        var item = new System.Windows.Controls.Button
        {
            Content = row,
            Margin = new Thickness(0, 1, 0, 1),
            Padding = new Thickness(10, 7, 10, 7),
            HorizontalContentAlignment = System.Windows.HorizontalAlignment.Stretch,
            Background = (System.Windows.Media.Brush)FindResource(isSelected ? "AccentBrush" : "PanelBrush"),
            BorderThickness = new Thickness(0)
        };
        item.Click += (_, _) =>
        {
            HeaderThemePopup.IsOpen = false;
            SelectTheme(theme.Id);
        };
        return item;
    }

    private static System.Windows.Shapes.Ellipse CreateColorDot(string hex, double size, string? strokeHex = null) => new()
    {
        Width = size,
        Height = size,
        Margin = new Thickness(0, 0, 5, 0),
        Fill = ThemeService.CreateBrush(hex),
        Stroke = strokeHex is null ? null : ThemeService.CreateBrush(strokeHex),
        StrokeThickness = strokeHex is null ? 0 : 1
    };

    private void SyncSettingsControls() { applyingSettings = true; DefaultFolderText.Text = settings.DefaultOutputFolder; applyingSettings = false; UpdateChoiceButtons(); }
    private void SaveSettings() => settingsService.Save(settings);
    private void MainTabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (e.Source != MainTabs) return;
        UpdateChoiceButtons();
        PlayTabEntranceAnimation();
    }

    private void PlayTabEntranceAnimation()
    {
        if (!IsLoaded || AnimatedTabHost is null || AnimatedTabTranslate is null) return;
        var fade = new DoubleAnimation(0.55, 1.0, TimeSpan.FromMilliseconds(175))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        var slide = new DoubleAnimation(6.0, 0.0, TimeSpan.FromMilliseconds(175))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        AnimatedTabHost.BeginAnimation(OpacityProperty, fade);
        AnimatedTabTranslate.BeginAnimation(TranslateTransform.YProperty, slide);
    }

    private void DropZone_DragEnter(object sender, System.Windows.DragEventArgs e)
    {
        if (sender is Border border && e.Data.GetDataPresent(System.Windows.DataFormats.FileDrop))
        {
            border.BorderBrush = (System.Windows.Media.Brush)FindResource("AccentBrush");
            border.BorderThickness = new Thickness(2.4);
            border.Effect = (System.Windows.Media.Effects.Effect)FindResource("DropZoneGlowShadow");
        }
    }

    private void DropZone_DragLeave(object sender, System.Windows.DragEventArgs e) => ResetDropZoneGlow(sender);

    private void ResetDropZoneGlow(object? sender)
    {
        if (sender is Border border)
        {
            border.ClearValue(Border.BorderBrushProperty);
            border.ClearValue(Border.BorderThicknessProperty);
            border.ClearValue(EffectProperty);
        }
    }
    private void Settings_Click(object sender, RoutedEventArgs e) { MainTabs.SelectedItem = MainTabs.SelectedItem == SettingsTab ? PdfToImagesTab : SettingsTab; UpdateChoiceButtons(); }
    private void HeaderThemeButton_Click(object sender, RoutedEventArgs e) => HeaderThemePopup.IsOpen = !HeaderThemePopup.IsOpen;
    private void DarkTheme_Click(object sender, RoutedEventArgs e) => SelectTheme(lastDarkThemeId);
    private void LightTheme_Click(object sender, RoutedEventArgs e) => SelectTheme(lastLightThemeId);
    private void Thai_Click(object sender, RoutedEventArgs e) => SelectLanguage("th");
    private void English_Click(object sender, RoutedEventArgs e) => SelectLanguage("en");
    private void SelectTheme(string value)
    {
        var resolved = ThemeService.Resolve(value).Id;
        if (!LicenseStateService.IsFreeTheme(resolved) && !RequirePro(ProFeature.PremiumThemes)) return;
        if (applyingSettings || settings.Theme == resolved) return;
        settings.Theme = resolved;
        SaveSettings();
        ApplyTheme();
    }
    private void SelectLanguage(string value) { if (applyingSettings || settings.Language == value) return; settings.Language = value; SaveSettings(); ApplyLanguage(); }
    private void UpdateChoiceButtons()
    {
        if (!IsInitialized) return;
        var activeTheme = ThemeService.Resolve(settings.Theme);
        SetChoice(HeaderDarkButton, activeTheme.IsDark);
        SetChoice(HeaderLightButton, !activeTheme.IsDark);
        SetChoice(ThaiButton, IsThai); SetChoice(HeaderThaiButton, IsThai);
        SetChoice(EnglishButton, !IsThai); SetChoice(HeaderEnglishButton, !IsThai);
        SetChoice(SettingsButton, MainTabs?.SelectedItem == SettingsTab);
    }
    private void SetChoice(System.Windows.Controls.Button button, bool selected)
    {
        button.Background = (System.Windows.Media.Brush)FindResource(selected ? "AccentBrush" : "InputBrush");
        button.Foreground = (System.Windows.Media.Brush)FindResource(selected ? "AccentTextBrush" : "MutedBrush");
        button.BorderBrush = (System.Windows.Media.Brush)FindResource(selected ? "AccentBrush" : "BorderBrush");
    }
    private void ZoomOut_Click(object sender, RoutedEventArgs e) { if (sender is FrameworkElement { Tag: Slider slider }) slider.Value = Math.Max(slider.Minimum, slider.Value - 0.1); }
    private void ZoomIn_Click(object sender, RoutedEventArgs e) { if (sender is FrameworkElement { Tag: Slider slider }) slider.Value = Math.Min(slider.Maximum, slider.Value + 0.1); }
    private void Preview_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: Slider slider }) return;
        slider.Value = Math.Clamp(slider.Value + (e.Delta > 0 ? 0.1 : -0.1), slider.Minimum, slider.Maximum);
        e.Handled = true;
    }
    private void PickDefaultFolder_Click(object sender, RoutedEventArgs e) { var path = PickFolder(settings.DefaultOutputFolder); if (path is null) return; settings.DefaultOutputFolder = path; DefaultFolderText.Text = path; SaveSettings(); }

    // Drag-and-Drop Reorder inside ListBox (ImageList & PdfList)
    private void ReorderList_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        dragStartPoint = e.GetPosition(null);
        draggedSourceList = sender as System.Windows.Controls.ListBox;
        draggedFileItem = FindAncestor<ListBoxItem>(e.OriginalSource as DependencyObject)?.DataContext as FileListItem;
    }

    private void ReorderList_MouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || draggedFileItem is null || draggedSourceList is null) return;
        var pos = e.GetPosition(null);
        if (Math.Abs(pos.X - dragStartPoint.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(pos.Y - dragStartPoint.Y) < SystemParameters.MinimumVerticalDragDistance) return;

        var data = new System.Windows.DataObject("BatchCraftReorderItem", draggedFileItem);
        DragDrop.DoDragDrop(draggedSourceList, data, System.Windows.DragDropEffects.Move);
        draggedFileItem = null;
        draggedSourceList = null;
    }

    private bool TryHandleInternalReorderDrop(System.Windows.DragEventArgs e, ObservableCollection<FileListItem> collection, System.Windows.Controls.ListBox listBox)
    {
        if (!e.Data.GetDataPresent("BatchCraftReorderItem")) return false;
        if (e.Data.GetData("BatchCraftReorderItem") is not FileListItem sourceItem) return false;
        var oldIndex = collection.IndexOf(sourceItem);
        if (oldIndex < 0) return false;

        var targetItem = FindAncestor<ListBoxItem>(e.OriginalSource as DependencyObject)?.DataContext as FileListItem;
        var newIndex = targetItem is not null ? collection.IndexOf(targetItem) : collection.Count - 1;
        if (newIndex < 0 || newIndex == oldIndex) return true;

        collection.Move(oldIndex, newIndex);
        listBox.SelectedItem = sourceItem;
        e.Handled = true;
        return true;
    }

    private static TItem? FindAncestor<TItem>(DependencyObject? current) where TItem : DependencyObject
    {
        while (current is not null)
        {
            if (current is TItem match) return match;
            current = VisualTreeHelper.GetParent(current);
        }
        return null;
    }

    private enum DuplicateResolution { Overwrite, AutoRename, Cancel }

    private DuplicateResolution CheckDuplicatePrompt(IReadOnlyList<string> potentialFiles)
    {
        var existing = potentialFiles.Where(File.Exists).ToList();
        if (existing.Count == 0) return DuplicateResolution.Overwrite;

        var message = T(
            $"พบไฟล์ชื่อซ้ำกัน {existing.Count} ไฟล์ในโฟลเดอร์ปลายทาง\n\nตัวอย่าง: {Path.GetFileName(existing[0])}\n\nคุณต้องการบันทึกทับหรือไม่?\n• ใช่ (Yes) = บันทึกทับไฟล์เดิม\n• ไม่ใช่ (No) = เปลี่ยนชื่ออัตโนมัติ (เช่น (1))\n• ยกเลิก (Cancel) = ยกเลิกการทำงาน",
            $"Found {existing.Count} duplicate file(s) in destination folder.\n\nExample: {Path.GetFileName(existing[0])}\n\nDo you want to overwrite?\n• Yes = Overwrite existing files\n• No = Auto-rename (e.g. (1))\n• Cancel = Cancel operation");

        var result = System.Windows.MessageBox.Show(this, message, T("แจ้งเตือนไฟล์ชื่อซ้ำกัน", "Duplicate Files Warning"), MessageBoxButton.YesNoCancel, MessageBoxImage.Warning);
        return result switch
        {
            MessageBoxResult.Yes => DuplicateResolution.Overwrite,
            MessageBoxResult.No => DuplicateResolution.AutoRename,
            _ => DuplicateResolution.Cancel
        };
    }

    // 1. PDF -> Images
    private void PickPdf_Click(object s, RoutedEventArgs e) => AddPdfToImages(PickFiles("PDF files (*.pdf)|*.pdf", true, settings.LastInputFolder));
    private void AddMorePdfs_Click(object s, RoutedEventArgs e) => AddPdfToImages(PickFiles("PDF files (*.pdf)|*.pdf", true, settings.LastInputFolder));
    private void RemovePdfItem_Click(object s, RoutedEventArgs e) => RemoveSelectedItems(PdfToImagesFiles, PdfToImagesList);
    private void PdfToImagesList_KeyDown(object s, System.Windows.Input.KeyEventArgs e) { if (e.Key == Key.Delete) RemoveSelectedItems(PdfToImagesFiles, PdfToImagesList); }
    private void ClearPdfItems_Click(object s, RoutedEventArgs e)
    {
        PdfToImagesFiles.Clear();
        PdfPreviewImage.Source = null;
        PdfPreviewEmpty.Visibility = Visibility.Visible;
        PdfToImagesPageIndicator.Text = "0 / 0";
        pdfToImagesPath = null; pdfToImagesPage = 0; pdfToImagesTotalPages = 0;
    }
    private void JpgQualitySlider_ValueChanged(object s, RoutedPropertyChangedEventArgs<double> e)
    {
        if (IsInitialized && JpgQualityValueText is not null)
            JpgQualityValueText.Text = $"{(int)JpgQualitySlider.Value}%";
    }
    private int GetSelectedDpi() => Dpi150Option.IsChecked == true ? 150 : Dpi300Option.IsChecked == true ? 300 : Dpi600Option.IsChecked == true ? 600 : 200;
    private void PickImageOutput_Click(object s, RoutedEventArgs e) { var path = PickFolder(PreferredOutputFolder(ImageOutputText.Text)); if (path is null) return; ImageOutputText.Text = path; RememberOutputFolder(path); }
    private async void ConvertPdf_Click(object s, RoutedEventArgs e)
    {
        if (PdfToImagesFiles.Count == 0) { ShowError(T("กรุณาเพิ่มไฟล์ PDF อย่างน้อย 1 ไฟล์", "Please add at least one PDF file.")); return; }
        if (PdfToImagesFiles.Count > LicenseStateService.FreeMaxBatchFiles && !RequirePro(ProFeature.BatchUnlimited)) return;

        var dpi = GetSelectedDpi();
        var jpgQuality = (int)JpgQualitySlider.Value;
        var grayscale = PdfToImgGrayscaleCheck.IsChecked == true;
        if ((dpi > 200 || jpgQuality != 90) && !RequirePro(ProFeature.HighDpiAndWebp)) return;
        if (grayscale && !RequirePro(ProFeature.MetadataAndGrayscale)) return;

        var outputFolder = PreferredOutputFolder(ImageOutputText.Text);
        if (string.IsNullOrWhiteSpace(outputFolder)) { ShowError(T("กรุณาเลือกโฟลเดอร์สำหรับบันทึกรูปภาพ", "Please select an output folder for images.")); return; }
        Directory.CreateDirectory(outputFolder);

        var isJpeg = JpegOption.IsChecked == true;
        var ext = isJpeg ? "jpg" : "png";
        var potentialFiles = PdfToImagesFiles.Select(f => Path.Combine(outputFolder, $"{Path.GetFileNameWithoutExtension(f.FilePath)}-page-001.{ext}")).ToList();

        var resolution = CheckDuplicatePrompt(potentialFiles);
        if (resolution == DuplicateResolution.Cancel) return;
        Func<string, string>? resolver = resolution == DuplicateResolution.AutoRename ? PdfToolService.GetNonConflictingPath : null;

        var paths = PdfToImagesFiles.Select(x => x.FilePath).ToList();
        await RunTool(async (progress, ct) =>
        {
            var count = await PdfTools.MultiplePdfsToImagesAsync(paths, outputFolder, isJpeg, resolver, progress, dpi, jpgQuality, grayscale, ct);
            return new ToolResult(count, outputFolder);
        });
    }
    private void PdfInput_Drop(object sender, System.Windows.DragEventArgs e)
    {
        ResetDropZoneGlow(sender);
        var dropped = DroppedFiles(e);
        if (dropped.Any(Directory.Exists) && !RequirePro(ProFeature.BatchUnlimited)) return;
        var pdfs = PdfToolService.ExpandFilesAndFolders(dropped, [".pdf"], allowFolders: IsPro);
        if (pdfs.Count == 0) { ShowError(T("พื้นที่นี้รับเฉพาะไฟล์ PDF", "Only PDF files are accepted here.")); return; }
        AddPdfToImages(pdfs);
    }
    private void AddPdfToImages(IEnumerable<string> files)
    {
        var accepted = files.Where(IsPdf).ToList();
        if (!IsPro && (PdfToImagesFiles.Count + accepted.Count) > LicenseStateService.FreeMaxBatchFiles)
        {
            if (accepted.Count > 1 || PdfToImagesFiles.Count >= 1)
            {
                if (!RequirePro(ProFeature.BatchUnlimited))
                {
                    if (PdfToImagesFiles.Count == 0 && accepted.Count > 0) accepted = [accepted[0]];
                    else return;
                }
            }
        }
        var addedCount = AddUniqueItems(PdfToImagesFiles, accepted, isPdf: true);
        if (accepted.Count > 0)
        {
            RememberInputFolder(accepted[0]);
            if (string.IsNullOrEmpty(ImageOutputText.Text))
                ImageOutputText.Text = PreferredOutputFolder(Path.GetDirectoryName(accepted[0]));
            PdfToImagesList.SelectedItem ??= PdfToImagesFiles.FirstOrDefault();
        }
        GlobalStatus.Text = addedCount > 0
            ? T($"เพิ่มไฟล์ PDF แล้ว {addedCount} ไฟล์ (รวม {PdfToImagesFiles.Count} ไฟล์)", $"Added {addedCount} PDF(s) (Total {PdfToImagesFiles.Count})")
            : T("ไม่พบไฟล์ PDF ใหม่", "No new PDF files found");
    }
    private async void PdfToImagesList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (PdfToImagesList.SelectedItem is not FileListItem item || !File.Exists(item.FilePath))
        {
            PdfPreviewImage.Source = null; PdfPreviewEmpty.Visibility = Visibility.Visible; PdfToImagesPageIndicator.Text = "0 / 0"; pdfToImagesPath = null; return;
        }
        pdfToImagesPath = item.FilePath; pdfToImagesPage = 0;
        await LoadPdfPreviewAsync(item.FilePath, pdfToImagesPage, PdfPreviewImage, PdfPreviewEmpty, PdfToImagesPageIndicator, (p, t) => { pdfToImagesPage = p; pdfToImagesTotalPages = t; });
    }
    private async void PdfToImagesPrevPage_Click(object sender, RoutedEventArgs e) { if (pdfToImagesTotalPages <= 1 || pdfToImagesPage <= 0) return; pdfToImagesPage--; await LoadPdfPreviewAsync(pdfToImagesPath, pdfToImagesPage, PdfPreviewImage, PdfPreviewEmpty, PdfToImagesPageIndicator, (p, t) => { pdfToImagesPage = p; pdfToImagesTotalPages = t; }); }
    private async void PdfToImagesNextPage_Click(object sender, RoutedEventArgs e) { if (pdfToImagesTotalPages <= 1 || pdfToImagesPage >= pdfToImagesTotalPages - 1) return; pdfToImagesPage++; await LoadPdfPreviewAsync(pdfToImagesPath, pdfToImagesPage, PdfPreviewImage, PdfPreviewEmpty, PdfToImagesPageIndicator, (p, t) => { pdfToImagesPage = p; pdfToImagesTotalPages = t; }); }

    // 2. Images -> PDF
    private void AddImages_Click(object s, RoutedEventArgs e) => AddImages(PickFiles("Image files|*.jpg;*.jpeg;*.png;*.bmp;*.gif;*.tif;*.tiff;*.webp", true, settings.LastInputFolder));
    private void RemoveImage_Click(object s, RoutedEventArgs e) => RemoveSelectedItems(ImageFiles, ImageList);
    private void ImageList_KeyDown(object s, System.Windows.Input.KeyEventArgs e) { if (e.Key == Key.Delete) RemoveSelectedItems(ImageFiles, ImageList); }
    private void ImageUp_Click(object s, RoutedEventArgs e) => MoveSelected(ImageFiles, ImageList.SelectedItem as FileListItem, -1);
    private void ImageDown_Click(object s, RoutedEventArgs e) => MoveSelected(ImageFiles, ImageList.SelectedItem as FileListItem, 1);
    private void SortImages_Click(object s, RoutedEventArgs e) => SortCollectionByName(ImageFiles);
    private void ClearImages_Click(object s, RoutedEventArgs e) => ImageFiles.Clear();
    private PdfImagePageSize GetSelectedImagePageSize() =>
        ImageSizeA4AutoOption.IsChecked == true ? PdfImagePageSize.FitA4Auto :
        ImageSizeA4PortraitOption.IsChecked == true ? PdfImagePageSize.A4Portrait :
        PdfImagePageSize.Original;
    private async void CreatePdf_Click(object s, RoutedEventArgs e)
    {
        if (ImageFiles.Count == 0) { ShowError(T("กรุณาเพิ่มรูปอย่างน้อย 1 รูป", "Add at least one image.")); return; }
        var output = PickOutputPdf("images-combined.pdf"); if (output is null) return;
        var pageSize = GetSelectedImagePageSize();
        var marginMm = pageSize != PdfImagePageSize.Original && ImageMarginCheck.IsChecked == true ? 10.0 : 0.0;
        var paths = ImageFiles.Select(x => x.FilePath).ToList();
        await RunTool(async (progress, ct) => { await PdfTools.ImagesToPdfAsync(paths, output, progress, pageSize, marginMm, ct); return new ToolResult(paths.Count, Path.GetDirectoryName(output)!); });
    }
    private void Images_Drop(object sender, System.Windows.DragEventArgs e)
    {
        ResetDropZoneGlow(sender);
        if (TryHandleInternalReorderDrop(e, ImageFiles, ImageList)) return;
        var dropped = DroppedFiles(e);
        if (dropped.Any(Directory.Exists) && !RequirePro(ProFeature.BatchUnlimited)) return;
        var expanded = PdfToolService.ExpandFilesAndFolders(dropped, AllImageExtensions, allowFolders: IsPro);
        AddImages(expanded);
    }
    private void AddImages(IEnumerable<string> files)
    {
        var all = files.Where(x => File.Exists(x) && AllImageExtensions.Contains(Path.GetExtension(x), StringComparer.OrdinalIgnoreCase)).ToList();
        var hasWebp = all.Any(x => Path.GetExtension(x).Equals(".webp", StringComparison.OrdinalIgnoreCase));
        if (hasWebp && !RequirePro(ProFeature.HighDpiAndWebp))
            all = all.Where(x => !Path.GetExtension(x).Equals(".webp", StringComparison.OrdinalIgnoreCase)).ToList();

        var addedCount = AddUniqueItems(ImageFiles, all, isPdf: false);
        if (all.Count > 0) { RememberInputFolder(all[0]); ImageList.SelectedItem ??= ImageFiles.FirstOrDefault(); }
        GlobalStatus.Text = addedCount > 0 ? T($"เพิ่มรูปแล้ว {addedCount} ไฟล์", $"Added {addedCount} image(s)") : T("ไม่พบไฟล์รูปภาพที่รองรับ", "No supported images found");
    }
    private void ImageList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ImageList.SelectedItem is not FileListItem item || !File.Exists(item.FilePath)) { ImagePreview.Source = null; ImagePreviewEmpty.Visibility = Visibility.Visible; return; }
        try { ImagePreview.Source = LoadBitmapSupportingWebp(item.FilePath); ImagePreviewEmpty.Visibility = Visibility.Collapsed; }
        catch { ImagePreview.Source = null; ImagePreviewEmpty.Visibility = Visibility.Visible; }
    }

    // 3. Merge PDF
    private void AddPdfs_Click(object s, RoutedEventArgs e) => AddPdfs(PickFiles("PDF files (*.pdf)|*.pdf", true, settings.LastInputFolder));
    private void RemovePdf_Click(object s, RoutedEventArgs e) => RemoveSelectedItems(PdfFiles, PdfList);
    private void PdfList_KeyDown(object s, System.Windows.Input.KeyEventArgs e) { if (e.Key == Key.Delete) RemoveSelectedItems(PdfFiles, PdfList); }
    private void PdfUp_Click(object s, RoutedEventArgs e) => MoveSelected(PdfFiles, PdfList.SelectedItem as FileListItem, -1);
    private void PdfDown_Click(object s, RoutedEventArgs e) => MoveSelected(PdfFiles, PdfList.SelectedItem as FileListItem, 1);
    private void SortPdfs_Click(object s, RoutedEventArgs e) => SortCollectionByName(PdfFiles);
    private void ClearPdfs_Click(object s, RoutedEventArgs e) => PdfFiles.Clear();
    private async void MergePdfs_Click(object s, RoutedEventArgs e)
    {
        if (PdfFiles.Count < 2) { ShowError(T("กรุณาเพิ่ม PDF อย่างน้อย 2 ไฟล์", "Add at least two PDF files.")); return; }
        if (PdfFiles.Count > LicenseStateService.FreeMaxMergeFiles && !RequirePro(ProFeature.BatchUnlimited)) return;

        var output = PickOutputPdf("combined.pdf"); if (output is null) return;
        var paths = PdfFiles.Select(x => x.FilePath).ToList();
        if (paths.Any(x => string.Equals(Path.GetFullPath(x), Path.GetFullPath(output), StringComparison.OrdinalIgnoreCase)))
        {
            ShowError(T("ชื่อไฟล์ผลลัพธ์ต้องไม่ซ้ำกับไฟล์ต้นฉบับ", "The output file must differ from the source files.")); return;
        }
        await RunTool(async (progress, ct) => { await PdfTools.MergePdfsAsync(paths, output, progress, ct); return new ToolResult(paths.Count, Path.GetDirectoryName(output)!); });
    }
    private void Pdfs_Drop(object sender, System.Windows.DragEventArgs e)
    {
        ResetDropZoneGlow(sender);
        if (TryHandleInternalReorderDrop(e, PdfFiles, PdfList)) return;
        var dropped = DroppedFiles(e);
        if (dropped.Any(Directory.Exists) && !RequirePro(ProFeature.BatchUnlimited)) return;
        AddPdfs(PdfToolService.ExpandFilesAndFolders(dropped, [".pdf"], allowFolders: IsPro));
    }
    private void AddPdfs(IEnumerable<string> files)
    {
        var accepted = files.Where(IsPdf).ToList();
        if (!IsPro && (PdfFiles.Count + accepted.Count) > LicenseStateService.FreeMaxMergeFiles)
        {
            if (!RequirePro(ProFeature.BatchUnlimited))
            {
                var remaining = Math.Max(0, LicenseStateService.FreeMaxMergeFiles - PdfFiles.Count);
                accepted = accepted.Take(remaining).ToList();
            }
        }
        var addedCount = AddUniqueItems(PdfFiles, accepted, isPdf: true);
        if (accepted.Count > 0) { RememberInputFolder(accepted[0]); PdfList.SelectedItem ??= PdfFiles.FirstOrDefault(); }
        GlobalStatus.Text = addedCount > 0 ? T($"เพิ่ม PDF แล้ว {addedCount} ไฟล์", $"Added {addedCount} PDF(s)") : T("ไม่พบไฟล์ PDF ใหม่", "No new PDF files found");
    }
    private async void PdfList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (PdfList.SelectedItem is FileListItem item)
        {
            mergePdfPath = item.FilePath; mergePdfPage = 0;
            await LoadPdfPreviewAsync(item.FilePath, mergePdfPage, MergePreviewImage, MergePreviewEmpty, MergePageIndicator, (p, t) => { mergePdfPage = p; mergePdfTotalPages = t; });
        }
        else { mergePdfPath = null; MergePreviewImage.Source = null; MergePreviewEmpty.Visibility = Visibility.Visible; MergePageIndicator.Text = "0 / 0"; }
    }
    private async void MergePrevPage_Click(object sender, RoutedEventArgs e) { if (mergePdfTotalPages <= 1 || mergePdfPage <= 0) return; mergePdfPage--; await LoadPdfPreviewAsync(mergePdfPath, mergePdfPage, MergePreviewImage, MergePreviewEmpty, MergePageIndicator, (p, t) => { mergePdfPage = p; mergePdfTotalPages = t; }); }
    private async void MergeNextPage_Click(object sender, RoutedEventArgs e) { if (mergePdfTotalPages <= 1 || mergePdfPage >= mergePdfTotalPages - 1) return; mergePdfPage++; await LoadPdfPreviewAsync(mergePdfPath, mergePdfPage, MergePreviewImage, MergePreviewEmpty, MergePageIndicator, (p, t) => { mergePdfPage = p; mergePdfTotalPages = t; }); }

    // 4. Split / Delete / Visual Organize PDF
    private void SplitMode_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsInitialized) return;
        PageRangePanel.Visibility = (ExtractRangeOption.IsChecked == true || DeletePagesOption.IsChecked == true) ? Visibility.Visible : Visibility.Collapsed;
    }
    private void PickSplitPdf_Click(object s, RoutedEventArgs e) { var files = PickFiles("PDF files (*.pdf)|*.pdf", false, settings.LastInputFolder); if (files.Length > 0) SetSplitPdfInput(files[0]); }
    private void SplitPdf_Drop(object sender, System.Windows.DragEventArgs e)
    {
        ResetDropZoneGlow(sender);
        var pdf = DroppedFiles(e).FirstOrDefault(IsPdf);
        if (pdf is null) { ShowError(T("พื้นที่นี้รับเฉพาะไฟล์ PDF", "Only PDF files are accepted here.")); return; }
        SetSplitPdfInput(pdf);
    }
    private void SetSplitPdfInput(string file)
    {
        SplitPdfInputText.Text = file; RememberInputFolder(file);
        SplitOutputText.Text = PreferredOutputFolder(Path.GetDirectoryName(file));
        splitPdfPath = file; splitPdfPage = 0;
        _ = LoadPdfPreviewAsync(file, splitPdfPage, SplitPreviewImage, SplitPreviewEmpty, SplitPageIndicator, (p, t) => { splitPdfPage = p; splitPdfTotalPages = t; });
    }
    private void PickSplitOutput_Click(object s, RoutedEventArgs e) { var path = PickFolder(PreferredOutputFolder(SplitOutputText.Text)); if (path is null) return; SplitOutputText.Text = path; RememberOutputFolder(path); }
    private void OpenVisualOrganizer_Click(object sender, RoutedEventArgs e)
    {
        if (!RequirePro(ProFeature.OrganizeDeletePages)) return;
        var inputPdf = SplitPdfInputText.Text;
        if (!File.Exists(inputPdf)) { ShowError(T("กรุณาเลือกไฟล์ PDF ก่อนเปิดหน้าจัดเรียง", "Please select a PDF file first.")); return; }
        var win = new PageOrganizerWindow(inputPdf, PdfTools, PickOutputPdf, ThemeService.Resolve(settings.Theme)) { Owner = this };
        if (win.ShowDialog() == true && !string.IsNullOrWhiteSpace(win.SavedOutputPath))
        {
            latestOutputFolder = Path.GetDirectoryName(win.SavedOutputPath);
            OpenOutputButton.Visibility = Visibility.Visible;
            var msg = T($"✓ บันทึก PDF ที่จัดเรียงแล้ว: {Path.GetFileName(win.SavedOutputPath)}", $"✓ Saved organized PDF: {Path.GetFileName(win.SavedOutputPath)}");
            GlobalStatus.Text = msg;
            ShowSuccessToast(msg);
        }
    }
    private async void StartSplit_Click(object sender, RoutedEventArgs e)
    {
        var inputPdf = SplitPdfInputText.Text;
        if (!File.Exists(inputPdf)) { ShowError(T("กรุณาเลือกไฟล์ PDF ก่อน", "Please select a PDF file first.")); return; }

        if (SplitAllOption.IsChecked == true)
        {
            var outputFolder = PreferredOutputFolder(SplitOutputText.Text);
            if (!Directory.Exists(outputFolder)) { ShowError(T("กรุณาเลือกโฟลเดอร์ผลลัพธ์", "Please select an output folder.")); return; }
            var checkFile = Path.Combine(outputFolder, $"{Path.GetFileNameWithoutExtension(inputPdf)}-page-001.pdf");
            var resolution = CheckDuplicatePrompt([checkFile]);
            if (resolution == DuplicateResolution.Cancel) return;
            Func<string, string>? resolver = resolution == DuplicateResolution.AutoRename ? PdfToolService.GetNonConflictingPath : null;

            await RunTool(async (progress, ct) =>
            {
                var count = await PdfTools.SplitPdfAllPagesAsync(inputPdf, outputFolder, resolver, progress, ct);
                return new ToolResult(count, outputFolder);
            });
        }
        else if (DeletePagesOption.IsChecked == true)
        {
            if (!RequirePro(ProFeature.OrganizeDeletePages)) return;
            var range = PageRangeText.Text.Trim();
            if (string.IsNullOrWhiteSpace(range)) { ShowError(T("กรุณาระบุหน้าที่ต้องการลบ เช่น 2, 5-7", "Please specify pages to delete, e.g. 2, 5-7")); return; }
            var outputPdf = PickOutputPdf($"{Path.GetFileNameWithoutExtension(inputPdf)}-trimmed.pdf");
            if (outputPdf is null) return;
            await RunTool(async (progress, ct) =>
            {
                var kept = await PdfTools.DeletePdfPagesAsync(inputPdf, range, outputPdf, progress, ct);
                return new ToolResult(kept, Path.GetDirectoryName(outputPdf)!);
            });
        }
        else
        {
            var range = PageRangeText.Text.Trim();
            if (string.IsNullOrWhiteSpace(range)) { ShowError(T("กรุณาระบุหน้าที่ต้องการแยก เช่น 1-3, 5", "Please specify pages to extract, e.g. 1-3, 5")); return; }
            var outputPdf = PickOutputPdf($"{Path.GetFileNameWithoutExtension(inputPdf)}-extracted.pdf");
            if (outputPdf is null) return;
            await RunTool(async (progress, ct) =>
            {
                var count = await PdfTools.ExtractPdfPagesAsync(inputPdf, range, outputPdf, progress, ct);
                return new ToolResult(count, Path.GetDirectoryName(outputPdf)!);
            });
        }
    }
    private async void SplitPrevPage_Click(object sender, RoutedEventArgs e) { if (splitPdfTotalPages <= 1 || splitPdfPage <= 0) return; splitPdfPage--; await LoadPdfPreviewAsync(splitPdfPath, splitPdfPage, SplitPreviewImage, SplitPreviewEmpty, SplitPageIndicator, (p, t) => { splitPdfPage = p; splitPdfTotalPages = t; }); }
    private async void SplitNextPage_Click(object sender, RoutedEventArgs e) { if (splitPdfTotalPages <= 1 || splitPdfPage >= splitPdfTotalPages - 1) return; splitPdfPage++; await LoadPdfPreviewAsync(splitPdfPath, splitPdfPage, SplitPreviewImage, SplitPreviewEmpty, SplitPageIndicator, (p, t) => { splitPdfPage = p; splitPdfTotalPages = t; }); }

    // 5. Rotate PDF (Single Free + Batch PRO)
    private int GetSelectedRotationAngle() => Rotate180Option.IsChecked == true ? 180 : Rotate270Option.IsChecked == true ? 270 : 90;
    private RotationPageScope GetSelectedRotationScope() =>
        RotateOddPagesOption.IsChecked == true ? RotationPageScope.Odd :
        RotateEvenPagesOption.IsChecked == true ? RotationPageScope.Even :
        RotateCustomPagesOption.IsChecked == true ? RotationPageScope.Custom : RotationPageScope.All;
    private void RotateOption_Changed(object sender, RoutedEventArgs e) { if (IsInitialized) RotatePreviewTransform.Angle = GetSelectedRotationAngle(); }
    private void RotateScope_Changed(object sender, RoutedEventArgs e) { if (IsInitialized) RotateCustomRangePanel.Visibility = RotateCustomPagesOption.IsChecked == true ? Visibility.Visible : Visibility.Collapsed; }
    private void PickRotatePdf_Click(object s, RoutedEventArgs e) => AddRotatePdfs(PickFiles("PDF files (*.pdf)|*.pdf", true, settings.LastInputFolder));
    private void RotatePdf_Drop(object sender, System.Windows.DragEventArgs e)
    {
        ResetDropZoneGlow(sender);
        var dropped = DroppedFiles(e);
        if (dropped.Any(Directory.Exists) && !RequirePro(ProFeature.BatchUnlimited)) return;
        var pdfs = PdfToolService.ExpandFilesAndFolders(dropped, [".pdf"], allowFolders: IsPro);
        if (pdfs.Count == 0) { ShowError(T("พื้นที่นี้รับเฉพาะไฟล์ PDF", "Only PDF files are accepted here.")); return; }
        AddRotatePdfs(pdfs);
    }
    private void AddRotatePdfs(IEnumerable<string> files)
    {
        var accepted = files.Where(IsPdf).ToList();
        if (!IsPro && (RotatePdfFiles.Count + accepted.Count) > 1)
        {
            if (!RequirePro(ProFeature.BatchUnlimited))
            {
                if (RotatePdfFiles.Count == 0 && accepted.Count > 0) accepted = [accepted[0]];
                else return;
            }
        }
        AddUniqueItems(RotatePdfFiles, accepted, isPdf: true);
        if (accepted.Count > 0) { RememberInputFolder(accepted[0]); RotatePdfList.SelectedItem ??= RotatePdfFiles.FirstOrDefault(); }
    }
    private void RemoveRotateItem_Click(object s, RoutedEventArgs e) => RemoveSelectedItems(RotatePdfFiles, RotatePdfList);
    private void ClearRotateItems_Click(object s, RoutedEventArgs e) { RotatePdfFiles.Clear(); RotatePreviewImage.Source = null; RotatePreviewEmpty.Visibility = Visibility.Visible; RotatePageIndicator.Text = "0 / 0"; }
    private async void RotatePdfList_SelectionChanged(object s, SelectionChangedEventArgs e)
    {
        if (RotatePdfList.SelectedItem is not FileListItem item) { rotatePdfPath = null; RotatePreviewImage.Source = null; RotatePreviewEmpty.Visibility = Visibility.Visible; RotatePageIndicator.Text = "0 / 0"; return; }
        rotatePdfPath = item.FilePath; rotatePdfPage = 0; RotatePreviewTransform.Angle = GetSelectedRotationAngle();
        await LoadPdfPreviewAsync(item.FilePath, rotatePdfPage, RotatePreviewImage, RotatePreviewEmpty, RotatePageIndicator, (p, t) => { rotatePdfPage = p; rotatePdfTotalPages = t; });
    }
    private async void StartRotate_Click(object sender, RoutedEventArgs e)
    {
        if (RotatePdfFiles.Count == 0) { ShowError(T("กรุณาเลือกไฟล์ PDF ก่อน", "Please select a PDF file first.")); return; }
        if (RotatePdfFiles.Count > 1 && !RequirePro(ProFeature.BatchUnlimited)) return;

        var angle = GetSelectedRotationAngle();
        var scope = GetSelectedRotationScope();
        var custom = RotateCustomRangeText.Text.Trim();

        if (RotatePdfFiles.Count == 1)
        {
            var inputPdf = RotatePdfFiles[0].FilePath;
            var outputPdf = PickOutputPdf($"{Path.GetFileNameWithoutExtension(inputPdf)}-rotated.pdf");
            if (outputPdf is null) return;
            await RunTool(async (progress, ct) =>
            {
                var count = await PdfTools.RotatePdfAsync(inputPdf, outputPdf, angle, scope, custom, progress, ct);
                return new ToolResult(count, Path.GetDirectoryName(outputPdf)!);
            });
        }
        else
        {
            var outDir = PickFolder(PreferredOutputFolder());
            if (outDir is null) return;
            var paths = RotatePdfFiles.Select(x => x.FilePath).ToList();
            var res = CheckDuplicatePrompt(paths.Select(p => Path.Combine(outDir, $"{Path.GetFileNameWithoutExtension(p)}-rotated.pdf")).ToList());
            if (res == DuplicateResolution.Cancel) return;
            Func<string, string>? resolver = res == DuplicateResolution.AutoRename ? PdfToolService.GetNonConflictingPath : null;

            await RunTool(async (progress, ct) =>
            {
                var count = await PdfTools.BatchRotatePdfsAsync(paths, outDir, angle, scope, custom, resolver, progress, ct);
                return new ToolResult(count, outDir);
            });
        }
    }
    private async void RotatePrevPage_Click(object sender, RoutedEventArgs e) { if (rotatePdfTotalPages <= 1 || rotatePdfPage <= 0) return; rotatePdfPage--; await LoadPdfPreviewAsync(rotatePdfPath, rotatePdfPage, RotatePreviewImage, RotatePreviewEmpty, RotatePageIndicator, (p, t) => { rotatePdfPage = p; rotatePdfTotalPages = t; }); }
    private async void RotateNextPage_Click(object sender, RoutedEventArgs e) { if (rotatePdfTotalPages <= 1 || rotatePdfPage >= rotatePdfTotalPages - 1) return; rotatePdfPage++; await LoadPdfPreviewAsync(rotatePdfPath, rotatePdfPage, RotatePreviewImage, RotatePreviewEmpty, RotatePageIndicator, (p, t) => { rotatePdfPage = p; rotatePdfTotalPages = t; }); }

    // 6. Watermark PDF (Text + Image PRO + Live Preview + Batch PRO)
    private double GetSelectedWatermarkAngle() => WatermarkAngle0.IsChecked == true ? 0 : WatermarkAngle90.IsChecked == true ? 90 : 45;
    private XColor GetSelectedWatermarkColor() => WatermarkColorRed.IsChecked == true ? XColors.Crimson : WatermarkColorBlue.IsChecked == true ? XColors.DodgerBlue : XColors.Gray;
    private RotationPageScope GetSelectedWatermarkScope() =>
        WatermarkOddPagesOption.IsChecked == true ? RotationPageScope.Odd :
        WatermarkEvenPagesOption.IsChecked == true ? RotationPageScope.Even :
        WatermarkCustomPagesOption.IsChecked == true ? RotationPageScope.Custom : RotationPageScope.All;
    private WatermarkPosition GetSelectedWatermarkPosition() => WatermarkPositionCombo.SelectedIndex switch
    {
        1 => WatermarkPosition.TopLeft,
        2 => WatermarkPosition.TopRight,
        3 => WatermarkPosition.BottomLeft,
        4 => WatermarkPosition.BottomRight,
        _ => WatermarkPosition.Center
    };
    private void WatermarkKind_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsInitialized) return;
        var isImage = WatermarkModeImageOption.IsChecked == true;
        WatermarkTextModePanel.Visibility = isImage ? Visibility.Collapsed : Visibility.Visible;
        WatermarkImageModePanel.Visibility = isImage ? Visibility.Visible : Visibility.Collapsed;
        UpdateWatermarkLiveOverlay();
    }
    private void PickWatermarkImage_Click(object sender, RoutedEventArgs e)
    {
        if (!RequirePro(ProFeature.ImageWatermark)) return;
        var files = PickFiles("Image files|*.png;*.jpg;*.jpeg;*.webp;*.bmp", false, settings.LastInputFolder);
        if (files.Length == 0) return;
        WatermarkImagePathText.Text = files[0];
        try { WatermarkOverlayImage.Source = LoadBitmapSupportingWebp(files[0]); } catch { }
        UpdateWatermarkLiveOverlay();
    }
    private void WatermarkPreset_Click(object sender, RoutedEventArgs e) { if (sender is System.Windows.Controls.Button { Content: string text }) WatermarkTextInput.Text = text; }
    private void WatermarkConfig_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsInitialized) return;
        if (WatermarkFontSizeValue is not null && WatermarkFontSizeSlider is not null) WatermarkFontSizeValue.Text = $"{(int)WatermarkFontSizeSlider.Value} pt";
        if (WatermarkOpacityValue is not null && WatermarkOpacitySlider is not null) WatermarkOpacityValue.Text = $"{(int)WatermarkOpacitySlider.Value}%";
        if (WatermarkImageScaleValue is not null && WatermarkImageScaleSlider is not null) WatermarkImageScaleValue.Text = $"{(int)WatermarkImageScaleSlider.Value}%";
        UpdateWatermarkLiveOverlay();
    }
    private StampStyle GetSelectedStampStyle() => WatermarkStampStyleCombo?.SelectedIndex switch
    {
        1 => StampStyle.FramedDoubleBox,
        2 => StampStyle.OfficialCertifiedWithDate,
        3 => StampStyle.CircularSeal,
        _ => StampStyle.None
    };

    private void WatermarkStampStyle_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (IsInitialized) UpdateWatermarkLiveOverlay();
    }

    private void WatermarkPosition_Changed(object sender, SelectionChangedEventArgs e) { if (IsInitialized) UpdateWatermarkLiveOverlay(); }
    private void WatermarkScope_Changed(object sender, RoutedEventArgs e) { if (IsInitialized) WatermarkCustomRangePanel.Visibility = WatermarkCustomPagesOption.IsChecked == true ? Visibility.Visible : Visibility.Collapsed; }

    private void UpdateWatermarkLiveOverlay()
    {
        if (!IsInitialized || WatermarkOverlayHost is null) return;
        WatermarkOverlayHost.Visibility = WatermarkPreviewImage.Source is not null ? Visibility.Visible : Visibility.Collapsed;

        var isImage = WatermarkModeImageOption.IsChecked == true;
        var isTiled = WatermarkTiledCheck?.IsChecked == true;
        var stampStyle = GetSelectedStampStyle();
        var opacity = Math.Clamp(WatermarkOpacitySlider.Value / 100.0, 0.05, 1.0);
        var angle = -GetSelectedWatermarkAngle();
        var pos = GetSelectedWatermarkPosition();

        var fgBrush = WatermarkColorRed.IsChecked == true
            ? System.Windows.Media.Brushes.Crimson
            : WatermarkColorBlue.IsChecked == true
                ? System.Windows.Media.Brushes.DodgerBlue
                : System.Windows.Media.Brushes.Gray;

        var hAlign = pos is WatermarkPosition.TopLeft or WatermarkPosition.BottomLeft ? System.Windows.HorizontalAlignment.Left
                   : pos is WatermarkPosition.TopRight or WatermarkPosition.BottomRight ? System.Windows.HorizontalAlignment.Right
                   : System.Windows.HorizontalAlignment.Center;
        var vAlign = pos is WatermarkPosition.TopLeft or WatermarkPosition.TopRight ? VerticalAlignment.Top
                   : pos is WatermarkPosition.BottomLeft or WatermarkPosition.BottomRight ? VerticalAlignment.Bottom
                   : VerticalAlignment.Center;

        if (isTiled && !isImage)
        {
            WatermarkStampFrameBorder.Visibility = Visibility.Collapsed;
            WatermarkOverlayImage.Visibility = Visibility.Collapsed;
            WatermarkTiledOverlayGrid.Visibility = Visibility.Visible;
            WatermarkTiledOverlayGrid.Children.Clear();
            var label = string.IsNullOrWhiteSpace(WatermarkTextInput.Text) ? "STAMP" : WatermarkTextInput.Text;
            for (var cell = 0; cell < 8; cell++)
            {
                var tile = new Border
                {
                    BorderBrush = stampStyle != StampStyle.None ? fgBrush : null,
                    BorderThickness = new Thickness(stampStyle != StampStyle.None ? 1.4 : 0),
                    CornerRadius = new CornerRadius(stampStyle == StampStyle.CircularSeal ? 40 : 4),
                    Padding = new Thickness(5, 2, 5, 2),
                    HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    Opacity = opacity,
                    RenderTransformOrigin = new System.Windows.Point(0.5, 0.5),
                    RenderTransform = new RotateTransform(angle),
                    Child = new TextBlock
                    {
                        Text = label,
                        FontSize = 11.5,
                        FontWeight = FontWeights.Bold,
                        Foreground = fgBrush,
                        TextAlignment = TextAlignment.Center
                    }
                };
                WatermarkTiledOverlayGrid.Children.Add(tile);
            }
            return;
        }

        WatermarkTiledOverlayGrid.Visibility = Visibility.Collapsed;
        WatermarkStampFrameBorder.Visibility = isImage ? Visibility.Collapsed : Visibility.Visible;
        WatermarkOverlayImage.Visibility = isImage && WatermarkOverlayImage.Source is not null ? Visibility.Visible : Visibility.Collapsed;

        WatermarkStampFrameBorder.Opacity = opacity;
        WatermarkStampFrameBorder.HorizontalAlignment = hAlign;
        WatermarkStampFrameBorder.VerticalAlignment = vAlign;
        WatermarkOverlayTextRotate.Angle = angle;

        WatermarkOverlayText.Text = WatermarkTextInput.Text;
        WatermarkOverlayText.FontSize = Math.Clamp(WatermarkFontSizeSlider.Value * (stampStyle == StampStyle.None ? 0.45 : 0.36), 9, 48);
        WatermarkOverlayText.Foreground = fgBrush;

        if (stampStyle == StampStyle.None)
        {
            WatermarkStampFrameBorder.BorderThickness = new Thickness(0);
            WatermarkOverlaySubText.Visibility = Visibility.Collapsed;
        }
        else if (stampStyle == StampStyle.OfficialCertifiedWithDate)
        {
            WatermarkStampFrameBorder.BorderBrush = fgBrush;
            WatermarkStampFrameBorder.BorderThickness = new Thickness(2);
            WatermarkStampFrameBorder.CornerRadius = new CornerRadius(5);
            WatermarkOverlaySubText.Foreground = fgBrush;
            WatermarkOverlaySubText.Text = $"ลงชื่อ..........................\n{PdfToolService.GetThaiBuddhistDateString()}";
            WatermarkOverlaySubText.Visibility = Visibility.Visible;
        }
        else if (stampStyle == StampStyle.CircularSeal)
        {
            WatermarkStampFrameBorder.BorderBrush = fgBrush;
            WatermarkStampFrameBorder.BorderThickness = new Thickness(2.2);
            WatermarkStampFrameBorder.CornerRadius = new CornerRadius(999);
            WatermarkOverlaySubText.Foreground = fgBrush;
            WatermarkOverlaySubText.Text = PdfToolService.GetThaiBuddhistDateString();
            WatermarkOverlaySubText.Visibility = Visibility.Visible;
        }
        else
        {
            WatermarkStampFrameBorder.BorderBrush = fgBrush;
            WatermarkStampFrameBorder.BorderThickness = new Thickness(2);
            WatermarkStampFrameBorder.CornerRadius = new CornerRadius(5);
            WatermarkOverlaySubText.Visibility = Visibility.Collapsed;
        }

        WatermarkOverlayImage.Opacity = opacity;
        WatermarkOverlayImage.Width = Math.Clamp(320 * (WatermarkImageScaleSlider.Value / 100.0), 32, 300);
        WatermarkOverlayImage.HorizontalAlignment = hAlign;
        WatermarkOverlayImage.VerticalAlignment = vAlign;
        WatermarkOverlayImageRotate.Angle = angle;
    }

    private void PickWatermarkPdf_Click(object s, RoutedEventArgs e) => AddWatermarkPdfs(PickFiles("PDF files (*.pdf)|*.pdf", true, settings.LastInputFolder));
    private void WatermarkPdf_Drop(object sender, System.Windows.DragEventArgs e)
    {
        ResetDropZoneGlow(sender);
        var dropped = DroppedFiles(e);
        if (dropped.Any(Directory.Exists) && !RequirePro(ProFeature.BatchUnlimited)) return;
        var pdfs = PdfToolService.ExpandFilesAndFolders(dropped, [".pdf"], allowFolders: IsPro);
        if (pdfs.Count == 0) { ShowError(T("พื้นที่นี้รับเฉพาะไฟล์ PDF", "Only PDF files are accepted here.")); return; }
        AddWatermarkPdfs(pdfs);
    }
    private void AddWatermarkPdfs(IEnumerable<string> files)
    {
        var accepted = files.Where(IsPdf).ToList();
        if (!IsPro && (WatermarkPdfFiles.Count + accepted.Count) > 1)
        {
            if (!RequirePro(ProFeature.BatchUnlimited))
            {
                if (WatermarkPdfFiles.Count == 0 && accepted.Count > 0) accepted = [accepted[0]];
                else return;
            }
        }
        AddUniqueItems(WatermarkPdfFiles, accepted, isPdf: true);
        if (accepted.Count > 0)
        {
            RememberInputFolder(accepted[0]);
            if (string.IsNullOrEmpty(WatermarkOutputText.Text))
                WatermarkOutputText.Text = PreferredOutputFolder(Path.GetDirectoryName(accepted[0]));
            WatermarkPdfList.SelectedItem ??= WatermarkPdfFiles.FirstOrDefault();
        }
    }
    private void RemoveWatermarkItem_Click(object s, RoutedEventArgs e) => RemoveSelectedItems(WatermarkPdfFiles, WatermarkPdfList);
    private void ClearWatermarkItems_Click(object s, RoutedEventArgs e) { WatermarkPdfFiles.Clear(); WatermarkPreviewImage.Source = null; WatermarkPreviewEmpty.Visibility = Visibility.Visible; WatermarkOverlayHost.Visibility = Visibility.Collapsed; WatermarkPageIndicator.Text = "0 / 0"; }
    private async void WatermarkPdfList_SelectionChanged(object s, SelectionChangedEventArgs e)
    {
        if (WatermarkPdfList.SelectedItem is not FileListItem item)
        {
            watermarkPdfPath = null; WatermarkPreviewImage.Source = null; WatermarkPreviewEmpty.Visibility = Visibility.Visible; WatermarkOverlayHost.Visibility = Visibility.Collapsed; WatermarkPageIndicator.Text = "0 / 0"; return;
        }
        watermarkPdfPath = item.FilePath; watermarkPdfPage = 0;
        await LoadPdfPreviewAsync(item.FilePath, watermarkPdfPage, WatermarkPreviewImage, WatermarkPreviewEmpty, WatermarkPageIndicator, (p, t) => { watermarkPdfPage = p; watermarkPdfTotalPages = t; });
        UpdateWatermarkLiveOverlay();
    }
    private void PickWatermarkOutput_Click(object s, RoutedEventArgs e) { var path = PickFolder(PreferredOutputFolder(WatermarkOutputText.Text)); if (path is null) return; WatermarkOutputText.Text = path; RememberOutputFolder(path); }
    private async void StartWatermark_Click(object sender, RoutedEventArgs e)
    {
        if (WatermarkPdfFiles.Count == 0) { ShowError(T("กรุณาเลือกไฟล์ PDF ก่อน", "Please select a PDF file first.")); return; }
        if (WatermarkPdfFiles.Count > 1 && !RequirePro(ProFeature.BatchUnlimited)) return;

        var isImage = WatermarkModeImageOption.IsChecked == true;
        var isTiled = WatermarkTiledCheck.IsChecked == true;
        var stampStyle = GetSelectedStampStyle();
        if (isImage && !RequirePro(ProFeature.ImageWatermark)) return;
        if ((isTiled || stampStyle != StampStyle.None) && !RequirePro(ProFeature.TiledAndStampWatermark)) return;

        var wmText = WatermarkTextInput.Text.Trim();
        var wmImage = WatermarkImagePathText.Text.Trim();
        if (!isImage && string.IsNullOrWhiteSpace(wmText)) { ShowError(T("กรุณากรอกข้อความลายน้ำ", "Please enter watermark text.")); return; }
        if (isImage && !File.Exists(wmImage)) { ShowError(T("กรุณาเลือกรูปภาพลายน้ำก่อน", "Please select a watermark image.")); return; }

        var outputFolder = PreferredOutputFolder(WatermarkOutputText.Text);
        if (string.IsNullOrWhiteSpace(outputFolder)) { ShowError(T("กรุณาเลือกโฟลเดอร์ผลลัพธ์", "Please select an output folder.")); return; }
        Directory.CreateDirectory(outputFolder);

        var paths = WatermarkPdfFiles.Select(x => x.FilePath).ToList();
        var potential = paths.Select(p => Path.Combine(outputFolder, $"{Path.GetFileNameWithoutExtension(p)}-watermarked.pdf")).ToList();
        var res = CheckDuplicatePrompt(potential);
        if (res == DuplicateResolution.Cancel) return;
        Func<string, string>? resolver = res == DuplicateResolution.AutoRename ? PdfToolService.GetNonConflictingPath : null;

        var options = new WatermarkOptions
        {
            IsImageWatermark = isImage,
            Text = wmText,
            ImagePath = wmImage,
            FontSize = WatermarkFontSizeSlider.Value,
            ImageScalePercent = WatermarkImageScaleSlider.Value,
            Opacity = WatermarkOpacitySlider.Value / 100.0,
            AngleDegrees = GetSelectedWatermarkAngle(),
            Color = GetSelectedWatermarkColor(),
            Position = GetSelectedWatermarkPosition(),
            Scope = GetSelectedWatermarkScope(),
            CustomRange = WatermarkCustomRangeText.Text.Trim(),
            IsTiledPattern = isTiled,
            StampStyle = stampStyle
        };

        await RunTool(async (progress, ct) =>
        {
            var count = await PdfTools.BatchWatermarkPdfsAsync(paths, outputFolder, options, resolver, progress, ct);
            return new ToolResult(count, outputFolder);
        });
    }
    private async void WatermarkPrevPage_Click(object sender, RoutedEventArgs e) { if (watermarkPdfTotalPages <= 1 || watermarkPdfPage <= 0) return; watermarkPdfPage--; await LoadPdfPreviewAsync(watermarkPdfPath, watermarkPdfPage, WatermarkPreviewImage, WatermarkPreviewEmpty, WatermarkPageIndicator, (p, t) => { watermarkPdfPage = p; watermarkPdfTotalPages = t; }); UpdateWatermarkLiveOverlay(); }
    private async void WatermarkNextPage_Click(object sender, RoutedEventArgs e) { if (watermarkPdfTotalPages <= 1 || watermarkPdfPage >= watermarkPdfTotalPages - 1) return; watermarkPdfPage++; await LoadPdfPreviewAsync(watermarkPdfPath, watermarkPdfPage, WatermarkPreviewImage, WatermarkPreviewEmpty, WatermarkPageIndicator, (p, t) => { watermarkPdfPage = p; watermarkPdfTotalPages = t; }); UpdateWatermarkLiveOverlay(); }

    // 7. Protect / Unlock PDF (PRO + Batch)
    private void PickProtectPdf_Click(object s, RoutedEventArgs e) => AddProtectPdfs(PickFiles("PDF files (*.pdf)|*.pdf", true, settings.LastInputFolder));
    private void ProtectPdf_Drop(object s, System.Windows.DragEventArgs e)
    {
        ResetDropZoneGlow(s);
        var pdfs = PdfToolService.ExpandFilesAndFolders(DroppedFiles(e), [".pdf"], allowFolders: true);
        if (pdfs.Count == 0) { ShowError(T("วางไฟล์ PDF เท่านั้น", "Drop PDF file(s) only.")); return; }
        AddProtectPdfs(pdfs);
    }
    private void AddProtectPdfs(IEnumerable<string> files)
    {
        var accepted = files.Where(IsPdf).ToList();
        AddUniqueItems(ProtectPdfFiles, accepted, isPdf: true);
        if (accepted.Count > 0)
        {
            RememberInputFolder(accepted[0]);
            if (string.IsNullOrEmpty(ProtectOutputText.Text))
                ProtectOutputText.Text = PreferredOutputFolder(Path.GetDirectoryName(accepted[0]));
            ProtectPdfList.SelectedItem ??= ProtectPdfFiles.FirstOrDefault();
        }
    }
    private void RemoveProtectItem_Click(object s, RoutedEventArgs e) => RemoveSelectedItems(ProtectPdfFiles, ProtectPdfList);
    private void ClearProtectItems_Click(object s, RoutedEventArgs e) { ProtectPdfFiles.Clear(); ProtectPreviewImage.Source = null; ProtectPreviewEmpty.Visibility = Visibility.Visible; ProtectPageIndicator.Text = "0 / 0"; }
    private async void ProtectPdfList_SelectionChanged(object s, SelectionChangedEventArgs e)
    {
        if (ProtectPdfList.SelectedItem is not FileListItem item) { protectPdfPath = null; ProtectPreviewImage.Source = null; ProtectPreviewEmpty.Visibility = Visibility.Visible; ProtectPageIndicator.Text = "0 / 0"; return; }
        protectPdfPath = item.FilePath; protectPdfPage = 0;
        await LoadPdfPreviewAsync(item.FilePath, protectPdfPage, ProtectPreviewImage, ProtectPreviewEmpty, ProtectPageIndicator, (p, t) => { protectPdfPage = p; protectPdfTotalPages = t; });
        ProtectPreviewEmpty.Text = ProtectPreviewImage.Source is null && File.Exists(item.FilePath)
            ? T("ไฟล์นี้อาจถูกล็อกด้วยรหัสผ่าน\nกรอกรหัสผ่านในโหมดปลดล็อกเพื่อถอดรหัส", "This PDF may be password-protected.\nSwitch to Unlock mode and enter the password.")
            : T("เลือก PDF เพื่อดู\nตัวอย่างหน้า", "Select a PDF to preview\npages");
    }
    private void ProtectMode_Changed(object s, RoutedEventArgs e)
    {
        if (!IsInitialized) return;
        var isLock = LockPdfOption.IsChecked == true;
        LockPasswordPanel.Visibility = isLock ? Visibility.Visible : Visibility.Collapsed;
        UnlockPasswordPanel.Visibility = isLock ? Visibility.Collapsed : Visibility.Visible;
        UpdateProtectButtonText();
    }
    private void UpdateProtectButtonText()
    {
        if (!IsInitialized) return;
        StartProtectButton.Content = LockPdfOption.IsChecked == true
            ? T("🔒 บันทึก PDF ที่ล็อกรหัสผ่าน", "🔒 Save protected PDF")
            : T("🔓 บันทึก PDF ที่ปลดล็อกแล้ว", "🔓 Save unlocked PDF");
    }
    private void PickProtectOutput_Click(object s, RoutedEventArgs e) { var path = PickFolder(PreferredOutputFolder(ProtectOutputText.Text)); if (path is null) return; ProtectOutputText.Text = path; RememberOutputFolder(path); }
    private async void StartProtect_Click(object s, RoutedEventArgs e)
    {
        if (!RequirePro(ProFeature.ProtectUnlockPdf)) return;
        if (ProtectPdfFiles.Count == 0) { ShowError(T("กรุณาเลือกไฟล์ PDF ก่อน", "Please select a PDF file first.")); return; }

        var outputFolder = PreferredOutputFolder(ProtectOutputText.Text);
        if (string.IsNullOrWhiteSpace(outputFolder)) { ShowError(T("กรุณาเลือกโฟลเดอร์ผลลัพธ์", "Please select an output folder.")); return; }
        Directory.CreateDirectory(outputFolder);

        var paths = ProtectPdfFiles.Select(x => x.FilePath).ToList();
        var isLock = LockPdfOption.IsChecked == true;
        var suffix = isLock ? "-protected.pdf" : "-unlocked.pdf";
        var res = CheckDuplicatePrompt(paths.Select(p => Path.Combine(outputFolder, $"{Path.GetFileNameWithoutExtension(p)}{suffix}")).ToList());
        if (res == DuplicateResolution.Cancel) return;
        Func<string, string>? resolver = res == DuplicateResolution.AutoRename ? PdfToolService.GetNonConflictingPath : null;

        if (isLock)
        {
            var userPass = ProtectUserPassBox.Password;
            var ownerPass = ProtectOwnerPassBox.Password;
            if (string.IsNullOrEmpty(userPass) && string.IsNullOrEmpty(ownerPass)) { ShowError(T("กรุณากรอกรหัสผ่านอย่างน้อย 1 ช่อง", "Please enter at least one password.")); return; }
            var allowPrint = AllowPrintCheck.IsChecked == true;
            var allowCopy = AllowCopyCheck.IsChecked == true;
            var allowModify = AllowModifyCheck.IsChecked == true;
            await RunTool(async (progress, ct) =>
            {
                var count = await PdfTools.BatchProtectPdfsAsync(paths, outputFolder, userPass, ownerPass, allowPrint, allowCopy, allowModify, resolver, progress, ct);
                return new ToolResult(count, outputFolder);
            });
        }
        else
        {
            var pass = UnlockPassBox.Password;
            if (string.IsNullOrEmpty(pass)) { ShowError(T("กรุณากรอกรหัสผ่านปัจจุบันของไฟล์ PDF", "Please enter the PDF password.")); return; }
            await RunTool(async (progress, ct) =>
            {
                var count = await PdfTools.BatchUnlockPdfsAsync(paths, outputFolder, pass, resolver, progress, ct);
                return new ToolResult(count, outputFolder);
            });
        }
    }
    private async void ProtectPrevPage_Click(object sender, RoutedEventArgs e) { if (protectPdfTotalPages <= 1 || protectPdfPage <= 0) return; protectPdfPage--; await LoadPdfPreviewAsync(protectPdfPath, protectPdfPage, ProtectPreviewImage, ProtectPreviewEmpty, ProtectPageIndicator, (p, t) => { protectPdfPage = p; protectPdfTotalPages = t; }); }
    private async void ProtectNextPage_Click(object sender, RoutedEventArgs e) { if (protectPdfTotalPages <= 1 || protectPdfPage >= protectPdfTotalPages - 1) return; protectPdfPage++; await LoadPdfPreviewAsync(protectPdfPath, protectPdfPage, ProtectPreviewImage, ProtectPreviewEmpty, ProtectPageIndicator, (p, t) => { protectPdfPage = p; protectPdfTotalPages = t; }); }

    // Preview, Cancellation & Shared Helpers
    private async Task LoadPdfPreviewAsync(
        string? path,
        int pageIndex,
        System.Windows.Controls.Image target,
        TextBlock empty,
        TextBlock? indicator = null,
        Action<int, int>? onPageCountUpdated = null)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            target.Source = null; empty.Visibility = Visibility.Visible;
            if (indicator is not null) indicator.Text = "0 / 0";
            return;
        }
        try
        {
            var total = await Task.Run(() => PdfToolService.GetPageCount(path));
            if (total == 0) throw new InvalidDataException();

            var safePage = Math.Clamp(pageIndex, 0, total - 1);
            onPageCountUpdated?.Invoke(safePage, total);
            if (indicator is not null) indicator.Text = $"{safePage + 1} / {total}";

            var previewFolder = Path.Combine(Path.GetTempPath(), "BatchCraft", "Preview");
            Directory.CreateDirectory(previewFolder);
            var preview = Path.Combine(previewFolder, $"preview-{Math.Abs(path.GetHashCode())}-p{safePage}.png");

            await Task.Run(() =>
            {
                using var input = File.OpenRead(path);
                Conversion.SavePng(preview, input, page: safePage);
            });

            target.Source = LoadBitmap(preview);
            empty.Visibility = Visibility.Collapsed;
        }
        catch
        {
            target.Source = null; empty.Visibility = Visibility.Visible;
            if (indicator is not null) indicator.Text = "0 / 0";
        }
    }

    private static BitmapImage LoadBitmap(string path)
    {
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.UriSource = new Uri(path, UriKind.Absolute);
        image.EndInit();
        image.Freeze();
        return image;
    }

    private static BitmapSource LoadBitmapSupportingWebp(string path)
    {
        if (Path.GetExtension(path).Equals(".webp", StringComparison.OrdinalIgnoreCase))
        {
            using var sk = SKBitmap.Decode(path) ?? throw new InvalidDataException("Invalid WebP image");
            using var img = SKImage.FromBitmap(sk);
            using var png = img.Encode(SKEncodedImageFormat.Png, 100);
            using var ms = new MemoryStream(png.ToArray());
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.StreamSource = ms;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        return LoadBitmap(path);
    }

    private void CancelWork_Click(object sender, RoutedEventArgs e)
    {
        activeWorkCts?.Cancel();
        CancelWorkButton.IsEnabled = false;
        GlobalStatus.Text = T("กำลังยกเลิกการทำงาน…", "Cancelling…");
    }

    private async Task RunTool(Func<IProgress<ToolProgress>, CancellationToken, Task<ToolResult>> operation)
    {
        activeWorkCts?.Dispose();
        activeWorkCts = new CancellationTokenSource();
        var ct = activeWorkCts.Token;

        try
        {
            MainTabs.IsEnabled = false;
            OpenOutputButton.Visibility = Visibility.Collapsed;
            CancelWorkButton.Visibility = Visibility.Visible;
            CancelWorkButton.IsEnabled = true;
            WorkProgress.Value = 0;

            var progress = new Progress<ToolProgress>(p =>
            {
                WorkProgress.Maximum = Math.Max(1, p.Total);
                WorkProgress.Value = p.Current;
                ProgressText.Text = T($"กำลังทำ {p.Current} / {p.Total}", $"Processing {p.Current} / {p.Total}");
            });

            GlobalStatus.Text = T("กำลังทำงาน…", "Working…");
            var result = await operation(progress, ct);
            latestOutputFolder = result.OutputFolder;
            RememberOutputFolder(result.OutputFolder);
            var summary = string.IsNullOrWhiteSpace(result.SummaryNote)
                ? T($"✓ เสร็จแล้ว {result.SuccessCount} รายการ / ผิดพลาด 0", $"✓ Completed {result.SuccessCount} item(s) / errors 0")
                : result.SummaryNote;
            GlobalStatus.Text = summary;
            ProgressText.Text = T("เสร็จสมบูรณ์", "Complete");
            OpenOutputButton.Visibility = Visibility.Visible;
            ShowSuccessToast(summary);
        }
        catch (OperationCanceledException)
        {
            GlobalStatus.Text = T("ยกเลิกการทำงานแล้ว", "Operation cancelled");
            ProgressText.Text = "";
            WorkProgress.Value = 0;
        }
        catch (Exception ex)
        {
            feedbackService.AppendErrorLog("RunTool", ex);
            ShowError(ex.Message);
            GlobalStatus.Text = T("ทำงานไม่สำเร็จ / ผิดพลาด 1", "Operation failed / errors 1");
            ProgressText.Text = "";
        }
        finally
        {
            MainTabs.IsEnabled = true;
            CancelWorkButton.Visibility = Visibility.Collapsed;
            activeWorkCts?.Dispose();
            activeWorkCts = null;
        }
    }

    private void RememberInputFolder(string file) { settings.LastInputFolder = Path.GetDirectoryName(file) ?? settings.LastInputFolder; SaveSettings(); }
    private void RememberOutputFolder(string folder) { settings.LastOutputFolder = folder; SaveSettings(); }
    private string PreferredOutputFolder(string? fallback = null) { if (Directory.Exists(settings.DefaultOutputFolder)) return settings.DefaultOutputFolder; if (Directory.Exists(settings.LastOutputFolder)) return settings.LastOutputFolder; if (Directory.Exists(fallback)) return fallback!; return Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments); }

    private async void CheckUpdate_Click(object sender, RoutedEventArgs e) => await CheckForUpdatesAsync(false);
    private async Task CheckForUpdatesAsync(bool silent)
    {
        try
        {
            if (!silent) GlobalStatus.Text = T("กำลังตรวจอัปเดต…", "Checking for updates…");
            var update = await updater.CheckAsync();
            if (update is null) { if (!silent) GlobalStatus.Text = T("คุณใช้เวอร์ชันล่าสุดแล้ว", "You have the latest version"); return; }
            var answer = System.Windows.MessageBox.Show(T($"มี BatchCraft เวอร์ชัน {update.Version} ใหม่\nต้องการดาวน์โหลดและติดตั้งตอนนี้หรือไม่?", $"BatchCraft {update.Version} is available.\nDownload and install it now?"), T("พบเวอร์ชันใหม่", "Update available"), MessageBoxButton.YesNo, MessageBoxImage.Information);
            if (answer != MessageBoxResult.Yes) return;
            var progress = new Progress<int>(x => { WorkProgress.Maximum = 100; WorkProgress.Value = x; ProgressText.Text = $"{x}%"; });
            await updater.DownloadAndInstallAsync(update, progress);
            System.Windows.Application.Current.Shutdown();
        }
        catch (Exception ex) { if (!silent) ShowError(T($"ตรวจอัปเดตไม่สำเร็จ: {ex.Message}", $"Update check failed: {ex.Message}")); }
    }

    private void ShowSuccessToast(string message)
    {
        if (ToastBanner is null) return;
        ToastMessageText.Text = message;
        ToastOpenFolderBtn.Visibility = Directory.Exists(latestOutputFolder) ? Visibility.Visible : Visibility.Collapsed;
        ToastBanner.Visibility = Visibility.Visible;

        var fade = new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(210))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        var slide = new DoubleAnimation(16.0, 0.0, TimeSpan.FromMilliseconds(210))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        ToastBanner.BeginAnimation(OpacityProperty, fade);
        ToastTranslate.BeginAnimation(TranslateTransform.YProperty, slide);

        toastTimer?.Stop();
        toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5.5) };
        toastTimer.Tick += (_, _) =>
        {
            toastTimer?.Stop();
            ToastBanner.Visibility = Visibility.Collapsed;
        };
        toastTimer.Start();
    }

    private void DismissToast_Click(object sender, RoutedEventArgs e)
    {
        toastTimer?.Stop();
        ToastBanner.Visibility = Visibility.Collapsed;
    }

    private void OpenOutput_Click(object sender, RoutedEventArgs e) { if (Directory.Exists(latestOutputFolder)) Process.Start(new ProcessStartInfo("explorer.exe", latestOutputFolder) { UseShellExecute = true }); }
    private void ProjectPage_Click(object sender, RoutedEventArgs e) => OpenWeb("https://github.com/nikonboy2532-stack/BatchCraft-Downloads");
    private static void OpenWeb(string url) => Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
    private void Files_DragOver(object sender, System.Windows.DragEventArgs e)
    {
        if (e.Data.GetDataPresent("BatchCraftReorderItem")) { e.Effects = System.Windows.DragDropEffects.Move; e.Handled = true; return; }
        e.Effects = e.Data.GetDataPresent(System.Windows.DataFormats.FileDrop) ? System.Windows.DragDropEffects.Copy : System.Windows.DragDropEffects.None;
        e.Handled = true;
    }
    private static string[] DroppedFiles(System.Windows.DragEventArgs e) => e.Data.GetData(System.Windows.DataFormats.FileDrop) as string[] ?? [];
    private static bool IsPdf(string path) => File.Exists(path) && Path.GetExtension(path).Equals(".pdf", StringComparison.OrdinalIgnoreCase);
    private static string[] PickFiles(string filter, bool multiple, string initial) { var dialog = new Microsoft.Win32.OpenFileDialog { Filter = filter, Multiselect = multiple, InitialDirectory = Directory.Exists(initial) ? initial : "" }; return dialog.ShowDialog() == true ? dialog.FileNames : []; }
    private string? PickOutputPdf(string name) { var dialog = new Microsoft.Win32.SaveFileDialog { Filter = T("ไฟล์ PDF (*.pdf)|*.pdf", "PDF files (*.pdf)|*.pdf"), FileName = name, DefaultExt = ".pdf", InitialDirectory = PreferredOutputFolder() }; var result = dialog.ShowDialog() == true ? dialog.FileName : null; if (result is not null) RememberOutputFolder(Path.GetDirectoryName(result)!); return result; }
    private static string? PickFolder(string initial) { using var dialog = new Forms.FolderBrowserDialog { InitialDirectory = Directory.Exists(initial) ? initial : "" }; return dialog.ShowDialog() == Forms.DialogResult.OK ? dialog.SelectedPath : null; }

    private static int AddUniqueItems(ObservableCollection<FileListItem> target, IEnumerable<string> paths, bool isPdf)
    {
        var added = 0;
        foreach (var path in paths)
        {
            if (target.Any(x => x.FilePath.Equals(path, StringComparison.OrdinalIgnoreCase))) continue;
            target.Add(new FileListItem(path, isPdf));
            added++;
        }
        return added;
    }

    private static void RemoveSelectedItems(ObservableCollection<FileListItem> list, System.Windows.Controls.ListBox listBox)
    {
        var selected = listBox.SelectedItems.OfType<FileListItem>().ToList();
        if (selected.Count == 0 && listBox.SelectedItem is FileListItem single) selected.Add(single);
        foreach (var item in selected) list.Remove(item);
    }

    private static void MoveSelected(ObservableCollection<FileListItem> list, FileListItem? item, int offset)
    {
        if (item is null) return;
        var old = list.IndexOf(item);
        var next = old + offset;
        if (next >= 0 && next < list.Count) list.Move(old, next);
    }

    private static void SortCollectionByName(ObservableCollection<FileListItem> list)
    {
        var sorted = list.OrderBy(x => x.FileName, StringComparer.OrdinalIgnoreCase).ToList();
        list.Clear();
        foreach (var item in sorted) list.Add(item);
    }

    private static void ShowError(string text) => System.Windows.MessageBox.Show(text, "BatchCraft", MessageBoxButton.OK, MessageBoxImage.Warning);
    private sealed record ToolResult(int SuccessCount, string OutputFolder, string? SummaryNote = null);
}
