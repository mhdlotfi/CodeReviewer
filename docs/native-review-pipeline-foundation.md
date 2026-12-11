# بنیاد Native Review Pipeline

این ماژول جایگزین وابستگی اجباری به ابزار OCR نیست؛ قابلیت‌های مفید آن—انتخاب قطعی، grouping محدود، relocation امن، reflection مستقل و گزارش coverage-aware—را داخل سامانه نگه می‌دارد. مسیر Legacy و Agentic موجود در rollout اولیه بدون تغییر رفتار باقی می‌ماند.

## مالکیت schema

| جدول | مالک | چرخهٔ عمر |
| --- | --- | --- |
| `ReviewPipelineManifests` | coordinator | یک manifest برای هر `ReviewRun`؛ حقیقت terminal و هویت ورودی sealed |
| `ReviewPipelineItems` | selector | تمام changed itemها، شامل excluded/denied/deleted/too-large |
| `ReviewPipelineGroups` | group planner | checkpoint و usage هر گروه؛ حذف همراه run |
| `ReviewRuleSnapshots` | rule registry | snapshot مؤثر همان run؛ payload حفاظت‌شده و versioned |
| `FindingAnchorResolutions` | anchor resolver | نتیجهٔ نسخه‌دار و قابل ممیزی؛ quote فقط به‌صورت hash |
| `FindingReflections` | reflection runner | append-only و superseding؛ payload حفاظت‌شده |

Migration با شناسهٔ `native-review-pipeline-v1` additive است و از ledger و application lock مشترک `dbo.AppMigrations` استفاده می‌کند. هیچ جدول تاریخی drop یا بازنویسی نمی‌شود. گزارش قدیمی بدون manifest با projection صریح `Legacy` یا `Unavailable` باز می‌شود و به‌اشتباه completed-native تلقی نمی‌شود.

Payloadهای manifest، rule و reflection با ASP.NET Data Protection و purpose شامل run/artifact محافظت می‌شوند. ستون hash دست‌کاری را تشخیص می‌دهد؛ path، actor، label و quote در ستون‌های indexable فقط به‌صورت hash نگه‌داری می‌شوند. حذف گزارش terminal تمام وابستگی‌های pipeline را در همان transaction پاک می‌کند؛ run فعال حذف نمی‌شود و rollback میانی کل graph را حفظ می‌کند.

## state و constraint

Manifest از `Draft` به `Sealed` و سپس `Running` می‌رود. stateهای terminal عبارت‌اند از `Completed`, `Incomplete`, `Failed`, `TimedOut`, `Cancelled`, `Stale` و پس از terminal قابل تغییر نیستند. CAS روی `Revision` و fence صف، نتیجهٔ writer یا lease قدیمی را رد می‌کند. item و group نیز فقط از `Pending` به `Running/Reused/Waived/Failed` و از `Running` به `Completed/Failed` می‌روند.

## SQL smoke

در محیط محلی با SQL Server یک‌بارمصرف:

```powershell
$env:CODEREVIEWER_TEST_SQL = '<test-only connection string>'
dotnet test tests/CodeReviewer.Web.Tests/CodeReviewer.Web.Tests.csproj --filter FullyQualifiedName~NativeReviewPipelineSqlTests
```

Smoke ایجاد schema، اجرای idempotent، constraintها، Data Protection/tamper، CAS و حذف اتمی را اجرا می‌کند. workflow پذیرش همین fixture را با SQL Server container اجرا می‌کند و connection string تولیدی نباید برای deployment استفاده شود.
