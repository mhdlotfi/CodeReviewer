# planner مدل و scheduler پایدار

تکمیل بعدی: [تسک‌های ۶.۵ تا ۶.۷](agentic-stage-six.md) اکنون guard سراسری، verifier و جمع‌بندی terminal را اضافه کرده‌اند؛ توضیح Complete به‌عنوان «فقط پیشنهاد» در این سند مربوط به مرز اولیهٔ ۶.۲ است. میزبان فعلی پس از پیشنهاد، گزارش واقعی را می‌سازد.

تسک ۶.۲ از `add-contextual-review-retrieval` مدل `ModelReviewPlanner` را به `ReviewOrchestrator` و `OrchestratorSchedulerStore` متصل می‌کند. این سرویس‌ها در DI ثبت شده‌اند و از CLI تشخیصی یا میزبان مجاز قابل اجرا هستند. [اجرای تخصصی فرزندان در ۶.۳](agentic-specialist-agents.md) اکنون از RunChildrenAsync متصل است و [پروتکل native و JSON در ۶.۴](agentic-model-protocol.md) پیاده شده است. worker ریویوی معمولی هنوز موتور Agentic کامل ندارد و انتخاب UI به Legacy برمی‌گردد؛ guardهای کامل تحقیق در ۶.۵، verifier در ۶.۶ و جمع‌بندی در ۶.۷ تکمیل می‌شوند.

## چرخهٔ تصمیم

۱. میزبان seed شامل هدف، مسیرهای تغییر و حوزه‌های لازم، scope، بودجه و feature snapshot را ثبت می‌کند. actor و policy hash به grant فعلی مقیدند.

۲. Orchestrator نتیجه‌های فشردهٔ پذیرفته‌شده و metadata وظیفه‌ها را از checkpoint می‌خواند. با وجود task آماده/درحال‌اجرا/وابسته، وضعیت `WaitingForChildren` برمی‌گردد و planner دوباره فراخوانی نمی‌شود.

۳. مدل JSON-plan نسخه‌دار تولید می‌کند. برنامه از schema و validator تسک ۶.۱ عبور می‌کند؛ scheduler دوباره scope، حوزهٔ frozen، refs، سقف پیشنهادی، تعداد فرزندان و revision را بررسی می‌کند. taskهای آماده و pending در SQL ثبت می‌شوند. هیچ فهرست ثابتِ تحقیق مرحلهٔ دوم در scheduler وجود ندارد.

۴. میزبان نقش اجرایی، نتیجهٔ فرزند را با شاهدهای همان Run تحویل `RecordResult` می‌دهد. ارجاع جدید از evidence storage و policy مجاز resolve می‌شود. نتیجهٔ پذیرفته‌شده immutable و ثبت عین همان نتیجه idempotent است؛ وابستگی موفق، task بعدی را Ready می‌کند.

۵. پس از پایان فرزندان، نتیجهٔ آن‌ها در درخواست تازهٔ مدل قرار می‌گیرد. مدل می‌تواند تحقیق دیگری پیشنهاد کند، NeedKnowledge بدهد یا Complete پیشنهاد کند. Complete در این مرحله فقط `CompletionProposedCoverageNotAggregated` است و Review را Completed، قابل انتشار یا قابل release اعلام نمی‌کند.

در آزمون چندمرحله‌ای، دو پاسخ متفاوت مدل scripted، دو هدف متفاوت caller/تست امنیتی تولید کردند؛ goal مرحلهٔ دوم عین خروجی provider بود و در prompt مرحلهٔ دوم وجود نداشت. نتیجهٔ فرزند و شناسهٔ آن در درخواست دوم حاضر بودند. این شرط تصمیم واقعی مدل را از fan-out ثابت جدا می‌کند.

## ذخیره، مجوز و بودجه

- migration `agentic-orchestration-v1` نقش داخلی Orchestrator را به جدول canonical AgentTasks اضافه و OrchestratorSessions را به AgentRuns متصل می‌کند. action مدل نمی‌تواند نقش Orchestrator بسازد.
- session دارای revision، hash و payload حفاظت‌شده با Data Protection است. برنامهٔ planner در AcceptedOutput حفاظت‌شدهٔ AgentSteps و تلاش‌ها در ModelAttempts موجود ذخیره می‌شوند؛ جدول تلاش یا صف موازی ساخته نشده است.
- checkpoint موفق مدل پیش از زمان‌بندی ثبت می‌شود. قطع میان checkpoint و ثبت taskها باعث ارسال دوبارهٔ پاسخ پذیرفته‌شده نمی‌شود. CAS و transaction از ایجاد task دوگانه یا commit ناقص جلوگیری می‌کنند. قطع پس از ارسال خارجی و پیش از ذخیره ممکن است هزینهٔ درخواست را تکرار کند؛ exactly-once billing ادعا نمی‌شود.
- root lease معتبر، fence، Review درحال‌اجرا، نبود CancelRequested، scope/SHA ذخیره‌شده و grant/source revision کنترل می‌شوند. در ارسال و پذیرش پاسخ، refs و فعال‌بودن اتصال مدل دوباره بررسی می‌شوند. تغییر مجوز یا لغو حین پاسخ، مانع checkpoint و schedule است.
- نقش planner از capability snapshot frozen و dialect موجود استفاده می‌کند. ورودی system/schema/نتایج و output reserve پیش از ارسال شمرده می‌شوند. SQL ظرفیت endpoint و بودجهٔ run/task را اتمی رزرو می‌کند؛ usage نامعلوم همان رزرو را مصرف می‌کند. usage قابل مشاهدهٔ پاسخ شکست‌خورده هم در ModelAttempts نگه داشته می‌شود.
- علت خطا typed است؛ متن خام پاسخ، prompt، دلیل طولانی مدل یا credential وارد diagnostics نمی‌شود. نتیجهٔ مدل و seed فقط داده‌اند و مجوز انتشار یا تغییر قواعد نمی‌سازند.
- planner با capability آماده از native function call یا validated JSON-plan استفاده می‌کند؛ نوع واقعی هر تلاش در ModelAttempts ثبت می‌شود. direct RequestEvidence و RequestRepair در این مرز تا اتصال runner مربوط اجرا نمی‌شوند؛ CreateTask و RequestVerification فقط task آماده می‌سازند.

