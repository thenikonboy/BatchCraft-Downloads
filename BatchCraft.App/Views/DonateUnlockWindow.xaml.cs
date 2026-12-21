using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using BatchCraft.App.Services;

namespace BatchCraft.App.Views;

public partial class DonateUnlockWindow : Window
{
    private readonly LicenseStateService _licenseService;
    private readonly FeedbackService _feedbackService;
    private readonly Action<string> _onSaveKey;

    private string _slipFileName = string.Empty;
    private string _slipBase64 = string.Empty;
    private BitmapSource? _currentZoomableQrSource;

    public DonateUnlockWindow(
        LicenseStateService licenseService,
        FeedbackService feedbackService,
        Action<string> onSaveKey,
        AppTheme activeTheme,
        string? featurePrompt = null)
    {
        InitializeComponent();
        WindowChromeHelper.AttachAndApply(this, activeTheme);
        _licenseService = licenseService;
        _feedbackService = feedbackService;
        _onSaveKey = onSaveKey;

        MachineIdBox.Text = _licenseService.MachineId;
        LicenseKeyBox.Text = _licenseService.Current.RawKey;
        ContactText.Text = DonationConfig.ContactChannelTh;

        if (!string.IsNullOrWhiteSpace(featurePrompt))
        {
            StatusBannerText.Text = $"🔒 ฟีเจอร์ \"{featurePrompt}\" สำหรับสมาชิก BatchCraft PRO • สนับสนุนครั้งเดียว ฿{DonationConfig.MinimumDonationThb:N0} ใช้งานได้ตลอดชีพ";
        }

        RefreshStatusUi();
        RenderDonateQr(DonationConfig.MinimumDonationThb);
    }

    private void RefreshStatusUi()
    {
        var st = _licenseService.Current;
        if (st.IsPro)
        {
            TierBadge.Background = new SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#10B981"));
            TierBadgeText.Foreground = System.Windows.Media.Brushes.White;
            TierBadgeText.Text = $"✓ SUPPORTER {st.Tier.ToUpperInvariant()}";
            StatusBannerText.Text = st.Message;
            ActivationMessage.Foreground = new SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#10B981"));
            ActivationMessage.Text = st.Message;
        }
        else
        {
            TierBadge.Background = new SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#EFF6FF"));
            TierBadgeText.Foreground = new SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#1D4ED8"));
            TierBadgeText.Text = "FREE EDITION";
        }
    }

    private void RenderDonateQr(decimal? amountThb)
    {
        if (amountThb is null)
        {
            try
            {
                var uri = new Uri("pack://application:,,,/Assets/DonateQrKPlus.jpg", UriKind.Absolute);
                var fullBmp = new BitmapImage();
                fullBmp.BeginInit();
                fullBmp.UriSource = uri;
                fullBmp.CacheOption = BitmapCacheOption.OnLoad;
                fullBmp.EndInit();
                fullBmp.Freeze();

                _currentZoomableQrSource = fullBmp;
                BitmapSource displayQr = fullBmp;
                if (fullBmp.PixelWidth >= 550 && fullBmp.PixelHeight >= 620)
                {
                    var cropped = new CroppedBitmap(fullBmp, new Int32Rect(167, 238, 369, 369));
                    cropped.Freeze();
                    displayQr = cropped;
                }

                RenderOptions.SetBitmapScalingMode(DonateQrImage, BitmapScalingMode.HighQuality);
                DonateQrImage.Source = displayQr;
                AmountHighlightText.Text = $"ยอดสนับสนุน ฿{DonationConfig.MinimumDonationThb:N0} • ตลอดชีพ";
                AccountNameText.Text = DonationConfig.AccountHolderName;
                PromptPayInfoText.Text = $"{DonationConfig.AccountBankLabel}\nเลขอ้างอิง K+: {DonationConfig.PromptPayId}";
                return;
            }
            catch { /* fallback to generated PromptPay QR */ }
        }

        var png = PromptPayQrService.GenerateQrPngBytes(DonationConfig.PromptPayId, amountThb, 14);
        if (png is not null)
        {
            using var ms = new MemoryStream(png);
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.StreamSource = ms;
            bmp.EndInit();
            bmp.Freeze();

            _currentZoomableQrSource = bmp;
            RenderOptions.SetBitmapScalingMode(DonateQrImage, BitmapScalingMode.NearestNeighbor);
            DonateQrImage.Source = bmp;
        }

        var shownAmt = amountThb is > 0m ? amountThb.Value : DonationConfig.MinimumDonationThb;
        AmountHighlightText.Text = $"สแกนชำระยอด ฿{shownAmt:N0} • ตลอดชีพ";
        AccountNameText.Text = DonationConfig.AccountHolderName;
        PromptPayInfoText.Text = $"{DonationConfig.AccountBankLabel}\nPromptPay: {DonationConfig.PromptPayId}";
    }

