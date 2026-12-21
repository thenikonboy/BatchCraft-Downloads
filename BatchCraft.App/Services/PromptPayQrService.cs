using System.Globalization;
using System.Text;
using QRCoder;

namespace BatchCraft.App.Services;

/// <summary>
/// สร้างสตริงและรูปภาพ PNG ของ QR Code PromptPay มาตรฐาน EMVCo (Thai QR Payment) พร้อม CRC-16/CCITT-FALSE
/// </summary>
public static class PromptPayQrService
{
    public static string BuildPayload(string promptPayId, decimal? amountThb = null)
    {
        var formattedTarget = FormatTarget(promptPayId, out var subTagId);
        if (string.IsNullOrEmpty(formattedTarget))
            throw new ArgumentException("รหัส PromptPay ต้องเป็นเบอร์โทร 10 หลัก เลขบัตร/ผู้เสียภาษี 13 หลัก หรือ E-Wallet 15 หลัก", nameof(promptPayId));

        var merchantInfo =
            Tlv("00", "A000000677010111") +
            Tlv(subTagId, formattedTarget);

        var sb = new StringBuilder();
        sb.Append(Tlv("00", "01"));
        sb.Append(Tlv("01", amountThb is > 0m ? "12" : "11"));
        sb.Append(Tlv("29", merchantInfo));
        sb.Append(Tlv("53", "764"));
        if (amountThb is > 0m)
        {
            var amtStr = amountThb.Value.ToString("0.00", CultureInfo.InvariantCulture);
            sb.Append(Tlv("54", amtStr));
        }
        sb.Append(Tlv("58", "TH"));
        sb.Append(Tlv("62", Tlv("07", "BatchCraft")));

        var payloadWithoutCrc = sb + "6304";
        var crc = ComputeCrc16CcittFalse(payloadWithoutCrc);
        return payloadWithoutCrc + crc;
    }

    public static byte[]? GenerateQrPngBytes(string promptPayId, decimal? amountThb = null, int pixelsPerModule = 12)
    {
        if (string.IsNullOrWhiteSpace(promptPayId)) return null;
        try
        {
            var payload = BuildPayload(promptPayId, amountThb);
            using var generator = new QRCodeGenerator();
            using var qrData = generator.CreateQrCode(payload, QRCodeGenerator.ECCLevel.M);
            var pngQr = new PngByteQRCode(qrData);
            return pngQr.GetGraphic(Math.Clamp(pixelsPerModule, 4, 20));
        }
        catch
        {
            return null;
        }
    }

    public static string FormatTarget(string rawId, out string subTagId)
    {
        var digits = new string((rawId ?? string.Empty).Where(char.IsDigit).ToArray());

        if (digits.Length == 10 && digits.StartsWith('0'))
        {
            subTagId = "01";
            return "0066" + digits[1..];
        }
        if (digits.Length == 12 && digits.StartsWith("66"))
        {
            subTagId = "01";
            return "00" + digits;
        }
        if (digits.Length == 13)
        {
            subTagId = "02";
            return digits;
        }
        if (digits.Length == 15)
        {
            subTagId = "03";
            return digits;
        }

        subTagId = string.Empty;
        return string.Empty;
    }

    public static string ComputeCrc16CcittFalse(string data)
    {
        ushort crc = 0xFFFF;
        foreach (var b in Encoding.ASCII.GetBytes(data))
        {
            crc ^= (ushort)(b << 8);
            for (var i = 0; i < 8; i++)
            {
                crc = (crc & 0x8000) != 0
                    ? (ushort)((crc << 1) ^ 0x1021)
                    : (ushort)(crc << 1);
            }
        }
        return crc.ToString("X4", CultureInfo.InvariantCulture);
    }

    private static string Tlv(string tag, string value) => $"{tag}{value.Length:00}{value}";
}
