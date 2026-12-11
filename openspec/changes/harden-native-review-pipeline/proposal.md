# Proposal

## Why

موتور داخلی CodeReviewer اکنون اجرای پایدار، بازیابی شواهد، ساب‌ایجنت، راستی‌آزمایی، حافظه و sandbox دارد، اما مراحل عمومی بازبینی—انتخاب فایل، گروه‌بندی تغییرات مرتبط، تثبیت محل یافته، پالایش نهایی و تشخیص دقیق پوشش—هنوز یک pipeline قطعی و واحد ندارند. این پراکندگی باعث می‌شود preview با اجرای واقعی drift کند، خط یا فایل یافته به پاسخ مدل وابسته بماند، اجرای مجدد با ورودی متفاوت به‌اشتباه قابل resume تلقی شود و کیفیت موتور داخلی در برابر pipelineهای تخصصی بازبینی کمتر قابل پیش‌بینی و اندازه‌گیری باشد.

این Change بدون استفاده، نصب، fork یا اجرای OpenCodeReview/OCR، الگوهای عمومی و مستقل مشاهده‌شده در ابزارهای تخصصی را به قراردادهای بومی، امن و قابل آزمون CodeReviewer تبدیل می‌کند تا موتور داخلی با حفظ مزیت‌های اختصاصی ACL، قواعد بیزینسی، حافظه، verifier و sandbox بهتر کار کند.

## What Changes

- یک pipeline نسخه‌دار و قطعی برای انتخاب فایل ایجاد می‌شود که برای هر مسیر تصمیم `Selected`، `Excluded`، `Deleted`، `TooLarge` یا `Denied` و دلیل امن ثبت می‌کند؛ preview و اجرای واقعی از همان snapshot مهرشده استفاده می‌کنند.
- ورودی اجرا با SHAهای base/head، fingerprint تغییرات، نسخهٔ قواعد، policy/grant، تنظیم موتور، مدل و بودجه seal می‌شود؛ resume فقط با هویت سازگار انجام می‌شود و drift، اجرای تازه یا وضعیت `Stale` می‌سازد.
- فایل‌های انتخاب‌شده پیش از review در گروه‌های معنایی bounded قرار می‌گیرند؛ تغییر کوچک بدون فراخوانی مدل گروه‌بندی می‌شود، خروجی مدل validate می‌شود و خطا یا حذف فایل به fallback قطعی می‌رسد. هر فایل دقیقاً یک‌بار در manifest انتخاب‌شده قرار می‌گیرد، حتی اگر چند domain آن را بررسی کنند.
- یک resolver قطعی برای anchor ساخته می‌شود که quote/preimage را ابتدا در hunk و سپس snapshot فعلی جست‌وجو می‌کند، rename و فایل مرتبط را فقط در hit یکتا جابه‌جا می‌کند و ambiguity را هرگز حدس نمی‌زند. relocation مدل فقط fallback محدود است و خروجی آن دوباره با کد فعلی validate می‌شود.
- مرحلهٔ reflection مستقل پس از تولید candidateها اضافه می‌شود تا هر یافته با diff، caller/precondition، قواعد معتبر و counter-evidence بازبینی شود؛ نتیجهٔ `Accepted`، `Rejected` یا `NeedsHumanReview` با دلیل و منشأ ثبت می‌شود و حذف خاموش یافته مجاز نیست.
- قواعد عمومی بازبینی با لایه‌های server default، سازمان، repository مصوب و profile/run override حل می‌شوند؛ precedence، canonical fingerprint و merge semantics قطعی است. محتوای rule از شاخهٔ نامطمئن یا مسیر خارج snapshot خوانده نمی‌شود و قواعد عمومی هرگز authority قاعدهٔ بیزینسی را جعل نمی‌کنند.
- manifest اجرای review شامل انتخاب، exclusion، گروه‌ها، coverage، reuse، failure/waiver، usage و terminal state می‌شود. `Completed` فقط وقتی صادر می‌شود که همهٔ scopeهای required به وضعیت مجاز رسیده باشند؛ budget exhaustion یا partial provider failure موفقیت کامل محسوب نمی‌شود.
- مقایسهٔ coverage-aware بین دو اجرای هم‌هویت اضافه می‌شود تا یافته‌های `New`، `Persisting`، `Resolved` و `NotReviewed` تفکیک شوند؛ مسیر rename و fingerprint شواهد در identity لحاظ می‌شود و فایل بررسی‌نشده هرگز «رفع‌شده» معرفی نمی‌شود.
- خروجی versioned JSON و SARIF اختیاری از دادهٔ اعتبارسنجی‌شده تولید می‌شود؛ export و preview هیچ انتشار Merge Request ایجاد نمی‌کنند و `PublishToMergeRequest` همچنان opt-in و frozen باقی می‌ماند.
- evaluator موجود variant جدید pipeline را روی Dataset frozen مقایسه می‌کند؛ rollout از shadow شروع و تنها با gateهای precision/critical recall، anchor accuracy، completion، latency و token به pilot/default می‌رسد.
- هیچ رفتار عمومی موجود به‌صورت breaking حذف نمی‌شود؛ مسیر Legacy، گزارش‌های تاریخی، profile snapshot و publication موجود قابل خواندن و fallback باقی می‌مانند.