    private void OnZoomQrButtonClick(object sender, RoutedEventArgs e) => ShowQrZoomDialog();
    private void OnZoomQrClick(object sender, MouseButtonEventArgs e) => ShowQrZoomDialog();

    private void ShowQrZoomDialog()
    {
        var src = _currentZoomableQrSource ?? DonateQrImage.Source;
        if (src is null) return;

        var win = new Window
        {
            Title = "สแกน PromptPay สนับสนุน BatchCraft PRO (฿199)",
            Owner = this,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Width = 460,
            Height = 600,
            ResizeMode = ResizeMode.NoResize,
            Background = new SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#0F172A"))
        };

        var root = new Grid { Margin = new Thickness(18) };
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var card = new Border { Background = System.Windows.Media.Brushes.White, CornerRadius = new CornerRadius(14), Padding = new Thickness(14) };
        var img = new System.Windows.Controls.Image { Source = src, Stretch = Stretch.Uniform };
        RenderOptions.SetBitmapScalingMode(img, src.Width < 500 ? BitmapScalingMode.NearestNeighbor : BitmapScalingMode.HighQuality);
        card.Child = img;
        Grid.SetRow(card, 0);
        root.Children.Add(card);

        var closeBtn = new System.Windows.Controls.Button
        {
            Content = "ปิดหน้าต่างขยาย",
            Margin = new Thickness(0, 12, 0, 0),
            Padding = new Thickness(18, 8, 18, 8),
            HorizontalAlignment = System.Windows.HorizontalAlignment.Center
        };
        closeBtn.Click += (_, _) => win.Close();
        Grid.SetRow(closeBtn, 1);
        root.Children.Add(closeBtn);

        win.Content = root;
        win.ShowDialog();
    }

    private void OnAmountStandardClick(object sender, RoutedEventArgs e)
    {
        var std = ((int)DonationConfig.MinimumDonationThb).ToString();
        CustomAmountBox.Text = std;
        PaidAmountBox.Text = std;
        RenderDonateQr(DonationConfig.MinimumDonationThb);
    }

    private void OnAmountCustomClick(object sender, RoutedEventArgs e)
    {
        if (!decimal.TryParse(CustomAmountBox.Text?.Trim(), out var amt) || amt < DonationConfig.MinimumDonationThb)
        {
            ActivationMessage.Foreground = new SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#F59E0B"));
            ActivationMessage.Text = $"ขั้นต่ำในการปลดล็อก BatchCraft PRO คือ ฿{DonationConfig.MinimumDonationThb:N0} ครับ (ปรับยอดเป็นขั้นต่ำให้แล้ว)";
            amt = DonationConfig.MinimumDonationThb;
            CustomAmountBox.Text = ((int)amt).ToString();
        }
        else
        {
            ActivationMessage.Text = string.Empty;
        }
        PaidAmountBox.Text = Math.Round(amt, 0).ToString("0");
        RenderDonateQr(Math.Round(amt, 2));
    }

    private void OnOriginalQrClick(object sender, RoutedEventArgs e) => RenderDonateQr(null);
    private void OnGoToSlipTabClick(object sender, RoutedEventArgs e) => RightTabControl.SelectedIndex = 1;
    private void OnGoToKeyTabClick(object sender, RoutedEventArgs e) => RightTabControl.SelectedIndex = 0;

    private void OnCopyMachineIdClick(object sender, RoutedEventArgs e)
    {
        try
        {
            System.Windows.Clipboard.SetText(_licenseService.MachineId);
            ActivationMessage.Foreground = new SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#38BDF8"));
            ActivationMessage.Text = $"คัดลอก Machine ID ({_licenseService.MachineId}) เรียบร้อยแล้ว";
        }
        catch { }
    }

    private void OnChooseSlipClick(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = "เลือกรูปภาพสลิปโอนเงิน (.jpg / .png / .webp)",
            Filter = "Image Files (*.jpg;*.jpeg;*.png;*.webp)|*.jpg;*.jpeg;*.png;*.webp"
        };
        if (dlg.ShowDialog() != true) return;

