using System.IO;
using System.Net.Http;
using System.Net.Http.Json;
using System.Reflection;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace BatchCraft.App.Services;

public static class FeedbackConfig
{
    public const string DefaultWebhookUrl = "https://script.google.com/macros/s/AKfycbyxEsXot_Ullw0YriSL7TQYT7E8udbh7TSyUOuDiD0_VQnkDe4NfILCwsZtThBrBEkx/exec";
    public const string FallbackGitHubIssuesUrl = "https://github.com/nikonboy2532-stack/BatchCraft-Downloads/issues/new";
}

public sealed class FeedbackSubmission
{
    public string Category { get; set; } = "แนะนำฟีเจอร์ใหม่";
    public string Title { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string ContactInfo { get; set; } = string.Empty;
    public bool IncludeDiagnostics { get; set; } = true;
    public string AppVersion { get; set; } = FeedbackService.GetCurrentAppVersion();
    public string OsVersion { get; set; } = Environment.OSVersion.ToString();
    public string MachineId { get; set; } = string.Empty;
    public string RecentErrorLog { get; set; } = string.Empty;
    public DateTime SubmittedAt { get; set; } = DateTime.Now;
}

public sealed class ProKeyRequestSubmission
{
    public string SupporterName { get; set; } = string.Empty;
    public string ContactEmailOrLine { get; set; } = string.Empty;
    public decimal PaidAmountThb { get; set; } = DonationConfig.MinimumDonationThb;
    public string MachineId { get; set; } = string.Empty;
    public string AppVersion { get; set; } = FeedbackService.GetCurrentAppVersion();
    public string SlipFileName { get; set; } = string.Empty;
    public string SlipBase64 { get; set; } = string.Empty;
    public string Note { get; set; } = string.Empty;
    public DateTime SubmittedAt { get; set; } = DateTime.Now;
}

public sealed class NotificationResult
{
    public bool Success { get; set; }
    public string Message { get; set; } = string.Empty;
}

/// <summary>
/// ส่งรายงานปัญหา / ข้อเสนอแนะ / คำขอรับคีย์ BatchCraft PRO (พร้อมสลิป) ไปยัง Google Apps Script Relay
/// และบันทึก Error Log ล่าสุดบนเครื่องอย่างปลอดภัย
/// </summary>
public sealed class FeedbackService
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private readonly HttpClient _httpClient;
    private readonly string _logFilePath;

