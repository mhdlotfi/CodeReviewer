# قرارداد برنامه و نتیجهٔ Orchestrator

تسک ۶.۱ از `add-contextual-review-retrieval` قرارداد نسخهٔ یک برنامهٔ مدل و نتیجهٔ فشردهٔ فرزند را فراهم می‌کند. `PlannerProtocol` مرز خواندن و نوشتن JSON است؛ قراردادهای قبلی `AgentAction` و `AgentTaskResult` برای سازگاری حفظ شده‌اند. [planner و scheduler تسک ۶.۲](agentic-orchestrator-scheduler.md) اکنون این قرارداد را مصرف می‌کنند؛ اتصال worker ریویو، نقش‌های اجرایی ۶.۳ و guardهای سراسری ۶.۵ هنوز مراحل بعد هستند.

## برنامه

`ReviewPlan` شامل RunId، scope اتصال/مخزن/Head/Base و حداکثر ۲۰ `PlanAction` است. هر action شناسه، هدف کوتاه، نوع، نقش/حوزه، dependencies، evidence refs، پیشنهاد بودجه، شرط توقف و دلیل کوتاه دارد. متن استدلال طولانی یا transcript خام بخشی از قرارداد نیست.

فیلد اختیاری `Paths` حداکثر سه مسیر یکتای مشخص برای شروع تحقیق همان وظیفه دارد. قرارداد مسیرهای نامعتبر و traversal را رد می‌کند و scheduler پیش از پذیرش، مجوز مسیرها را با policy مؤثر کنترل می‌کند. بازبین این مسیرها را برای بازیابی اولیه استفاده می‌کند؛ نبود فیلد در برنامه‌ها و checkpointهای قبلی با رفتار پیشین سازگار است. مسیرهای متفاوت، بخشی از تشخیص تفاوت هدف تحقیق هستند؛ ترتیب متفاوت همان مسیرها تحقیق تازه محسوب نمی‌شود. انتخاب مسیر، پوشش باقی فایل‌های seed را حذف نمی‌کند.

| نوع | ورودی و معنی |
| --- | --- |
| CreateTask | ContextScout یا DomainReviewer با حوزهٔ معتبر پروفایل |
| RequestEvidence | ContextScout، نوع ابزار خواندنی موجود و artifact آرگومان ثبت‌شدهٔ میزبان با hash برابر |
| RequestVerification | FindingVerifier با شناسهٔ یافتهٔ پیشنهادی موجود |
| RequestRepair | RepairAgent با شناسهٔ یافته؛ مجوز اجرا پس از verification به scheduler آینده وابسته است |
| NeedKnowledge | هدف شامل پرسش مشخص؛ بدون نقش اجرایی |
| Complete | پیشنهاد پایان، تنها action همان batch؛ تأیید پایان واقعی وظیفهٔ میزبان است |

`PlannerReferenceCatalog` را میزبان از داده‌های مجاز همان اجرا می‌سازد؛ مدل نمی‌تواند catalog یا grant بسازد. `ValidatePlan` Run و scope، وجود task/evidence/finding/arguments، hash آرگومان، والد موجود و graph ترکیبی dependency/parent را کنترل می‌کند. شناسهٔ تکراری، self-reference، cycle، dependency به action غیر task و ارجاع ناشناخته رد می‌شوند. dependency رو به جلو در DAG همان batch مجاز است. تعداد، novelty، بودجهٔ سراسری، تازگی ACL و شرط «finding تأییدشده برای repair» باید در مرز dispatch تسک‌های بعدی مجدداً enforce شوند؛ catalog مجوز دائمی نیست.

## نتیجه و ورودی فشرده

`CompactAgentResult` شامل وضعیت پایانی task، coverage، ادعاهای Hypothesis یا FindingCandidate، evidence ids، scope بررسی‌شده به تفکیک مسیر/حوزه، unknownها و usage واقعی است. هیچ فیلد VerifiedFinding، publication، shell یا raw transcript پذیرفته نمی‌شود. FindingCandidate باید شاهد داشته باشد و شاهد هر ادعا در فهرست نتیجه موجود باشد؛ صحت آن ادعا همچنان به verifier مستقل وابسته است.

