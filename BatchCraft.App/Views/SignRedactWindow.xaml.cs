using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using BatchCraft.App.Services;
using PDFtoImage;

namespace BatchCraft.App.Views;

public partial class SignRedactWindow : Window
{
    private readonly string _inputPdf;
    private readonly PdfToolService _pdfTools;
    private readonly Func<string, string?> _pickSavePath;
    private readonly List<PdfOverlayAnnotation> _annotations = [];

    private int _currentPage;
    private int _totalPages = 1;
    private PdfOverlayAnnotation? _selectedAnnotation;
    private bool _syncingSliders;

    private bool _isDragging;
    private System.Windows.Point _dragMouseOffset;
    private FrameworkElement? _dragVisual;

    public string? SavedOutputPath { get; private set; }

    public SignRedactWindow(string inputPdf, PdfToolService pdfTools, Func<string, string?> pickSavePath, AppTheme activeTheme)
    {
        InitializeComponent();
        WindowChromeHelper.AttachAndApply(this, activeTheme);
        _inputPdf = inputPdf;
        _pdfTools = pdfTools;
        _pickSavePath = pickSavePath;

        StampTextInput.Text = PdfToolService.GetThaiBuddhistDateString();
        ConfigureInkPen(System.Windows.Media.Color.FromRgb(30, 58, 138));

        Loaded += async (_, _) => await InitializeDocumentAsync();
    }

    private void ConfigureInkPen(System.Windows.Media.Color color)
    {
        SignatureInkCanvas.DefaultDrawingAttributes = new DrawingAttributes
        {
            Color = color,
            Width = 3.2,
            Height = 3.2,
            FitToCurve = true,
            IgnorePressure = false
        };
    }

    private async Task InitializeDocumentAsync()
    {
        try
        {
            _totalPages = await Task.Run(() => PdfToolService.GetPageCount(_inputPdf));
            DocSubtitleText.Text = $"{Path.GetFileName(_inputPdf)} • ทั้งหมด {_totalPages} หน้า";
            _currentPage = 0;
            await RenderCurrentPageAsync();
        }
        catch (Exception ex)
        {
            FooterHintText.Text = $"ไม่สามารถเปิดไฟล์ PDF: {ex.Message}";
        }
    }

    private async Task RenderCurrentPageAsync()
    {
        PageCounterText.Text = $"{_currentPage + 1} / {_totalPages}";
        var cacheDir = Path.Combine(Path.GetTempPath(), "BatchCraft", "SignStudio");
        Directory.CreateDirectory(cacheDir);
        var pngPath = Path.Combine(cacheDir, $"sign-{Math.Abs(_inputPdf.GetHashCode())}-p{_currentPage}.png");
        var renderOpts = new PDFtoImage.RenderOptions(Dpi: 150);

        await Task.Run(() =>
        {
            using var fs = File.OpenRead(_inputPdf);
            Conversion.SavePng(pngPath, fs, page: _currentPage, options: renderOpts);
        });

        var bmp = new BitmapImage();
        bmp.BeginInit();
        bmp.CacheOption = BitmapCacheOption.OnLoad;
        bmp.UriSource = new Uri(pngPath, UriKind.Absolute);
        bmp.EndInit();
        bmp.Freeze();

        PagePreviewImage.Source = bmp;
        RebuildOverlayCanvas();
    }

    private void PagePreviewImage_SizeChanged(object sender, SizeChangedEventArgs e) => RebuildOverlayCanvas();

