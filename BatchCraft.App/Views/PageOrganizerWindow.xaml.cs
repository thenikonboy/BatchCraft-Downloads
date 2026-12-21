using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using BatchCraft.App.Services;
using PDFtoImage;

namespace BatchCraft.App.Views;

public partial class PageOrganizerWindow : Window
{
    private readonly string _inputPdf;
    private readonly PdfToolService _pdfTools;
    private readonly Func<string, string?> _pickSavePath;
    private readonly CancellationTokenSource _loadCts = new();
    private readonly List<PageCardState> _pages = [];
    private int _originalCount;

    public string? SavedOutputPath { get; private set; }

    public PageOrganizerWindow(string inputPdf, PdfToolService pdfTools, Func<string, string?> pickSavePath, AppTheme activeTheme)
    {
        InitializeComponent();
        WindowChromeHelper.AttachAndApply(this, activeTheme);
        _inputPdf = inputPdf;
        _pdfTools = pdfTools;
        _pickSavePath = pickSavePath;
        Closed += (_, _) => _loadCts.Cancel();
        Loaded += async (_, _) => await LoadThumbnailsAsync();
    }

    private async Task LoadThumbnailsAsync()
    {
        try
        {
            StatusText.Text = "กำลังโหลดภาพตัวอย่างทุกหน้า…";
            _originalCount = await Task.Run(() => PdfToolService.GetPageCount(_inputPdf), _loadCts.Token);
            FileInfoText.Text = $"{Path.GetFileName(_inputPdf)} • ทั้งหมด {_originalCount} หน้า";

            _pages.Clear();
            for (var i = 0; i < _originalCount; i++)
                _pages.Add(new PageCardState(i));

            RebuildCards();

            var previewDir = Path.Combine(Path.GetTempPath(), "BatchCraft", "Organizer", $"{Math.Abs(_inputPdf.GetHashCode())}");
            Directory.CreateDirectory(previewDir);
            var renderOpts = new PDFtoImage.RenderOptions(Dpi: 72);

            for (var i = 0; i < _originalCount; i++)
            {
                if (_loadCts.IsCancellationRequested) return;
                var idx = i;
                var thumbPath = Path.Combine(previewDir, $"p{idx}.png");
                await Task.Run(() =>
                {
                    using var fs = File.OpenRead(_inputPdf);
                    Conversion.SavePng(thumbPath, fs, page: idx, options: renderOpts);
                }, _loadCts.Token);

                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.UriSource = new Uri(thumbPath, UriKind.Absolute);
                bmp.EndInit();
                bmp.Freeze();

                var state = _pages.FirstOrDefault(p => p.SourceIndex == idx);
                if (state is not null)
                {
                    state.Thumbnail = bmp;
                    if (state.ImageControl is not null)
                        state.ImageControl.Source = bmp;
                }
                StatusText.Text = $"โหลดภาพตัวอย่างแล้ว {idx + 1} / {_originalCount} หน้า";
            }
            UpdateStatusCount();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            StatusText.Text = $"โหลดหน้า PDF ไม่สำเร็จ: {ex.Message}";
        }
    }

