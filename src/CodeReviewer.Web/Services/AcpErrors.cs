using System.Text.Json;
using CodeReviewer.Web.Services.Agentic;

namespace CodeReviewer.Web.Services;

/// <summary>Actionable Persian guidance for ACP setup failures. Never includes agent stdout/stderr.</summary>
public static class AcpErrors
{
    public static string Describe(Exception error) => error switch
    {
        ModelRequestFailure { Kind: ModelErrorKind.Authentication } =>
            "agent نیاز به ورود دارد. همان فرمان ACP را در ترمینال با همان کاربری که CodeReviewer را اجرا می‌کند اجرا کنید و login را کامل کنید؛ در IIS یا Windows Service، login کاربر دسکتاپ قابل استفاده نیست.",
        ModelRequestFailure { Kind: ModelErrorKind.ToolUnavailable } =>
            "فرمان ACP پیدا نشد یا اجرا نشد. نام برنامه در PATH یا مسیر مطلق executable (ترجیحاً .exe یا .cmd) را وارد کنید.",
        ModelRequestFailure { Kind: ModelErrorKind.InvalidEndpoint } =>
            "فرمان ACP معتبر نیست؛ فقط نام برنامه یا مسیر مطلق executable را وارد کنید و آرگومان‌ها را در فیلد JSON بدهید.",
        ModelRequestFailure { Kind: ModelErrorKind.UnsupportedCapability } =>
            "agent از ACP نسخهٔ ۱ پشتیبانی نمی‌کند. فرمان و آرگومان ACP (مثلاً [\"acp\"]) را بررسی کنید.",
        ModelRequestFailure { Kind: ModelErrorKind.AttemptTimeout } =>
            "agent در مهلت تعیین‌شده پاسخ نداد؛ login، آرگومان ACP و دسترسی executable را بررسی کنید.",
        ModelRequestFailure { Kind: ModelErrorKind.InvalidSchema } =>
            "agent پاسخ متنی قابل استفاده برنگرداند؛ مدل فعال حساب، سهمیه و لاگ خود agent را بررسی کنید.",
        ModelRequestFailure { Kind: ModelErrorKind.ProviderTransient } =>
            "agent پاسخ معتبری برنگرداند؛ وضعیت login و سرویس بالادست خود agent را بررسی کنید.",
        AcpTimeoutException timeout =>
            $"agent در {timeout.Timeout.TotalSeconds:0} ثانیه پاسخ نداد. فرمان ACP را دستی در ترمینال امتحان کنید؛ اگر agent منتظر login است یا آرگومان ACP جا افتاده، همین‌جا متوقف می‌شود.",
        AcpProcessExitException exit =>
            $"agent پیش از تکمیل پاسخ بسته شد{(exit.ExitCode is { } code ? $" (کد خروج {code})" : "")}. آرگومان ACP و login حساب را بررسی کنید{(exit.WroteDiagnostics ? "؛ agent روی stderr پیامی نوشته است، همان فرمان را دستی اجرا کنید" : "")}.",
        AcpJsonRpcException rpc =>
            $"agent خطا برگرداند (کد {rpc.Code}): {Truncate(rpc.Message)}",
        JsonException =>
            "agent روی stdout دادهٔ غیر-JSON نوشت. ACP فقط NDJSON مجاز است؛ پیام‌های لاگ/banner ابزار را به stderr منتقل کنید.",
        IOException =>
            "ارتباط stdin/stdout با agent قطع شد؛ executable، آرگومان‌ها و دسترسی فایل را بررسی کنید.",
        OperationCanceledException =>
            "مهلت ارتباط با agent تمام شد؛ login، آرگومان ACP و در دسترس بودن executable را بررسی کنید.",
        _ =>
            "ارتباط با agent برقرار نشد؛ فرمان، آرگومان‌ها و login حساب را بررسی کنید."
    };

    private static string Truncate(string message)
        => string.IsNullOrWhiteSpace(message) ? "بدون توضیح" : message.Length <= 400 ? message : message[..400] + "…";
}
