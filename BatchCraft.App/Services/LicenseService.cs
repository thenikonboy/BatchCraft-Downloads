using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Win32;

namespace BatchCraft.App.Services;

public static class DonationConfig
{
    public const string PromptPayId = "004999000083286";
    public const string AccountHolderName = "นาย นิกร อ่อนจันทร์";
    public const string AccountBankLabel = "ธ.กสิกรไทย (K+) xxx-x-x0227-x";
    public const decimal MinimumDonationThb = 199m;
    public const decimal SuggestedDonationThb = 199m;
    public const string ContactChannelTh = "สนับสนุนครั้งเดียว ฿199 แล้วแนบสลิป + Machine ID ในหน้านี้ เพื่อรับคีย์ปลดล็อก BatchCraft PRO (BCPRO-...) ตลอดชีพ";
    public const string ContactChannelEn = "One-time ฿199 support — attach your transfer slip + Machine ID here to receive your lifetime BatchCraft PRO key (BCPRO-...)";
}

public enum ProFeature
{
    CompressPdf,
    PageNumbers,
    OrganizeDeletePages,
    ProtectUnlockPdf,
    MetadataAndGrayscale,
    ImageWatermark,
    TiledAndStampWatermark,
    BatchUnlimited,
    HighDpiAndWebp,
    PremiumThemes,
    SignAndRedact,
    WorkflowRecipes,
    PageLayoutAndCrop,
    OfflineOcr
}

public sealed class LicensePayload
{
    [JsonPropertyName("v")] public int Version { get; set; }
    [JsonPropertyName("id")] public string Serial { get; set; } = "";
    [JsonPropertyName("app")] public string AppName { get; set; } = "";
    [JsonPropertyName("tier")] public string Tier { get; set; } = "PRO";
    [JsonPropertyName("name")] public string CustomerName { get; set; } = "";
    [JsonPropertyName("mid")] public string MachineId { get; set; } = "*";
    [JsonPropertyName("iat")] public string IssuedAt { get; set; } = "";
    [JsonPropertyName("exp")] public string? ExpiresAt { get; set; }
}

public sealed class LicenseStatus
{
    public bool IsPro { get; set; }
    public string SupporterName { get; set; } = string.Empty;
    public string Tier { get; set; } = "Free";
    public string Serial { get; set; } = string.Empty;
    public string MachineIdBound { get; set; } = "*";
    public DateTime? ExpiresAt { get; set; }
    public string RawKey { get; set; } = string.Empty;
    public string Message { get; set; } = "กำลังใช้งานเวอร์ชันฟรี (Free Edition)";
    public LicensePayload? Payload { get; set; }
}

/// <summary>
/// ตรวจสอบคีย์ปลดล็อก BatchCraft PRO (BCPRO-...) แบบออฟไลน์ 100%
/// เชื่อมต่อรูปแบบ ECDSA P-256 + SHA-256 ตรงกับ Multi-App License Vault (D:\LicenseVault)
/// Key Fingerprint: F661:08C5:0C2A:DC02
/// </summary>
public static class LicenseVerifier
{
    public const string ExpectedPrefix = "BCPRO";

    // ECDSA P-256 Public Key (SPKI PEM) — ตรงกับแอป BatchCraft (BCPRO) ใน LicenseVault
    public const string OfficialPublicKeyPem = """
        -----BEGIN PUBLIC KEY-----
        MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEfzd2rTP93Kwfai4EOBaRAsMyUpVq
        vPivVkroKJuREay5LpItg856m0j4zIeVeqfKYDibiMvU+hxn4irZll1Dyw==
        -----END PUBLIC KEY-----
        """;