    private void RebuildCards()
    {
        ThumbnailsPanel.Children.Clear();
        for (var pos = 0; pos < _pages.Count; pos++)
        {
            var page = _pages[pos];
            var currentPos = pos;

            var card = new Border
            {
                Width = 172,
                Margin = new Thickness(0, 0, 12, 12),
                Padding = new Thickness(10),
                CornerRadius = new CornerRadius(10),
                Background = (System.Windows.Media.Brush)FindResource("InputBrush"),
                BorderBrush = (System.Windows.Media.Brush)FindResource("BorderBrush"),
                BorderThickness = new Thickness(1)
            };

            var stack = new StackPanel();
            var header = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
            var badge = new TextBlock
            {
                Text = $"หน้า {currentPos + 1} (เดิม #{page.SourceIndex + 1})",
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = (System.Windows.Media.Brush)FindResource("TextBrush")
            };
            header.Children.Add(badge);
            stack.Children.Add(header);

            var imgHost = new Border
            {
                Height = 160,
                Background = (System.Windows.Media.Brush)FindResource("DropBrush"),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(4),
                Margin = new Thickness(0, 0, 0, 8)
            };
            var img = new System.Windows.Controls.Image
            {
                Source = page.Thumbnail,
                Stretch = Stretch.Uniform,
                LayoutTransform = new RotateTransform(page.ExtraRotation)
            };
            page.ImageControl = img;
            imgHost.Child = img;
            stack.Children.Add(imgHost);

            var controls = new WrapPanel { HorizontalAlignment = System.Windows.HorizontalAlignment.Center };
            controls.Children.Add(MakeMiniBtn("◀", "เลื่อนไปทางซ้าย", () => MovePage(currentPos, -1), currentPos > 0));
            controls.Children.Add(MakeMiniBtn("▶", "เลื่อนไปทางขวา", () => MovePage(currentPos, 1), currentPos < _pages.Count - 1));
            controls.Children.Add(MakeMiniBtn("↻", "หมุน 90°", () =>
            {
                page.ExtraRotation = (page.ExtraRotation + 90) % 360;
                RebuildCards();
            }, true));
            controls.Children.Add(MakeMiniBtn("✕", "ลบหน้านี้", () =>
            {
                if (_pages.Count <= 1)
                {
                    System.Windows.MessageBox.Show(this, "ต้องเหลืออย่างน้อย 1 หน้าในเอกสาร", "BatchCraft", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                _pages.RemoveAt(currentPos);
                RebuildCards();
            }, true, isDanger: true));

            stack.Children.Add(controls);
            card.Child = stack;
            ThumbnailsPanel.Children.Add(card);
        }
        UpdateStatusCount();
    }

    private System.Windows.Controls.Button MakeMiniBtn(string text, string tooltip, Action onClick, bool enabled, bool isDanger = false)
    {
        var btn = new System.Windows.Controls.Button
        {
            Content = text,
            ToolTip = tooltip,
            Padding = new Thickness(7, 3, 7, 3),
            Margin = new Thickness(2),
            IsEnabled = enabled,
            FontSize = 11.5
        };
        if (isDanger) btn.Foreground = new SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#F87171"));
        btn.Click += (_, _) => onClick();
        return btn;
    }

    private void MovePage(int index, int delta)
    {
        var next = index + delta;
        if (next < 0 || next >= _pages.Count) return;
        (_pages[index], _pages[next]) = (_pages[next], _pages[index]);
        RebuildCards();
    }

    private void UpdateStatusCount()
    {
        StatusText.Text = $"คงเหลือ {_pages.Count} จาก {_originalCount} หน้า • ใช้ปุ่ม ◀ ▶ สลับหน้า, ↻ หมุนหน้า, ✕ ลบหน้า";
    }

    private async void Reset_Click(object sender, RoutedEventArgs e)
    {
        var existingThumbs = _pages.ToDictionary(p => p.SourceIndex, p => p.Thumbnail);
        _pages.Clear();
        for (var i = 0; i < _originalCount; i++)
        {
            existingThumbs.TryGetValue(i, out var thumb);
            _pages.Add(new PageCardState(i) { Thumbnail = thumb });
        }
        RebuildCards();
        await Task.CompletedTask;
    }

    private async void Save_Click(object sender, RoutedEventArgs e)
    {
        if (_pages.Count == 0) return;
        var defaultName = $"{Path.GetFileNameWithoutExtension(_inputPdf)}-organized.pdf";
        var outputPdf = _pickSavePath(defaultName);
        if (string.IsNullOrWhiteSpace(outputPdf)) return;

        SaveButton.IsEnabled = false;
        StatusText.Text = "กำลังบันทึกไฟล์ PDF…";
        try
        {
            var specs = _pages.Select(p => new PageTransformSpec(p.SourceIndex, p.ExtraRotation)).ToList();
            await _pdfTools.OrganizePdfPagesAsync(_inputPdf, specs, outputPdf);
            SavedOutputPath = outputPdf;
            DialogResult = true;
            Close();
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show(this, ex.Message, "BatchCraft", MessageBoxButton.OK, MessageBoxImage.Warning);
            SaveButton.IsEnabled = true;
        }
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private sealed class PageCardState(int sourceIndex)
    {
        public int SourceIndex { get; } = sourceIndex;
        public int ExtraRotation { get; set; }
        public BitmapSource? Thumbnail { get; set; }
        public System.Windows.Controls.Image? ImageControl { get; set; }
    }
}
