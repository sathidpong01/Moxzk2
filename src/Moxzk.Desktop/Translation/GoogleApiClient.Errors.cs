using System.Globalization;
using System.Text.Json;

namespace Moxzk.Desktop.Translation;

public sealed partial class GoogleApiClient
{
    private static async Task<TranslationException> HttpFailureAsync(HttpResponseMessage response, CancellationToken token)
    {
        var status = (int)response.StatusCode;
        var retry = response.Headers.RetryAfter;
        var delay = retry?.Delta ?? (retry?.Date - DateTimeOffset.UtcNow);
        string reason;
        try
        {
            using var json = await ReadJsonAsync(response.Content, 65536, token).ConfigureAwait(false);
            var root = json.RootElement;
            reason = DescribeErrors(root, status, ref delay);
        }
        catch (Exception ex) when (ex is JsonException or IOException or HttpRequestException or TranslationException)
        {
            reason = Fallback(status);
        }
        token.ThrowIfCancellationRequested();
        var message = $"Google API HTTP {status} · {reason}{RetryHint(delay)}";
        return status == 503 ? new GoogleUnavailableException(message) : new TranslationException(message);
    }

    private static string RetryHint(TimeSpan? delay) => delay is { TotalSeconds: > 0 } time
        ? $" · Google แนะนำให้รอ {Math.Ceiling(time.TotalSeconds)} วินาที" : "";

    private static IEnumerable<JsonElement> Items(JsonElement obj, string name)
    {
        if (obj.ValueKind != JsonValueKind.Object || !obj.TryGetProperty(name, out var values)) yield break;
        if (values.ValueKind == JsonValueKind.Object) yield return values;
        if (values.ValueKind == JsonValueKind.Array)
            foreach (var value in values.EnumerateArray())
                if (value.ValueKind == JsonValueKind.Object) yield return value;
    }

