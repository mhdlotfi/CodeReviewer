# native tools و fallback ساختاریافته

تسک ۶.۴ از `add-contextual-review-retrieval` انتخاب پروتکل را به planner و نقش‌های تخصصی متصل می‌کند. `ReviewModelProtocol` از capability آماده، ابتدا NativeTools و سپس ValidatedPlan را انتخاب می‌کند. موفقیت probe کوچک به معنی سلامت برنامهٔ کامل یا کیفیت defect detection نیست.

## اجرای native

planner تابع `submit_review_plan` را برای پیشنهاد برنامه فراخوانی می‌کند. نقش تخصصی شش تابع خواندنی gateway با نام‌های ReadFileAtSha، SearchRepository، FindSymbolReferences، FindRelatedTests، GetBusinessRules و SearchReviewMemory، و تابع پایان `finish_review` را می‌بیند. payload رشتهٔ JSON داده است؛ هیچ delegate خودکار توسط middleware اجرا نمی‌شود.

SDK، FunctionCallContent واقعی را دریافت می‌کند؛ برنامه فقط یک فراخوانی شناخته‌شده، یک آرگومان payload، اندازه/عمق محدود، JSON بدون کلید تکراری و قرارداد معتبر را می‌پذیرد. tool callهای موازی، نام انتشار/shell، متن عادی به جای native، پایانِ دارای ابزار پنهان، Usage جعلی و VerifiedFinding رد می‌شوند. سپس همان schema، scope، policy، refs، lease و بودجهٔ scheduler/gateway دوباره اعمال می‌شوند. native بودن داده هیچ اختیار اضافی ایجاد نمی‌کند.

## انتخاب و بازیابی

- endpoint دارای native از ابزارهای SDK و tool-choice الزامی استفاده می‌کند. بدون native، JSON-plan معتبر به همان تحقیق و ابزار می‌رسد و native معرفی نمی‌شود.
- schema و metadata تمام ابزارهای تبلیغ‌شده در شمارش ورودی لحاظ می‌شوند. اگر schema بومی نقش جا نشود ولی plan پشتیبانی شود، قبل از ارسال به JSON می‌رود و `NativeToolSchemaBudgetFallback` همراه Partial ثبت می‌شود.
- برای قالب داخلی سرویس، علاوه بر حاشیهٔ پایهٔ ۱۲۸ توکن، ۵۱۲ توکن در هر درخواست planner/specialist، چه native چه JSON، رزرو می‌شود. این حاشیه از همان پنجرهٔ context مصرف می‌شود و سقف اعلام‌شده یا اندازه‌گیری‌شده را افزایش نمی‌دهد. usage واقعی همچنان تسویه می‌شود و overshoot حذف نمی‌شود؛ این حاشیه تضمین یکسان بودن قالب همهٔ providerها نیست.
- rejection صریح native حداکثر یک downgrade به plan پشتیبانی‌شده دارد. outage، 401 یا 429 به عنوان عدم پشتیبانی native تلقی نمی‌شوند. retry، repair و downgrade از بودجهٔ مشترک همان task/run هستند.
- planner پس از خروجی بریده می‌تواند به برنامهٔ کوتاه‌تر JSON پشتیبانی‌شده برود؛ همان native prompt بدون تغییر تکرار نمی‌شود. سقف خروجی observed به‌صورت حدسی افزایش نمی‌یابد.
- repair در system اصلی ادغام می‌شود؛ درخواست همواره system سپس user دارد و system تازه بعد از user اضافه نمی‌شود.
- capability binding اولیه ثابت می‌ماند و نوع واقعی هر تلاش، شامل downgrade، جدا ثبت می‌شود.

migration additive با شناسهٔ `agentic-model-protocol-v1` ستون nullable Protocol را به جدول canonical ModelAttempts اضافه می‌کند. مقدارهای مجاز NativeTools و ValidatedPlan هستند؛ تلاش‌های تاریخی null می‌مانند و پروتکل جعلی برای آن‌ها ساخته نمی‌شود. حذف Review همین داده‌ها را با transaction موجود پاک می‌کند.

## planner ناموجود و Legacy

planner بدون native و plan قابل استفاده، پیش از اجرای فرزندان `PlannerProtocolUnavailableException` می‌دهد. façade فقط همین وضعیت مشخص را به Legacy می‌برد، علت `PlannerProtocolUnsupported` را در ReviewResult و snapshot/event اجرا ثبت می‌کند و انتخاب frozen انتشار را حفظ می‌کند. خطای مجوز، outage یا شکست عمومی ایجنت به fallback نامشخص تبدیل نمی‌شود. با وجود نتایج فرزندان، نبود capability تازه باعث بازنویسی آن‌ها و شروع مجدد Legacy نمی‌شود.

موتور کامل و UI Agentic هنوز در مرحله‌های بعد متصل می‌شوند؛ این مرحله service/adapter و مسیر fallback façade را تحویل می‌دهد و معادل تأیید انتشار یا پایان Change نیست.

## آزمون قابل اجرا

```powershell
powershell -NoProfile -File tools/Test-AgenticFoundation.ps1 -Suite ModelProtocol
```

suite SQL الزامی دارد و Skip را قبول نمی‌کند. provider بومی با max_completion_tokens و provider JSON با max_tokens، هر دو تحقیق چندمرحله‌ای و کشف caller خارج از Diff را انجام می‌دهند. Native planner بدون plan متنی هم پس از نتیجهٔ فرزند بازبرنامه‌ریزی می‌کند. native rejection، fallback در بودجهٔ کوچک، نام نامجاز، چند call، جعل نتیجه و Legacy با حفظ publication opt-out آزمون می‌شوند.

اعتبارسنجی نهایی: ۳۰۲ آزمون مجموعهٔ کامل با SQL الزامی، صفر failure و صفر Skip؛ suite اختصاصی ModelProtocol نیز ۱۵ آزمون موفق و صفر Skip داشت. build بدون warning/error بود. سقف context اعلام‌شده و سقف حاصل از مشاهده، هر دو با افزودن حاشیهٔ قالب ثابت می‌مانند؛ آزمون جدا این شرط را کنترل می‌کند.

آزمون زنده با `--TestOrchestrator <ReviewId>` از اتصال پیش‌فرض ذخیره‌شده و فقط متن مصنوعی استفاده می‌کند؛ source control و publication صفر هستند. diagnostic، protocol، error kind، reserved/input/output واقعی یا null را چاپ می‌کند؛ payload خام و reasoning چاپ نمی‌شود. اجرای موقت پس از آزمون پاک و گزارش DMP اصلی مقایسه می‌شود. موفقیت offline جای gate زنده نیست.

اجرای زندهٔ نهایی در ۱۵ اکتبر ۲۰۲۶، دو پاسخ HTTP 200 داشت: NativeTools با رزرو ۴۷۶۰ و مصرف واقعی ۳۳۹۸ ورودی + ۱۰۲۴ خروجی، سپس ValidatedPlan با رزرو ۴۳۹۷ و مصرف ۳۱۰۵ + ۱۰۲۴. overshoot رزرو پیشین تکرار نشد؛ هر دو پاسخ TruncatedOutput بودند و بازبرنامه‌ریزی کامل تأیید نشد. سقف observed خروجی همان ۱۰۲۴ باقی ماند. source control و انتشار صفر، اجرای موقت حذف‌شده و گزارش DMP اصلی بدون تغییر بودند. اتصال زندهٔ فعلی برای چرخهٔ کامل planner هنوز gate موفق ندارد و موفقیت این مرحله به معنی آماده‌بودن ریویوی کامل محصول نیست.