## بازیابی محدود

خطای transient مطابق تعداد تلاش profile، Retry-After و مهلت، فاصلهٔ bounded دارد. invalid schema/reference حداکثر یک repair دارد. truncated output یا input-too-large حداکثر یک برنامهٔ فشرده با یک action و متن‌های کوتاه می‌گیرد؛ سقف اندازه‌گیری‌شدهٔ مدل افزایش نمی‌یابد و شاهدها/نتیجه‌ها برای جعل coverage حذف نمی‌شوند. این تلاش‌ها از همان بودجهٔ run می‌آیند. لغو و timeout به درخواست منتقل می‌شوند و نتیجهٔ دیررس پذیرفته نمی‌شود.

ضد تکرار مبتنی بر novelty، عمق بازگشتی، بودجهٔ همهٔ ابزارها/فرزندان و retry/fallback بین مدل‌ها هنوز تسک‌های بعدی‌اند. scope فعلی max child tasks و بودجهٔ مدل را محدود می‌کند؛ همهٔ guardهای ۶.۵ آماده اعلام نمی‌شوند.

## آزمون‌ها

```powershell
powershell -NoProfile -File tools/Test-AgenticFoundation.ps1 -Suite Orchestrator
```

این suite با SQL واقعی و HTTP مدل scripted، تصمیم مرحلهٔ دوم، انتظار برای فرزند، resume بدون ارسال دوباره، schema repair، بازیابی length، rollback درج task، result immutable، release dependency، revoke/لغو حین پاسخ و پایان پیشنهادی را آزمون می‌کند. SQL الزامی و Skip نامعتبر است.

اعتبارسنجی: suite Orchestrator شامل ۱۰ آزمون موفق، اجرای کامل سولوشن با SQL الزامی شامل ۲۸۴ آزمون موفق و صفر Skip و build سولوشن بدون warning/error. پس از اصلاح کد خروج diagnostic، suite Orchestrator دوباره موفق اجرا شد.

آزمون زندهٔ محدود با اتصال مدل ذخیره‌شده:

```powershell
$env:ConnectionStrings__CodeReviewer='Server=localhost;Database=CodeReviewer;Integrated Security=True;Encrypt=True;TrustServerCertificate=True;Connect Timeout=5'
dotnet run --project src/CodeReviewer.Web --no-build -- --TestOrchestrator <ReviewId>
```

این فرمان فقط در Development و پیش از راه‌اندازی worker وب اجرا می‌شود. مجوز واقعی Windows/SQL و grant همان مخزن لازم است. capability معتبرِ موجود استفاده می‌شود و probe تازه انجام نمی‌شود. حداکثر ۴ درخواست planner، ۳۰ هزار توکن رزروشده و مهلت محدود دارد؛ پاسخ فرزند fixture مصنوعی میزبان است، تصمیم planner از LLM واقعی می‌آید. هیچ کد واقعی مخزن به مدل ارسال و هیچ API GitLab یا انتشار فراخوانی نمی‌شود. اجرای diagnostic، taskها، attemptها و snapshotهای مخصوص آن پاک می‌شوند و گزارش اصلی مقایسه می‌شود. Passed=false کد خروج ۲ دارد.

نتیجهٔ زنده روی اتصال پیش‌فرض ذخیره‌شده در ۱۵ اکتبر ۲۰۲۶: HTTP 200 دریافت شد، ولی پاسخ planner در پاکت خروجی اندازه‌گیری‌شدهٔ ۱۰۲۴ توکن بریده شد؛ نخستین smoke یک درخواست و smoke دارای recovery دو درخواست داشت و آن هم TruncatedOutput ماند. کیفیت یا بازبرنامه‌ریزی زنده تأیید نشد. SourceControlCalls و PublicationCalls صفر، گزارش اصلی DMP دست‌نخورده و اجرای موقت حذف شد. موفقیت fixture جای سلامت مدل واقعی را نمی‌گیرد؛ پاکت خروجی مناسب‌تر باید با calibration محدود مستقل اندازه‌گیری شود.

بازخوانی metadata بدون فراخوانی مدل با `--InspectPlannerCapability true` تأیید کرد snapshot موجود، ورودی observed برابر ۴۸۲۹، خروجی observed برابر ۱۰۲۴ و Plan=Supported دارد؛ Supported فقط موفقیت probe ساده است و موفقیت برنامهٔ کامل را تضمین نمی‌کند. این دستور و smoke هیچ credential یا متن خام مدل چاپ نمی‌کنند.