    public static LicenseStatus Verify(
        string? licenseKey,
        string? currentMachineId = null,
        string? customPublicKeyPem = null)
    {
        if (string.IsNullOrWhiteSpace(licenseKey))
        {
            return new LicenseStatus
            {
                IsPro = false,
                Tier = "Free",
                Message = "กำลังใช้งานเวอร์ชันฟรี (Free Edition)"
            };
        }

        var clean = licenseKey.Trim().Replace(" ", "").Replace("\r", "").Replace("\n", "");
        var dashIndex = clean.IndexOf('-');
        if (dashIndex <= 0)
        {
            return new LicenseStatus
            {
                IsPro = false,
                Tier = "Free",
                Message = "รูปแบบคีย์ไม่ถูกต้อง (ต้องขึ้นต้นด้วย BCPRO-)"
            };
        }

        var prefix = clean[..dashIndex];
        if (!prefix.Equals(ExpectedPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return new LicenseStatus
            {
                IsPro = false,
                Tier = "Free",
                Message = $"คีย์นี้ไม่ใช่ของโปรแกรม BatchCraft (ต้องขึ้นต้นด้วย {ExpectedPrefix}-)"
            };
        }

        var parts = clean[(dashIndex + 1)..].Split('.');
        if (parts.Length != 2 || string.IsNullOrWhiteSpace(parts[0]) || string.IsNullOrWhiteSpace(parts[1]))
        {
            return new LicenseStatus
            {
                IsPro = false,
                Tier = "Free",
                Message = "โครงสร้างคีย์ไม่ครบถ้วน กรุณาตรวจสอบว่าคัดลอกมาครบทุกตัวอักษร"
            };
        }

        try
        {
            var payloadB64 = parts[0];
            var sigBytes = FromBase64Url(parts[1]);
            var payloadAsciiBytes = Encoding.UTF8.GetBytes(payloadB64);

            var pem = string.IsNullOrWhiteSpace(customPublicKeyPem) ? OfficialPublicKeyPem : customPublicKeyPem;
            using var ecdsa = ECDsa.Create();
            ecdsa.ImportFromPem(pem);

            if (!ecdsa.VerifyData(payloadAsciiBytes, sigBytes, HashAlgorithmName.SHA256))
            {
                return new LicenseStatus
                {
                    IsPro = false,
                    Tier = "Free",
                    Message = "ลายเซ็นดิจิทัลไม่ถูกต้อง คีย์อาจถูกดัดแปลงหรือเป็นของโปรแกรมอื่น"
                };
            }

            var json = Encoding.UTF8.GetString(FromBase64Url(payloadB64));
            var payload = JsonSerializer.Deserialize<LicensePayload>(json);
            if (payload is null)
            {
                return new LicenseStatus
                {
                    IsPro = false,
                    Tier = "Free",
                    Message = "ไม่สามารถอ่านข้อมูลในคีย์ได้"
                };
            }

            DateTime? expiresAt = null;
            if (!string.IsNullOrWhiteSpace(payload.ExpiresAt) &&
                DateTime.TryParseExact(payload.ExpiresAt, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var expDate))
            {
                expiresAt = expDate;
                if (DateTime.UtcNow > expDate.AddDays(1))
                {
                    return new LicenseStatus
                    {
                        IsPro = false,
                        SupporterName = payload.CustomerName,
                        Serial = payload.Serial,
                        ExpiresAt = expiresAt,
                        Payload = payload,
                        Message = $"คีย์หมดอายุแล้วเมื่อ {payload.ExpiresAt}"
                    };
                }
            }

            var boundMid = string.IsNullOrWhiteSpace(payload.MachineId) ? "*" : payload.MachineId.Trim();
            if (!string.Equals(boundMid, "*", StringComparison.Ordinal))
            {
                var localMid = string.IsNullOrWhiteSpace(currentMachineId) ? GetMachineId() : currentMachineId.Trim();
                if (!string.Equals(boundMid, localMid, StringComparison.OrdinalIgnoreCase))
                {
                    return new LicenseStatus
                    {
                        IsPro = false,
                        SupporterName = payload.CustomerName,
                        Serial = payload.Serial,
                        MachineIdBound = boundMid,
                        Payload = payload,
                        Message = $"คีย์นี้ผูกกับเครื่อง {boundMid} (เครื่องนี้คือ {localMid}) หากย้ายเครื่องกรุณาติดต่อผู้พัฒนา"
                    };
                }
            }

            var displayName = string.IsNullOrWhiteSpace(payload.CustomerName) ? "Supporter" : payload.CustomerName;
            var tier = string.IsNullOrWhiteSpace(payload.Tier) ? "PRO" : payload.Tier.ToUpperInvariant();
            return new LicenseStatus
            {
                IsPro = true,
                SupporterName = displayName,
                Tier = tier,
                Serial = payload.Serial,
                MachineIdBound = boundMid,
                ExpiresAt = expiresAt,
                RawKey = clean,
                Payload = payload,
                Message = $"ปลดล็อก BatchCraft {tier} สำเร็จ — ขอบคุณคุณ {displayName} ที่สนับสนุนผู้พัฒนา!"
            };
        }
        catch (Exception ex)
        {
            return new LicenseStatus
            {
                IsPro = false,
                Tier = "Free",
                Message = $"ตรวจสอบคีย์ไม่สำเร็จ: {ex.Message}"
            };
        }
    }

    /// <summary>
    /// สร้าง Machine ID ประจำเครื่อง Windows (16 ตัวอักษร อ่านง่าย ตรงตาม LicenseVault template)
    /// </summary>
    public static string GetMachineId()
    {
        var raw = Environment.MachineName + "|" + Environment.UserDomainName;
        try
        {
            if (OperatingSystem.IsWindows())
            {
                using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Cryptography");
                var guid = key?.GetValue("MachineGuid")?.ToString();
                if (!string.IsNullOrWhiteSpace(guid))
                    raw = guid;
            }
        }
        catch { /* fallback */ }

        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"{ExpectedPrefix}:{raw}"));
        var hex = Convert.ToHexString(hash)[..16];
        return $"{hex[..4]}-{hex[4..8]}-{hex[8..12]}-{hex[12..16]}";
    }

    internal static byte[] FromBase64Url(string input)
    {
        var s = input.Replace('-', '+').Replace('_', '/');
        s = (s.Length % 4) switch
        {
            2 => s + "==",
            3 => s + "=",
            _ => s
        };
        return Convert.FromBase64String(s);
    }
}