### Dependencies

- زیرساخت موجود `add-contextual-review-retrieval` برای policy/ACL، evidence، task checkpoint، verifier، evaluation و rollout مبناست؛ این Change قراردادهای آن را تکرار نمی‌کند و بر migrationهای additive همان مسیر سوار می‌شود.
- `add-reliable-multi-worker-queue` برای lease/fencing چند worker و `add-repository-review-policy` برای approval قواعد repository در rollout چندمیزبانی dependency عملیاتی‌اند؛ نبود آن‌ها مانع unit/integration پایه نیست، ولی فعال‌سازی production مربوط به آن بخش‌ها را متوقف می‌کند.
- Source Control adapter باید base/head ثابت، rename و محتوای bounded snapshot را فراهم کند؛ مدل باید حداقل یکی از protocolهای فعلی validated-plan یا native-tools را پشتیبانی کند.

### Non-Goals

- استفاده یا اجرای binary، package، prompt، rule set یا سورس OCR و ایجاد وابستگی runtime/build به آن.
- کپی لفظی قواعد یا implementation شخص ثالث؛ تمام قراردادها و پیاده‌سازی‌ها بومی و تحت مجوز پروژه خواهند بود.
- جایگزینی ACL، حافظه، قواعد بیزینسی، verifier، RepairAgent، sandbox، evaluator، صف SQL یا publication فعلی.
- تضمین کشف همهٔ ایرادها، تبدیل نبود finding به تأیید release، یا پذیرش خودکار patch/merge.
- افزودن semantic index سراسری، آموزش مدل، اجرای shell دلخواه یا ارسال کد به provider جدید بدون تنظیم و مجوز موجود.
- اعتماد به rule/config موجود در head نامطمئن یا ذخیرهٔ prompt، reasoning، response خام، کد منبع یا secret در telemetry.

## Capabilities

### New Capabilities

- `native-review-pipeline`: قرارداد رفتاری pipeline بومی برای selection و preview قطعی، grouping bounded، anchor/relocation، reflection، rule resolution، manifest/resume، مقایسهٔ اجرا، export و rollout کیفیت.

### Modified Capabilities

- هیچ‌کدام. Specهای نهایی موجود `repository-solution` و `review-run-deletion` تغییر رفتاری ندارند؛ داده‌های جدید وابسته به Review باید با semantics حذف اتمی موجود یکپارچه شوند، اما قرارداد حذف بازنویسی نمی‌شود.

## Impact

- کدهای اصلی تحت تأثیر: `AgenticReviewEngine`، `AiReviewService`، `OrchestratorScheduler`، `SpecialistAgentRunner`، `ReviewAggregation`، `CitationValidator`، `FindingVerificationService`، `ReviewStepStore`، `RepositoryEvidenceStore`، `BusinessRuleStore`، `SqlDataStore`، گزارش Blazor و publication guard.
- قراردادهای جدید داخلی برای `ReviewSelectionManifest`، `ReviewGroupPlan`، `AnchorResolution`، `ReflectionDecision`، `ReviewExecutionManifest`، `ReviewComparison` و exporter اضافه می‌شوند؛ امضاهای عمومی و دادهٔ تاریخی موجود حذف نمی‌شوند.
- migrationهای SQL فقط additive و idempotent خواهند بود و snapshotهای در حال اجرا immutable می‌مانند. حذف Review باید رکوردهای manifest/group/anchor/reflection/export وابسته را در همان تراکنش پاک کند.
- هزینهٔ مدل ممکن است یک grouping/reflection bounded اضافه کند، اما تغییرهای کوچک بدون grouping مدل و همهٔ فراخوانی‌ها زیر budget کل اجرا خواهند بود؛ هدف کاهش retry، false positive و بازخوانی تکراری است.
- UI فارسی preview، exclusion reason، گروه‌ها، anchor status، reflection disposition، coverage و comparison را نمایش می‌دهد؛ متن فنی حساس یا reasoning مدل نمایش داده نمی‌شود.
- انتشار GitLab/GitHub فقط از یافتهٔ accepted/verified با anchor معتبر و opt-in موجود انجام می‌شود؛ export، evaluation، shadow و comparison همیشه read-only هستند.
