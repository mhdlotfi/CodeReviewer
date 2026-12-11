using System.Net.Sockets;

namespace CodeReviewer.Web.Services;

public static class SourceControlErrors
{
    public static string Describe(Exception error) => error switch
    {
        SourceControlHttpException http => http.StatusCode switch
        {
            401 => "احراز هویت سورس کنترل رد شد (HTTP 401)؛ اعتبار توکن را بررسی کنید.",
            403 => "دسترسی به سورس کنترل رد شد (HTTP 403)؛ مجوز حساب و مخزن را بررسی کنید.",
            404 => "منبع در سورس کنترل پیدا نشد یا برای حساب قابل مشاهده نیست (HTTP 404).",
            429 => "سقف درخواست‌های سورس کنترل پر شده است (HTTP 429).",
            >=500 => $"سرویس سورس کنترل خطای داخلی داد (HTTP {http.StatusCode}). لاگ سرور را بررسی کنید.{(http.RequestId is null?"":$" شناسهٔ درخواست: {http.RequestId}")}",
            _ => $"سور‌س کنترل پاسخ HTTP {http.StatusCode} داد."
        },
        HttpRequestException http => http.HttpRequestError switch
        {
            HttpRequestError.SecureConnectionError => "اتصال TLS به سورس کنترل برقرار نشد؛ سرویس یا پراکسی ممکن است ارتباط را قطع کرده باشد. تنظیمات پراکسی و گواهی را بررسی کنید. (SecureConnectionError)",
            HttpRequestError.NameResolutionError => "نام میزبان سورس کنترل پیدا نشد؛ نشانی و DNS را بررسی کنید. (NameResolutionError)",
            HttpRequestError.ProxyTunnelError => "پراکسی نتوانست تونل اتصال به سورس کنترل را برقرار کند. تنظیم SourceControlConnections:UseProxy را بررسی کنید. (ProxyTunnelError)",
            _ => $"ارتباط شبکه با سورس کنترل برقرار نشد یا قطع شد. نشانی، پورت، شبکه و پراکسی را بررسی کنید. ({http.HttpRequestError}{SocketCode(http)})"
        },
        OperationCanceledException => "مهلت اتصال به سورس کنترل تمام شد یا عملیات لغو شد.",
        InvalidOperationException invalid => invalid.Message,
        _ => $"عملیات سورس کنترل ناموفق بود. ({error.GetType().Name})"
    };

    private static string SocketCode(Exception error)
    {
        for (Exception? current=error; current is not null; current=current.InnerException)
            if (current is SocketException socket) return $" / {socket.SocketErrorCode}";
        return "";
    }
}

public sealed class SourceControlHttpException(int statusCode,string? requestId):InvalidOperationException($"سرویس پاسخ HTTP {statusCode} داد.")
{
    public int StatusCode {get;}=statusCode;
    public string? RequestId {get;}=SafeRequestId(requestId);
    public static string? SafeRequestId(string? value)=>value is {Length:>0 and <=100} && value.All(c=>char.IsAsciiLetterOrDigit(c) || c is '-' or '_')?value:null;
    public static string? ReadRequestId(HttpResponseMessage response)=>response.Headers.TryGetValues("X-Request-Id",out var values)?SafeRequestId(values.FirstOrDefault()):null;
}