    private static string DescribeErrors(JsonElement root, int status, ref TimeSpan? delay)
    {
        var causes = new List<string>();
        foreach (var error in Items(root, "error").Concat(Items(root, "errors")).DefaultIfEmpty(root).Take(8))
        {
            var details = Items(error, "details").Take(16).ToArray();
            var reason = details.Select(d => StringProperty(d, "reason")).FirstOrDefault(s => s != null)
                ?? StringProperty(error, "reason") ?? StringProperty(error, "code");
            var code = reason?[(reason.LastIndexOf('/') + 1)..].ToUpperInvariant().Replace('-', '_');
            var rpc = StringProperty(error, "status");
            var message = StringProperty(error, "message") ?? "";
            var quota = string.Join(" ", details.SelectMany(d => Items(d, "violations")).Select(v => StringProperty(v, "quotaId")));
            var fields = string.Join(" ", details.SelectMany(d => Items(d, "fieldViolations")).Select(v => StringProperty(v, "field")));
            foreach (var detail in details)
                if (StringProperty(detail, "retryDelay") is { } value && value.EndsWith('s') &&
                    double.TryParse(value.AsSpan(0, value.Length - 1), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var seconds)
                    && seconds is > 0 and <= 86400) delay ??= TimeSpan.FromSeconds(seconds);

            // Only return local labels. Provider messages, field paths and URIs can echo private input.
            bool Has(string text) => message.Contains(text, StringComparison.OrdinalIgnoreCase);
            bool Field(string text) => fields.Contains(text, StringComparison.OrdinalIgnoreCase) || Has(text);
            var cause = code switch
            {
                "API_KEY_INVALID" => "API_KEY_INVALID · API key ไม่ถูกต้อง · ตรวจคีย์ในโปรไฟล์",
                "API_KEY_EXPIRED" => "API key หมดอายุ · เปลี่ยนคีย์ในโปรไฟล์",
                "API_KEY_SERVICE_BLOCKED" => "ข้อจำกัด API key ไม่อนุญาตบริการนี้ · ตรวจ API restrictions",
                "API_KEY_IP_ADDRESS_BLOCKED" => "IP นี้ไม่ได้รับอนุญาต · ตรวจข้อจำกัด IP ของคีย์",
                "API_KEY_HTTP_REFERRER_BLOCKED" or "API_KEY_ANDROID_APP_BLOCKED" or "API_KEY_IOS_APP_BLOCKED" =>
                    "คีย์จำกัดแอปที่ใช้ได้ · ตรวจ Application restrictions สำหรับแอปเดสก์ท็อป",
                "SERVICE_DISABLED" => "SERVICE_DISABLED · เปิด Generative Language API ในโปรเจกต์ของคีย์",
                "BILLING_DISABLED" => "BILLING_DISABLED · ตรวจการเปิดใช้งาน Billing ของโปรเจกต์",
                "CONSUMER_INVALID" => "โปรเจกต์ของคีย์ไม่ถูกต้อง · ตรวจโปรเจกต์ใน AI Studio",
                "MAX_TOKENS" or "MAX_OUTPUT_TOKENS" => "ผลลัพธ์ถึงขีดจำกัดโทเคน · ลดขนาดงานต่อครั้ง",
                "SAFETY" or "CONTENT_FILTER" or "CONTENT_BLOCKED" => "Google บล็อกเนื้อหา · ตรวจงานหน้านี้ด้วยตนเอง",
                "RECITATION" => "Google ระงับผลเพราะข้อความซ้ำกับแหล่งข้อมูล · ตรวจด้วยตนเอง",
                _ when Has("reported as leaked") => "Google ระงับคีย์ที่รั่วไหล · เปลี่ยนคีย์ใน AI Studio",
                _ when Has("API key expired") => "API key หมดอายุ · เปลี่ยนคีย์ในโปรไฟล์",
                _ when Has("API key not valid") => "API key ไม่ถูกต้อง · ตรวจคีย์ในโปรไฟล์",
                _ when Has("user location is not supported") => "บริการไม่รองรับตำแหน่งที่ใช้งาน · ตรวจภูมิภาคที่รองรับ",
                _ when Has("billing") && status is 400 or 402 or 403 => "ตรวจเงื่อนไข Billing และแผนบริการใน AI Studio",
                _ when Has("limit: 0") && status == 429 => "โควตาที่ Google ระบุเป็น 0 · ตรวจโมเดลและแผนใน AI Studio",
                _ when quota.Contains("PerDay", StringComparison.OrdinalIgnoreCase) || Has("per day") => "ถึงโควตารายวัน · ตรวจรอบรีเซ็ตใน AI Studio",
                _ when quota.Contains("TokensPerMinute", StringComparison.OrdinalIgnoreCase) || Has("tokens per minute") => "เกินจำนวนโทเคนต่อนาที · ลดขนาดงานหรือเว้นช่วง",
                _ when quota.Contains("PerMinute", StringComparison.OrdinalIgnoreCase) || Has("requests per minute") || code == "RATE_LIMIT_EXCEEDED" => "ส่งคำขอถี่เกินไป · เว้นช่วงก่อนลองใหม่",
                "RESOURCE_EXHAUSTED" or "QUOTA_EXCEEDED" => Fallback(429),
                "PERMISSION_DENIED" => Fallback(403),
                "UNAUTHENTICATED" => Fallback(401),
                "UNAVAILABLE" => Fallback(503),
                "DEADLINE_EXCEEDED" => Fallback(504),
                _ when Has("blocked due to safety") || Has("safety filter") => "Google กรองเนื้อหา · ตรวจงานหน้านี้ด้วยตนเอง",
                _ when Has("token count") && Has("exceed") => "จำนวนโทเคนเกินกำหนด · ลดขนาดงานต่อครั้ง",
                _ when Field("thinking_level") || Field("thinkingLevel") => "ตรวจค่า Thinking ของโมเดล · ลองใช้ Default",
                _ when Field("response_format") || Field("response_schema") || Has("JSON schema") => "Google ไม่รับรูปแบบผลลัพธ์ JSON · ตรวจว่าโมเดลรองรับ schema นี้",
                _ when Has("invalid image") || Has("unable to process input image") => "Google อ่านภาพที่ส่งไม่ได้ · ตรวจภาพและกรอบต้นฉบับ",
                _ when Has("not supported") && Has("image") => "ตรวจว่าโมเดลรองรับภาพและรูปแบบภาพที่ส่ง",
                _ when Field("model") && status is 400 or 404 => "ไม่พบโมเดลหรือไม่รองรับคำขอนี้ · โหลดรายชื่อโมเดลใหม่",
                _ when status == 0 && StringProperty(root, "status") == "incomplete" => "ผลไม่ครบ (incomplete) · ลองลดขนาดงาน",
                _ => Fallback(status)
            };
            var label = rpc is "INVALID_ARGUMENT" or "FAILED_PRECONDITION" or "RESOURCE_EXHAUSTED" or "UNAUTHENTICATED"
                or "PERMISSION_DENIED" or "NOT_FOUND" or "UNAVAILABLE" or "INTERNAL" or "DEADLINE_EXCEEDED" ? rpc + " · " : "";
            causes.Add(label + cause);
        }
        return string.Join(" · ", causes.Distinct().Take(3));
    }

    private static string Fallback(int status) => status switch
    {
        400 => "คำขอไม่ผ่านการตรวจสอบ · ตรวจโมเดลและค่าที่ตั้งไว้",
        401 => "ยืนยันตัวตนไม่ได้ · ตรวจ API key ในโปรไฟล์",
        402 => "ต้องชำระค่าบริการ · ตรวจ Billing ใน AI Studio",
        403 => "ไม่มีสิทธิ์ใช้งาน · ตรวจสิทธิ์โปรเจกต์ โมเดล และข้อจำกัดของคีย์",
        404 => "ไม่พบโมเดลหรือบริการ · โหลดรายชื่อโมเดลใหม่",
        408 or 504 => "คำขอหมดเวลาที่เซิร์ฟเวอร์ · ลองส่งงานขนาดเล็กลง",
        413 => "ข้อมูลที่ส่งใหญ่เกินไป · ลดขนาดภาพหรือจำนวนกรอบ",
        429 => "เกินโควตาหรืออัตราที่กำหนด · ตรวจ Usage ใน AI Studio",
        500 => "เกิดข้อผิดพลาดภายใน Google · ลองใหม่ภายหลัง",
        502 => "เกตเวย์ได้รับคำตอบไม่ถูกต้อง · ลองใหม่ภายหลัง",
        503 => "บริการไม่พร้อมใช้งาน · ลองใหม่ภายหลัง",
        >= 300 and < 400 => "บริการส่งต่อไปที่อยู่อื่น · ตรวจเครือข่ายและพร็อกซี",
        _ => "คำขอไม่สำเร็จ · ไม่พบรายละเอียดสาเหตุที่ระบุได้"
    };
}