scope ناقص علت می‌خواهد؛ coverage کامل فقط برای task موفق با scopeهای کامل و بدون unknown معتبر است. موفقیت ساختاری یک نتیجه اثبات پوشش کل ریویو یا مجوز انتشار نیست. مصرف توکن فاقد اندازه‌گیری `null` می‌ماند؛ مدل منبع قابل اعتماد usage نیست و میزبان در ادغام بعدی آن را از تلاش‌ها و ابزارها پر می‌کند.

`PlannerInput` فقط نتیجه‌های فشرده را می‌پذیرد. `Pack` با بودجهٔ بایتی کمترِ تعیین‌شده توسط میزبان، ترتیب نتیجه‌ها را حفظ و taskهای جا نشده را در `OmittedTaskIds` ثبت می‌کند؛ coverage در صورت حذف یا عدم قطعیت Partial است. محتوای یک result به‌صورت خام بریده نمی‌شود و evidence/unknownهای result پذیرفته‌شده حفظ می‌شوند. `ValidateInput` تعلق نتیجه و task حذف‌شده به catalog اجرا را کنترل می‌کند. سقف بایت جای محاسبه و رزرو توکن کل prompt/schema/evidence در executor نیست.

## محدودیت‌های wire

- نسخهٔ envelope برابر ۱ است؛ schema ids برابر `review-plan-v1` و `compact-agent-result-v1` هستند.
- plan حداکثر ۳۲ KiB، هر result حداکثر ۸ KiB و transcript فشرده حداکثر ۳۲ KiB است؛ سقف کمتر میزبان قابل اعمال است.
- unknown property، فیلد الزامی مفقود، enum عددی/ناشناخته و کلید تکراری JSON رد می‌شوند. عمق JSON ورودی حداکثر ۳۲ است.
- متن کوتاه، مسیر غیرحساس و الگوهای شناخته‌شدهٔ secret کنترل می‌شوند؛ هیچ payload در پیام خطای validator بازتاب داده نمی‌شود. قرارداد خروجی مدل همچنان دادهٔ غیرقابل اعتماد است.
- `PlanJsonSchema` و `ResultJsonSchema` schema مشتق از DTO را می‌دهند؛ بررسی بین فیلدها، referenceها، graph، حدود و مجوزها پس از schema لازم است.

## آزمون قابل اجرا

```powershell
powershell -NoProfile -File tools/Test-AgenticFoundation.ps1 -Suite PlannerProtocol
```

suite موارد action/version ناشناخته، required fields، duplicate key، scope متفاوت، missing ref، cycle، جعل verification، پوشش کامل نامعتبر، بودجهٔ دقیق و transcript بزرگ را آزمون می‌کند. gate وجود SQL را هم الزام می‌کند و Skip را قبول نمی‌کند.

اعتبارسنجی این مرحله: suite قرارداد ۱۳ آزمون موفق، اجرای کامل سولوشن با SQL الزامی ۲۷۵ آزمون موفق و صفر Skip، و build سولوشن بدون warning/error. پس از اصلاح کنترل collision شناسهٔ action با task موجود، suite قرارداد دوباره موفق اجرا شد.

آزمون خواندنی با سابقهٔ واقعی مجاز:

```powershell
$env:ConnectionStrings__CodeReviewer='Server=localhost;Database=CodeReviewer;Integrated Security=True;Encrypt=True;TrustServerCertificate=True;Connect Timeout=5'
dotnet run --project src/CodeReviewer.Web --no-build -- --TestPlannerProtocol <ReviewId>
```

diagnostic فقط در Development است و پیش از راه‌اندازی worker وب پایان می‌یابد. هویت واقعی Windows و مجوز SQL/مخزن کنترل می‌شوند. یک سابقهٔ حافظه و finding همان مخزن وارد قرارداد می‌شود؛ خروجی فقط اندازه، نتیجه و شمارنده‌ها است. در اجرای DMP، payload برابر ۱۳۵۱ بایت، missing ref رد، usage نامعلوم و سابقه همچنان تأییدنشده ماند و گزارش اصلی تغییر نکرد. درخواست مدل و انتشار هر دو صفر بودند؛ plan این diagnostic توسط میزبان ساخته شده و ادعای تصمیم واقعی Orchestrator یا سلامت GitLab/LLM نمی‌شود.