        try
        {
            var (previewBmp, base64Jpeg) = ResizeAndEncodeSlipJpeg(dlg.FileName, maxWidthPx: 960, quality: 82);
            _slipFileName = Path.GetFileNameWithoutExtension(dlg.FileName) + ".jpg";
            _slipBase64 = base64Jpeg;
            SlipFileNameBox.Text = $"{Path.GetFileName(dlg.FileName)} (พร้อมส่ง)";
            SlipPreviewImage.Source = previewBmp;
            SlipEmptyHintText.Visibility = Visibility.Collapsed;
            SlipRequestStatusText.Text = string.Empty;
        }
        catch (Exception ex)
        {
            SlipRequestStatusText.Foreground = new SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#EF4444"));
            SlipRequestStatusText.Text = $"ไม่สามารถอ่านรูปภาพสลิปได้: {ex.Message}";
        }
    }

    private static (BitmapSource Preview, string Base64Jpeg) ResizeAndEncodeSlipJpeg(string path, int maxWidthPx, int quality)
    {
        var bytes = File.ReadAllBytes(path);
        using var inStream = new MemoryStream(bytes);
        var decoder = BitmapDecoder.Create(inStream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        BitmapSource frame = decoder.Frames[0];

        if (frame.PixelWidth > maxWidthPx)
        {
            var scale = maxWidthPx / (double)frame.PixelWidth;
            frame = new TransformedBitmap(frame, new ScaleTransform(scale, scale));
        }

        var encoder = new JpegBitmapEncoder { QualityLevel = quality };
        encoder.Frames.Add(BitmapFrame.Create(frame));
        using var outStream = new MemoryStream();
        encoder.Save(outStream);

        frame.Freeze();
        return (frame, Convert.ToBase64String(outStream.ToArray()));
    }

    private async void OnSubmitSlipRequestClick(object sender, RoutedEventArgs e)
    {
        decimal.TryParse(PaidAmountBox.Text?.Trim(), out var paidAmt);
        if (paidAmt < DonationConfig.MinimumDonationThb)
        {
            SlipRequestStatusText.Foreground = new SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#F59E0B"));
            SlipRequestStatusText.Text = $"กรุณาระบุยอดโอนขั้นต่ำ ฿{DonationConfig.MinimumDonationThb:N0} ตามเงื่อนไขปลดล็อก BatchCraft PRO ครับ";
            return;
        }

        var req = new ProKeyRequestSubmission
        {
            SupporterName = SupporterNameBox.Text?.Trim() ?? string.Empty,
            ContactEmailOrLine = SupporterContactBox.Text?.Trim() ?? string.Empty,
            PaidAmountThb = paidAmt,
            MachineId = _licenseService.MachineId,
            AppVersion = FeedbackService.GetCurrentAppVersion(),
            SlipFileName = _slipFileName,
            SlipBase64 = _slipBase64,
            Note = SlipNoteBox.Text?.Trim() ?? string.Empty,
            SubmittedAt = DateTime.Now
        };

        SubmitSlipButton.IsEnabled = false;
        SubmitSlipButton.Content = "กำลังส่งสลิป…";
        try
        {
            var res = await _feedbackService.SubmitProKeyRequestAsync(req);
            SlipRequestStatusText.Foreground = new SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(res.Success ? "#10B981" : "#EF4444"));
            SlipRequestStatusText.Text = res.Message;

            if (res.Success)
            {
                _slipBase64 = string.Empty;
                SlipFileNameBox.Text = "ส่งสลิปเรียบร้อยแล้ว ✅";
            }
        }
        finally
        {
            SubmitSlipButton.IsEnabled = true;
            SubmitSlipButton.Content = "🚀 ส่งสลิป & แจ้งเตือนผู้พัฒนาทันที";
        }
    }

    private void OnActivateClick(object sender, RoutedEventArgs e)
    {
        var key = LicenseKeyBox.Text?.Trim() ?? string.Empty;
        var res = _licenseService.ApplyKey(key);
        if (res.IsPro)
        {
            _onSaveKey(res.RawKey);
            RefreshStatusUi();
        }
        else
        {
            ActivationMessage.Foreground = new SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#EF4444"));
            ActivationMessage.Text = res.Message;
        }
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();
}