public sealed class LicenseStateService
{
    public const int FreeMaxMergeFiles = 3;
    public const int FreeMaxBatchFiles = 1;

    public LicenseStatus Current { get; private set; } = new();
    public string MachineId { get; } = LicenseVerifier.GetMachineId();
    public bool IsPro => Current.IsPro;
    public event Action<LicenseStatus>? LicenseChanged;

    public LicenseStatus ApplyKey(string? rawKey)
    {
        Current = LicenseVerifier.Verify(rawKey, MachineId);
        LicenseChanged?.Invoke(Current);
        return Current;
    }

    public bool IsFeatureUnlocked(ProFeature feature) => Current.IsPro;

    public static bool IsFreeTheme(string? themeId)
    {
        var resolved = ThemeService.Resolve(themeId).Id;
        return resolved is ThemeService.DefaultThemeId or ThemeService.DefaultLightThemeId;
    }

    public static string GetFeatureTitle(ProFeature feature, bool isThai) => feature switch
    {
        ProFeature.CompressPdf => isThai ? "บีบอัดขนาดไฟล์ PDF (Compress PDF)" : "Compress PDF",
        ProFeature.PageNumbers => isThai ? "ใส่เลขหน้าเอกสารอัตโนมัติ (Page Numbers)" : "Add Page Numbers",
        ProFeature.OrganizeDeletePages => isThai ? "จัดเรียงและลบหน้า PDF แบบภาพตัวอย่าง" : "Visual Page Organizer & Delete Pages",
        ProFeature.ProtectUnlockPdf => isThai ? "ล็อก / ปลดล็อกรหัสผ่าน PDF" : "Protect / Unlock PDF",
        ProFeature.MetadataAndGrayscale => isThai ? "จัดการ Metadata & แปลง PDF ขาวดำ" : "PDF Metadata Cleaner & Grayscale",
        ProFeature.ImageWatermark => isThai ? "ลายน้ำรูปภาพ / โลโก้ / ลายเซ็น PNG" : "Image / Logo Watermark",
        ProFeature.TiledAndStampWatermark => isThai ? "ลายน้ำปูเต็มแผ่น & ตรายางสำเร็จรูปพร้อมวันที่" : "Tiled Grid Watermark & Official Rubber Stamps",
        ProFeature.BatchUnlimited => isThai ? "โหมดทำทีละหลายไฟล์ไม่จำกัด (Batch Pro)" : "Unlimited Batch Mode & Folder Drop",
        ProFeature.HighDpiAndWebp => isThai ? "ความละเอียดสูง 300–600 DPI, ปรับคุณภาพ JPG & WebP" : "High DPI (300–600), JPG Quality & WebP",
        ProFeature.PremiumThemes => isThai ? "ธีมพรีเมียมครบ 8 สไตล์" : "All 8 Premium Themes",
        ProFeature.SignAndRedact => isThai ? "วาดลายเซ็นอิเล็กทรอนิกส์ & คาดดำปิดข้อมูลลับถาวร (True Redaction)" : "Interactive E-Signature & True PDF Redaction",
        ProFeature.WorkflowRecipes => isThai ? "สูตรลัดคลิกเดียวจบ (One-Click Workflow Recipes)" : "One-Click Workflow Recipes",
        ProFeature.PageLayoutAndCrop => isThai ? "ปรับทุกหน้าเป็น A4 / ตัดขอบสแกน / จัดหน้า 2-in-1 & 4-in-1" : "Normalize A4, Auto-Crop & N-up Layout",
        ProFeature.OfflineOcr => isThai ? "ดึงข้อความจาก PDF สแกนแบบออฟไลน์ (Offline Thai/English OCR)" : "Offline Thai/English OCR Text Extractor",
        _ => "BatchCraft PRO"
    };
}