    public FeedbackService(HttpClient? httpClient = null, string? logFilePath = null)
    {
        _httpClient = httpClient ?? new HttpClient(new HttpClientHandler { AllowAutoRedirect = true })
        {
            Timeout = TimeSpan.FromSeconds(30)
        };

        if (!string.IsNullOrWhiteSpace(logFilePath))
        {
            _logFilePath = logFilePath;
        }
        else
        {
            var logDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "BatchCraft",
                "logs");
            Directory.CreateDirectory(logDir);
            _logFilePath = Path.Combine(logDir, "error.log");
        }
    }

    public static string GetCurrentAppVersion()
    {
        var v = Assembly.GetExecutingAssembly().GetName().Version;
        return v != null ? $"{v.Major}.{v.Minor}.{Math.Max(0, v.Build)}" : "2.3.0";
    }

    public void AppendErrorLog(string source, Exception ex)
    {
        try
        {
            var dir = Path.GetDirectoryName(_logFilePath);
            if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);

            if (File.Exists(_logFilePath) && new FileInfo(_logFilePath).Length > 256 * 1024)
            {
                var lines = File.ReadAllLines(_logFilePath).TakeLast(120);
                File.WriteAllLines(_logFilePath, lines);
            }

            var entry = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] [{source}] {ex.GetType().Name}: {ex.Message}\n{ex.StackTrace}\n---\n";
            File.AppendAllText(_logFilePath, entry, Encoding.UTF8);
        }
        catch { /* non-fatal logging */ }
    }

    public string GetDiagnosticLogTail(int maxLines = 35)
    {
        try
        {
            if (!File.Exists(_logFilePath))
                return "(ยังไม่มีบันทึก Error ในเครื่อง)";
            var lines = File.ReadAllLines(_logFilePath, Encoding.UTF8);
            return lines.Length == 0
                ? "(ยังไม่มีบันทึก Error ในเครื่อง)"
                : string.Join(Environment.NewLine, lines.TakeLast(Math.Max(5, maxLines)));
        }
        catch (Exception ex)
        {
            return $"(ไม่สามารถอ่าน Log: {ex.Message})";
        }
    }

    public async Task<NotificationResult> SubmitFeedbackAsync(
        FeedbackSubmission submission,
        string? webhookUrlOverride = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(submission.Title) && string.IsNullOrWhiteSpace(submission.Description))
            return new NotificationResult { Success = false, Message = "กรุณากรอกหัวข้อหรือรายละเอียดก่อนส่ง" };

        var targetUrl = !string.IsNullOrWhiteSpace(webhookUrlOverride)
            ? webhookUrlOverride.Trim()
            : FeedbackConfig.DefaultWebhookUrl.Trim();

        if (string.IsNullOrWhiteSpace(targetUrl) || !Uri.TryCreate(targetUrl, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            return new NotificationResult
            {
                Success = false,
                Message = "ยังไม่ได้ตั้งค่า Webhook URL — สามารถกดปุ่ม 'ส่งผ่าน GitHub Issues' หรือ 'คัดลอกข้อความ' ได้ทันที"
            };
        }

        var payload = new
        {
            app = "BatchCraft",
            category = submission.Category,
            title = $"[BatchCraft] {submission.Title.Trim()}",
            description = submission.Description.Trim(),
            contact = submission.ContactInfo.Trim(),
            appVersion = submission.IncludeDiagnostics ? $"BatchCraft v{submission.AppVersion}" : "(ซ่อน)",
            osVersion = submission.IncludeDiagnostics ? submission.OsVersion : "(ซ่อน)",
            machineId = submission.IncludeDiagnostics ? submission.MachineId : "(ซ่อน)",
            errorLog = submission.IncludeDiagnostics ? submission.RecentErrorLog : string.Empty,
            submittedAt = submission.SubmittedAt.ToString("yyyy-MM-dd HH:mm:ss")
        };

        try
        {
            using var res = await _httpClient.PostAsJsonAsync(uri, payload, JsonOpts, ct);
            var body = await res.Content.ReadAsStringAsync(ct);
            return ParseWebhookResponse(
                res,
                body,
                "ส่งรายงานเรียบร้อยแล้ว! ขอบคุณที่ช่วยแจ้งปัญหาและแนะนำเพิ่มเติม ผู้พัฒนาจะได้รับแจ้งเตือนทันทีครับ",
                $"เซิร์ฟเวอร์ตอบกลับ HTTP {(int)res.StatusCode} — แนะนำใช้ปุ่ม 'ส่งผ่าน GitHub Issues' หรือ 'คัดลอกข้อความ' แทนได้ครับ");
        }
        catch (Exception ex)
        {
            return new NotificationResult
            {
                Success = false,
                Message = $"ส่งข้อมูลไม่สำเร็จ ({ex.Message}) — ตรวจสอบอินเทอร์เน็ต หรือใช้ปุ่มคัดลอกข้อความส่งแชทได้เลยครับ"
            };
        }
    }

    public async Task<NotificationResult> SubmitProKeyRequestAsync(
        ProKeyRequestSubmission request,
        string? webhookUrlOverride = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(request.SupporterName))
            return new NotificationResult { Success = false, Message = "กรุณากรอกชื่อผู้สนับสนุน" };
        if (string.IsNullOrWhiteSpace(request.ContactEmailOrLine))
            return new NotificationResult { Success = false, Message = "กรุณากรอกอีเมล หรือ LINE ID เพื่อรับคีย์ BatchCraft PRO" };
        if (string.IsNullOrWhiteSpace(request.SlipBase64))
            return new NotificationResult { Success = false, Message = "กรุณาแนบรูปภาพสลิปโอนเงินก่อนส่งครับ" };

        var targetUrl = !string.IsNullOrWhiteSpace(webhookUrlOverride)
            ? webhookUrlOverride.Trim()
            : FeedbackConfig.DefaultWebhookUrl.Trim();

        if (string.IsNullOrWhiteSpace(targetUrl) || !Uri.TryCreate(targetUrl, UriKind.Absolute, out var uri))
            return new NotificationResult { Success = false, Message = "ยังไม่ได้ตั้งค่าระบบรับแจ้งเตือนผู้พัฒนา" };

        var payload = new
        {
            action = "pro_key_request",
            app = "BatchCraft",
            appPrefix = LicenseVerifier.ExpectedPrefix,
            supporterName = request.SupporterName.Trim(),
            contact = request.ContactEmailOrLine.Trim(),
            amountThb = request.PaidAmountThb,
            machineId = request.MachineId.Trim(),
            appVersion = $"BatchCraft v{request.AppVersion}",
            slipFileName = string.IsNullOrWhiteSpace(request.SlipFileName) ? "slip.jpg" : request.SlipFileName.Trim(),
            slipBase64 = request.SlipBase64,
            note = $"[BatchCraft PRO ฿199] {request.Note?.Trim()}".Trim(),
            submittedAt = request.SubmittedAt.ToString("yyyy-MM-dd HH:mm:ss")
        };

        try
        {
            using var res = await _httpClient.PostAsJsonAsync(uri, payload, JsonOpts, ct);
            var body = await res.Content.ReadAsStringAsync(ct);
            return ParseWebhookResponse(
                res,
                body,
                $"ส่งสลิปและคำขอรับคีย์ BatchCraft PRO สำเร็จ! ผู้พัฒนาได้รับแจ้งเตือนแล้ว และจะจัดส่งคีย์กลับไปยัง {request.ContactEmailOrLine.Trim()} โดยเร็วที่สุดครับ",
                $"ส่งคำขอไม่สำเร็จ (HTTP {(int)res.StatusCode}) กรุณาลองอีกครั้งหรือส่งสลิปทางแชทผู้พัฒนา");
        }
        catch (Exception ex)
        {
            return new NotificationResult
            {
                Success = false,
                Message = $"เกิดข้อผิดพลาดระหว่างส่งสลิป: {ex.Message}"
            };
        }
    }

    private static NotificationResult ParseWebhookResponse(
        HttpResponseMessage response,
        string body,
        string defaultSuccessMessage,
        string httpErrorMessage)
    {
        if (!response.IsSuccessStatusCode)
            return new NotificationResult { Success = false, Message = httpErrorMessage };

        try
        {
            using var doc = JsonDocument.Parse(body);
            bool? jsonSuccess = null;
            if (doc.RootElement.TryGetProperty("success", out var successEl) &&
                (successEl.ValueKind == JsonValueKind.True || successEl.ValueKind == JsonValueKind.False))
            {
                jsonSuccess = successEl.GetBoolean();
            }

            string? jsonMessage = null;
            if (doc.RootElement.TryGetProperty("message", out var msgEl) &&
                !string.IsNullOrWhiteSpace(msgEl.GetString()))
            {
                jsonMessage = msgEl.GetString()!;
            }

            if (jsonSuccess == false)
                return new NotificationResult { Success = false, Message = jsonMessage ?? httpErrorMessage };

            return new NotificationResult { Success = true, Message = jsonMessage ?? defaultSuccessMessage };
        }
        catch
        {
            return new NotificationResult { Success = true, Message = defaultSuccessMessage };
        }
    }

    public string BuildGitHubIssueUrl(FeedbackSubmission submission)
    {
        var prefix = submission.Category.Contains("บัค") || submission.Category.Contains("Bug", StringComparison.OrdinalIgnoreCase)
            ? "[Bug]"
            : "[Feedback]";
        var title = Uri.EscapeDataString($"{prefix} {submission.Title}".Trim());
        var body = Uri.EscapeDataString(BuildPlainTextSummary(submission));
        return $"{FeedbackConfig.FallbackGitHubIssuesUrl}?title={title}&body={body}";
    }

    public string BuildPlainTextSummary(FeedbackSubmission submission)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"ประเภท: {submission.Category}");
        sb.AppendLine($"หัวข้อ: {submission.Title}");
        sb.AppendLine($"รายละเอียด:\n{submission.Description}");
        if (!string.IsNullOrWhiteSpace(submission.ContactInfo))
            sb.AppendLine($"\nช่องทางติดต่อกลับ: {submission.ContactInfo}");
        if (submission.IncludeDiagnostics)
        {
            sb.AppendLine("\n--- ข้อมูลระบบ (Diagnostics) ---");
            sb.AppendLine($"เวอร์ชัน: BatchCraft v{submission.AppVersion}");
            sb.AppendLine($"ระบบปฏิบัติการ: {submission.OsVersion}");
            if (!string.IsNullOrWhiteSpace(submission.MachineId))
                sb.AppendLine($"Machine ID: {submission.MachineId}");
            if (!string.IsNullOrWhiteSpace(submission.RecentErrorLog))
                sb.AppendLine($"\nError Log ล่าสุด:\n{submission.RecentErrorLog}");
        }
        return sb.ToString().TrimEnd();
    }
}
