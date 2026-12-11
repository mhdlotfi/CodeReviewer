# اجرای Native Review Pipeline

ورودی عمومی فقط `NativeReviewPipelineRequest` نسخه‌دار است؛ متن source در قرارداد، صف یا manifest قرار نمی‌گیرد. coordinator مراحل `FreezeInput`, `SelectAndSeal`, `ResolveRules`, `PlanGroups`, `DispatchReview`, `ResolveAnchors`, `ReflectAndVerify`, `AggregateManifest` و `ProjectFindings` را به‌ترتیب اجرا می‌کند. هیچ phase عمومی جداگانه‌ای وجود ندارد که caller بتواند seal، reflection یا aggregation را دور بزند.

## state و خطا

`Draft → Sealed → Running → terminal` مسیر عادی است. terminal یکی از `Completed`, `Incomplete`, `Failed`, `TimedOut`, `Cancelled`, `Stale` است و تغییر terminal پس از ثبت رد می‌شود. `Completed` فقط وقتی مجاز است که همهٔ item/domainهای required پوشش داشته باشند، head هنوز current باشد، anchor و reflectionهای لازم تمام شده باشند و limitation blocking وجود نداشته باشد. نبود finding به‌تنهایی completion نیست.

خطاها به `Transient`, `Permanent`, `Input`, `Schema`, `Truncation`, `Tool`, `Budget`, `Authorization`, `Integrity`, `Cancelled` طبقه‌بندی می‌شوند. فقط transient/truncation/tool تا سقف retry می‌شوند؛ 401/403، input drift و integrity retry خودکار ندارند. timeout یا cancellation یافته و checkpoint قبلی را حذف نمی‌کند و late response به‌دلیل fence قدیمی commit نمی‌شود.

Recovery matrix نسخهٔ فعلی:

| failure | اقدام میزبان |
| --- | --- |
| `RateLimited`, `ProviderTransient`, `AttemptTimeout` | retry تا سقف profile با رعایت `Retry-After` و deadline کل |
| `InvalidSchema` | یک repair ساختاری؛ سپس حداکثر یک fallback تأییدشده |
| `InputTooLarge`, `TruncatedOutput` | توقف درخواست و `Repack` بدون حذف checkpointهای قبلی |
| `UnsupportedCapability` | حداکثر یک fallback تأییدشده؛ در غیر این صورت توقف |
| `Authentication`, `Authorization`, `InvalidEndpoint` | توقف فوری و بدون retry |
| `BudgetExceeded`, `ToolUnavailable` | توقف با failure class واقعی؛ بدون تبدیل به success |

## CAS، lease و resume

هر manifest `Revision` و `LeaseFence` دارد. writer ابتدا lease محدود می‌گیرد؛ takeover فقط پس از expiry ممکن است و fence را افزایش می‌دهد. هر update باید revision و fence مشاهده‌شده را ارائه کند. تکرار همان transition با revision فعلی idempotent است، ولی writer قدیمی حتی با payload یکسان رد می‌شود.

سناریوی crash/restart:

1. selection و groupها در transaction seal می‌شوند.
2. worker lease می‌گیرد و manifest را `Running` می‌کند.
3. هر model step با logical key شامل group fingerprint checkpoint می‌شود.
4. اگر process پس از پاسخ model متوقف شود، worker بعدی پس از expiry lease تازه می‌گیرد؛ step موفق را می‌خواند و دوباره charge نمی‌کند.
5. اگر پاسخ worker قبلی دیر برسد، fence آن با fence manifest یکسان نیست و state/publication را تغییر نمی‌دهد.

SQL smoke مربوط به CAS و takeover:

```powershell
$env:CODEREVIEWER_TEST_SQL = '<test-only connection string>'
dotnet test tests/CodeReviewer.Web.Tests/CodeReviewer.Web.Tests.csproj --filter FullyQualifiedName~ManifestLeaseFence
```

## rollout اولیه

`Off` هیچ فراخوانی به pipeline ندارد. `PreviewOnly` فقط manifest sealed می‌سازد و صفر model call دارد. `Shadow` به‌صورت پیش‌فرض planning-only است؛ فعال‌کردن `ReviewEngine:NativePipeline:ShadowDispatch=true` passهای review و reflection را اجرا می‌کند ولی گزارش اصلی و publication را تغییر نمی‌دهد. `Pilot` و `Default` می‌توانند projection محلی را به‌روز کنند؛ publication همچنان اختیار جدا و opt-in باقی می‌ماند.
