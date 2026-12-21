using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using BatchCraft.App.Services;

namespace BatchCraft.App.Views;

public partial class FeedbackWindow : Window
{
    private readonly FeedbackService _feedbackService;
    private readonly LicenseStateService _licenseService;

    public FeedbackWindow(FeedbackService feedbackService, LicenseStateService licenseService, AppTheme activeTheme)
    {
        InitializeComponent();
        WindowChromeHelper.AttachAndApply(this, activeTheme);
        _feedbackService = feedbackService;
        _licenseService = licenseService;

        var ver = FeedbackService.GetCurrentAppVersion();
        var tail = _feedbackService.GetDiagnosticLogTail(25);
        DiagnosticPreviewBox.Text = $"Version: BatchCraft v{ver} | OS: {Environment.OSVersion}\nMachine ID: {_licenseService.MachineId}\n{tail}";
    }

    private FeedbackSubmission BuildSubmission()
    {
        var category = (CategoryCombo.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "แนะนำฟีเจอร์ใหม่";
        return new FeedbackSubmission
        {
            Category = category,
            Title = TitleBox.Text?.Trim() ?? string.Empty,
            Description = DescriptionBox.Text?.Trim() ?? string.Empty,
            ContactInfo = ContactBox.Text?.Trim() ?? string.Empty,
            IncludeDiagnostics = IncludeDiagnosticsCheck.IsChecked == true,
            AppVersion = FeedbackService.GetCurrentAppVersion(),
            OsVersion = Environment.OSVersion.ToString(),
            MachineId = _licenseService.MachineId,
            RecentErrorLog = _feedbackService.GetDiagnosticLogTail(35),
            SubmittedAt = DateTime.Now
        };
    }

    private async void OnSendClick(object sender, RoutedEventArgs e)
    {
        var sub = BuildSubmission();
        if (string.IsNullOrWhiteSpace(sub.Title) || string.IsNullOrWhiteSpace(sub.Description))
        {
            StatusText.Foreground = new SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#EF4444"));
            StatusText.Text = "กรุณากรอกหัวข้อและรายละเอียดก่อนกดส่งครับ";
            return;
        }

        SendButton.IsEnabled = false;
        SendButton.Content = "กำลังส่ง…";
        try
        {
            var res = await _feedbackService.SubmitFeedbackAsync(sub);
            StatusText.Foreground = new SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(res.Success ? "#10B981" : "#F59E0B"));
            StatusText.Text = res.Message;

            if (res.Success)
            {
                TitleBox.Text = string.Empty;
                DescriptionBox.Text = string.Empty;
            }
        }
        finally
        {
            SendButton.IsEnabled = true;
            SendButton.Content = "ส่งเรื่องถึงผู้พัฒนาทันที";
        }
    }

    private void OnOpenGitHubIssueClick(object sender, RoutedEventArgs e)
    {
        var url = _feedbackService.BuildGitHubIssueUrl(BuildSubmission());
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            StatusText.Foreground = new SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#EF4444"));
            StatusText.Text = $"เปิดเบราว์เซอร์ไม่สำเร็จ: {ex.Message}";
        }
    }

    private void OnCopySummaryClick(object sender, RoutedEventArgs e)
    {
        try
        {
            System.Windows.Clipboard.SetText(_feedbackService.BuildPlainTextSummary(BuildSubmission()));
            StatusText.Foreground = new SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#38BDF8"));
            StatusText.Text = "คัดลอกข้อความรายงานแล้ว — นำไปวางส่งในแชทให้ผู้พัฒนาได้เลยครับ";
        }
        catch { }
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();
}