    private void RebuildOverlayCanvas()
    {
        OverlayCanvas.Children.Clear();
        var canvasW = PagePreviewImage.ActualWidth;
        var canvasH = PagePreviewImage.ActualHeight;
        if (canvasW < 10 || canvasH < 10) return;

        foreach (var ann in _annotations.Where(a => a.PageIndex == _currentPage))
        {
            var isSelected = ReferenceEquals(ann, _selectedAnnotation);
            var container = new Border
            {
                Width = Math.Max(16, ann.NormW * canvasW),
                Height = Math.Max(14, ann.NormH * canvasH),
                BorderBrush = isSelected
                    ? new SolidColorBrush(System.Windows.Media.Color.FromRgb(37, 99, 235))
                    : new SolidColorBrush(System.Windows.Media.Color.FromArgb(140, 100, 116, 139)),
                BorderThickness = new Thickness(isSelected ? 2 : 1),
                CornerRadius = new CornerRadius(ann.Kind == OverlayAnnotationKind.TrueRedaction ? 0 : 4),
                Cursor = System.Windows.Input.Cursors.SizeAll,
                Tag = ann
            };

            if (ann.Kind == OverlayAnnotationKind.TrueRedaction)
            {
                var fill = (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(ann.ColorHex);
                container.Background = new SolidColorBrush(fill);
            }
            else if (ann.Kind == OverlayAnnotationKind.SignatureOrImage && ann.ImagePngBytes is { Length: > 0 })
            {
                container.Background = new SolidColorBrush(System.Windows.Media.Color.FromArgb(18, 37, 99, 235));
                using var ms = new MemoryStream(ann.ImagePngBytes);
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.StreamSource = ms;
                bmp.EndInit();
                bmp.Freeze();
                container.Child = new System.Windows.Controls.Image { Source = bmp, Stretch = Stretch.Fill };
            }
            else if (ann.Kind == OverlayAnnotationKind.TextStamp)
            {
                container.Background = new SolidColorBrush(System.Windows.Media.Color.FromArgb(20, 37, 99, 235));
                var col = (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(ann.ColorHex);
                container.Child = new Viewbox
                {
                    Stretch = Stretch.Uniform,
                    HorizontalAlignment = System.Windows.HorizontalAlignment.Left,
                    Child = new TextBlock
                    {
                        Text = ann.Text,
                        FontWeight = FontWeights.Bold,
                        Foreground = new SolidColorBrush(col),
                        Margin = new Thickness(4, 1, 4, 1)
                    }
                };
            }

            Canvas.SetLeft(container, ann.NormX * canvasW);
            Canvas.SetTop(container, ann.NormY * canvasH);

            container.MouseLeftButtonDown += OverlayItem_MouseLeftButtonDown;
            container.MouseMove += OverlayItem_MouseMove;
            container.MouseLeftButtonUp += OverlayItem_MouseLeftButtonUp;

            OverlayCanvas.Children.Add(container);
        }
    }

    private void OverlayItem_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: PdfOverlayAnnotation ann } el) return;
        SelectAnnotation(ann);
        _isDragging = true;
        _dragVisual = el;
        _dragMouseOffset = e.GetPosition(el);
        el.CaptureMouse();
        e.Handled = true;
    }

    private void OverlayItem_MouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (!_isDragging || _dragVisual is not { Tag: PdfOverlayAnnotation ann }) return;
        var cw = PagePreviewImage.ActualWidth;
        var ch = PagePreviewImage.ActualHeight;
        if (cw <= 1 || ch <= 1) return;

        var posOnCanvas = e.GetPosition(OverlayCanvas);
        var nextLeft = Math.Clamp(posOnCanvas.X - _dragMouseOffset.X, 0, Math.Max(0, cw - _dragVisual.Width));
        var nextTop = Math.Clamp(posOnCanvas.Y - _dragMouseOffset.Y, 0, Math.Max(0, ch - _dragVisual.Height));

        Canvas.SetLeft(_dragVisual, nextLeft);
        Canvas.SetTop(_dragVisual, nextTop);
        ann.NormX = nextLeft / cw;
        ann.NormY = nextTop / ch;
    }

    private void OverlayItem_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isDragging) return;
        _isDragging = false;
        _dragVisual?.ReleaseMouseCapture();
        _dragVisual = null;
        RebuildOverlayCanvas();
    }

    private void SelectAnnotation(PdfOverlayAnnotation? ann)
    {
        _selectedAnnotation = ann;
        if (ann is null)
        {
            SelectedItemLabel.Text = "ยังไม่ได้เลือกรายการบนหน้ากระดาษ";
            return;
        }

        _syncingSliders = true;
        ItemWidthSlider.Value = Math.Clamp(ann.NormW * 100.0, ItemWidthSlider.Minimum, ItemWidthSlider.Maximum);
        ItemHeightSlider.Value = Math.Clamp(ann.NormH * 100.0, ItemHeightSlider.Minimum, ItemHeightSlider.Maximum);
        _syncingSliders = false;

        SelectedItemLabel.Text = ann.Kind switch
        {
            OverlayAnnotationKind.TrueRedaction => "เลือกอยู่: ⬛ แถบคาดดำปิดข้อมูลลับ",
            OverlayAnnotationKind.TextStamp => $"เลือกอยู่: 📅 ข้อความ \"{ann.Text}\"",
            _ => "เลือกอยู่: ✍️ ลายเซ็น / ตราประทับ"
        };
    }

    private void SelectedSize_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_syncingSliders || _selectedAnnotation is null) return;
        _selectedAnnotation.NormW = Math.Clamp(ItemWidthSlider.Value / 100.0, 0.03, 0.95);
        _selectedAnnotation.NormH = Math.Clamp(ItemHeightSlider.Value / 100.0, 0.02, 0.90);
        _selectedAnnotation.NormX = Math.Clamp(_selectedAnnotation.NormX, 0, 1.0 - _selectedAnnotation.NormW);
        _selectedAnnotation.NormY = Math.Clamp(_selectedAnnotation.NormY, 0, 1.0 - _selectedAnnotation.NormH);
        RebuildOverlayCanvas();
    }

    private void InkBlue_Click(object s, RoutedEventArgs e) => ConfigureInkPen(System.Windows.Media.Color.FromRgb(30, 58, 138));
    private void InkBlack_Click(object s, RoutedEventArgs e) => ConfigureInkPen(System.Windows.Media.Color.FromRgb(15, 23, 42));
    private void InkRed_Click(object s, RoutedEventArgs e) => ConfigureInkPen(System.Windows.Media.Color.FromRgb(220, 38, 38));
    private void ClearInk_Click(object s, RoutedEventArgs e) => SignatureInkCanvas.Strokes.Clear();

    private void PlaceDrawnSignature_Click(object sender, RoutedEventArgs e)
    {
        if (SignatureInkCanvas.Strokes.Count == 0)
        {
            System.Windows.MessageBox.Show(this, "กรุณาวาดลายเซ็นในช่องสีขาวก่อนกดวางครับ", "BatchCraft", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var bounds = SignatureInkCanvas.Strokes.GetBounds();
        if (bounds.Width < 4 || bounds.Height < 4) return;

        var pad = 8.0;
        var w = (int)Math.Ceiling(bounds.Width + pad * 2);
        var h = (int)Math.Ceiling(bounds.Height + pad * 2);

        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.PushTransform(new TranslateTransform(-bounds.Left + pad, -bounds.Top + pad));
            SignatureInkCanvas.Strokes.Draw(dc);
        }

        var rtb = new RenderTargetBitmap(w * 2, h * 2, 192, 192, PixelFormats.Pbgra32);
        rtb.Render(dv);

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(rtb));
        using var ms = new MemoryStream();
        encoder.Save(ms);

        var aspect = h / (double)Math.Max(1, w);
        var normW = 0.26;
        var normH = Math.Clamp(normW * aspect * 0.75, 0.05, 0.28);

        var ann = new PdfOverlayAnnotation
        {
            PageIndex = _currentPage,
            Kind = OverlayAnnotationKind.SignatureOrImage,
            NormX = 0.62,
            NormY = 0.78,
            NormW = normW,
            NormH = normH,
            ImagePngBytes = ms.ToArray()
        };
        _annotations.Add(ann);
        SelectAnnotation(ann);
        RebuildOverlayCanvas();
    }

    private void ImportSignatureImage_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = "เลือกรูปลายเซ็นหรือตราประทับ (.png / .jpg / .webp)",
            Filter = "Image Files|*.png;*.jpg;*.jpeg;*.webp;*.bmp"
        };
        if (dlg.ShowDialog() != true) return;

        try
        {
            byte[] pngBytes;
            if (AutoRemoveWhiteBgCheck.IsChecked == true)
            {
                pngBytes = PdfToolService.RemoveWhiteBackgroundToPng(dlg.FileName);
            }
            else
            {
                using var sk = SkiaSharp.SKBitmap.Decode(dlg.FileName) ?? throw new InvalidDataException("Invalid image");
                using var img = SkiaSharp.SKImage.FromBitmap(sk);
                using var d = img.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
                pngBytes = d.ToArray();
            }

            using var skCheck = SkiaSharp.SKBitmap.Decode(pngBytes);
            var aspect = skCheck is not null && skCheck.Width > 0 ? skCheck.Height / (double)skCheck.Width : 0.5;
            var normW = 0.25;
            var normH = Math.Clamp(normW * aspect * 0.75, 0.05, 0.35);

            var ann = new PdfOverlayAnnotation
            {
                PageIndex = _currentPage,
                Kind = OverlayAnnotationKind.SignatureOrImage,
                NormX = 0.60,
                NormY = 0.75,
                NormW = normW,
                NormH = normH,
                ImagePngBytes = pngBytes
            };
            _annotations.Add(ann);
            SelectAnnotation(ann);
            RebuildOverlayCanvas();
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show(this, $"ไม่สามารถนำเข้ารูปได้: {ex.Message}", "BatchCraft", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void PlaceDateStamp_Click(object sender, RoutedEventArgs e)
    {
        var txt = StampTextInput.Text?.Trim();
        if (string.IsNullOrWhiteSpace(txt)) return;

        var ann = new PdfOverlayAnnotation
        {
            PageIndex = _currentPage,
            Kind = OverlayAnnotationKind.TextStamp,
            Text = txt,
            ColorHex = "#1E3A8A",
            NormX = 0.60,
            NormY = 0.86,
            NormW = 0.24,
            NormH = 0.04,
            FontSizePt = 13
        };
        _annotations.Add(ann);
        SelectAnnotation(ann);
        RebuildOverlayCanvas();
    }

    private void AddBlackRedaction_Click(object sender, RoutedEventArgs e) => AddRedactionBox("#000000");
    private void AddWhiteRedaction_Click(object sender, RoutedEventArgs e) => AddRedactionBox("#FFFFFF");

    private void AddRedactionBox(string hex)
    {
        var ann = new PdfOverlayAnnotation
        {
            PageIndex = _currentPage,
            Kind = OverlayAnnotationKind.TrueRedaction,
            ColorHex = hex,
            NormX = 0.32,
            NormY = 0.42,
            NormW = 0.32,
            NormH = 0.05
        };
        _annotations.Add(ann);
        SelectAnnotation(ann);
        RebuildOverlayCanvas();
    }

    private void DeleteSelected_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedAnnotation is null) return;
        _annotations.Remove(_selectedAnnotation);
        SelectAnnotation(_annotations.LastOrDefault(a => a.PageIndex == _currentPage));
        RebuildOverlayCanvas();
    }

    private void ClearCurrentPage_Click(object sender, RoutedEventArgs e)
    {
        _annotations.RemoveAll(a => a.PageIndex == _currentPage);
        SelectAnnotation(null);
        RebuildOverlayCanvas();
    }

    private async void PrevPage_Click(object sender, RoutedEventArgs e)
    {
        if (_currentPage <= 0) return;
        _currentPage--;
        SelectAnnotation(_annotations.LastOrDefault(a => a.PageIndex == _currentPage));
        await RenderCurrentPageAsync();
    }

    private async void NextPage_Click(object sender, RoutedEventArgs e)
    {
        if (_currentPage >= _totalPages - 1) return;
        _currentPage++;
        SelectAnnotation(_annotations.LastOrDefault(a => a.PageIndex == _currentPage));
        await RenderCurrentPageAsync();
    }

    private async void SavePdf_Click(object sender, RoutedEventArgs e)
    {
        if (_annotations.Count == 0)
        {
            System.Windows.MessageBox.Show(this, "ยังไม่ได้วางลายเซ็นหรือแถบคาดดำบนเอกสารครับ", "BatchCraft", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var hasRedact = _annotations.Any(a => a.Kind == OverlayAnnotationKind.TrueRedaction);
        var suffix = hasRedact ? "-redacted.pdf" : "-signed.pdf";
        var outputPdf = _pickSavePath($"{Path.GetFileNameWithoutExtension(_inputPdf)}{suffix}");
        if (string.IsNullOrWhiteSpace(outputPdf)) return;

        SavePdfButton.IsEnabled = false;
        FooterHintText.Text = "กำลังประมวลผลและบันทึกไฟล์ PDF…";
        try
        {
            await _pdfTools.ApplySignaturesAndRedactionsAsync(_inputPdf, outputPdf, _annotations.ToList());
            SavedOutputPath = outputPdf;
            DialogResult = true;
            Close();
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show(this, ex.Message, "BatchCraft", MessageBoxButton.OK, MessageBoxImage.Warning);
            SavePdfButton.IsEnabled = true;
        }
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
