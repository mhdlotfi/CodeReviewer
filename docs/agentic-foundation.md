# بنیاد موتور Agentic

## مالکیت و وضعیت قراردادها

این مستند مرحلهٔ M0 از `add-contextual-review-retrieval` را مشخص می‌کند. وجود قرارداد یا جدول به معنی آماده‌بودن planner، ابزار، حافظه یا runner نیست.

| حوزه | قرارداد و دادهٔ مشترک | وضعیت فعلی / مسیر تأمین |
| --- | --- | --- |
| migration | `dbo.AppMigrations` | ledger فعلی حفظ می‌شود؛ migrationهای جدید با transaction و قفل مشترک اجرا می‌شوند |
| اجرای ایجنت | `AgentRuns`, `AgentTasks`, `AgentSteps`, `ModelAttempts` | این Change مالک schema و checkpoint است؛ lease و resume گروه ۲ پیاده‌سازی شده‌اند |
| صف | `ReviewJobs` | lease و heartbeat روی جدول مشترک آماده‌اند؛ dead-letter و logical enqueue مستقل در Change صف باقی می‌مانند |
| policy / مجوز مخزن | resolver و gateway مشترک | هنوز وجود ندارد؛ subset محدود با deny-by-default در گروه ۴ ساخته می‌شود؛ YAML پیشرفته در Change policy می‌ماند |
| خواندن فایل در commit | provider موجود سورس کنترل | فعلاً فقط Diff می‌خواند؛ bounded head/base read در گروه ۴ روی همین provider اضافه می‌شود |
| توان مدل | capability snapshot و request envelope | قرارداد در M0؛ profiling و dialect واقعی در گروه ۳ |
| شناسهٔ یافته و feedback | `FindingUid`, `FindingFeedback` | هویت، backfill و schema مشترک در ۵.۱ آماده؛ ثبت judgment در ۵.۲ |
| ارزیابی | `EvaluationDatasets`, `EvaluationItems`, `EvaluationRuns` | هنوز وجود ندارد؛ schema مشترک و Dataset مستقل در گروه ۹ تأمین می‌شوند |
| حافظه و tuning | memory/outcome و policy version | متعلق به این Change؛ گروه‌های ۵ و ۱۰ |
| sandbox | قرارداد مشترک runner و `BuildExecution` | هنوز وجود ندارد؛ boundary واقعی و validation patch در گروه ۸ تأمین می‌شود |
| Roslyn / Work Item / Comparison | adapter اختیاری | نبود آن‌ها مانع baseline نیست؛ قرارداد موجود، پشتیبانی واقعی معرفی نمی‌شود |

نام‌ها و semantics جدول‌های مشترک در Changeهای دیگر نباید با implementation موازی جایگزین شوند. هر migration فقط یک شناسه و یک مالک دارد. migration شکست‌خورده هیچ marker یا schema نیمه‌کاره باقی نمی‌گذارد.

## سازگاری و انتخاب موتور

Legacy پیش‌فرض است. feature flagهای Agentic، Retrieval، Memory، Repair و Tuning مستقل‌اند و هنگام enqueue ثابت می‌شوند. payload صف و پروفایل قدیمی بدون فیلدهای جدید همچنان خوانده می‌شوند. درخواست Agentic در صورت خاموش‌بودن flag یا نبود engine واقعی با دلیل صریح به Legacy می‌رود؛ fallback موفق به معنی اجرای Agentic نیست.

snapshot انتخاب موتور و featureها برای هر run ذخیره می‌شود. تغییر پیکربندی، job از قبل صف‌شده را تغییر نمی‌دهد. انتخاب موتور اختیار انتشار را افزایش نمی‌دهد؛ همان `PublishToMergeRequest` ورودی حفظ می‌شود.

## آزمون‌ها

قراردادهای جدید با JSON سخت‌گیرانهٔ نسخه‌دار خوانده می‌شوند؛ نسخهٔ ناشناخته، فیلد اجرایی اضافه، enum نامعتبر و دادهٔ ناقص رد می‌شوند. JSONهای تاریخی با serializer موجود خوانده می‌شوند تا سازگاری حفظ شود.

ابزار آزمون scripted مدل و ساعت/تأخیر مصنوعی بدون شبکهٔ واقعی استفاده می‌شوند. آزمون SQL روی دیتابیس موقت با پیشوند `CodeReviewerTest_` اجرا می‌شود؛ فقط همان دیتابیس در پایان حذف می‌شود.

فرمان baseline: `dotnet test CodeReviewer.slnx`. فرمان acceptance بنیاد: `powershell -File tools/Test-AgenticFoundation.ps1`. فرمان دوم SQL قابل استفاده را الزام می‌کند و در نبود SQL یا Skip تست ضروری، exit code غیرصفر می‌دهد. متغیر `CODEREVIEWER_TEST_SQL` می‌تواند سرور آزمون را تعیین کند؛ مقدار اتصال در log چاپ نمی‌شود.

قبولی M0 صرفاً بنیاد را تأیید می‌کند؛ lease/resume آزمون جدا در docs/agentic-durability.md دارد. کیفیت LLM واقعی، Orchestrator، Self-Tuning و sandbox gateهای مراحل بعدند.
