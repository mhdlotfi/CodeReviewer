# Spec Delta

## Purpose

این قابلیت ریویوی Agentic تطبیقی را با مدل Orchestrator، ساب‌ایجنت‌های ابزارمحور و شواهد نسخه‌دار فراهم می‌کند؛ سامانه توان مدل‌ها و رفتار خود را ارزیابی، از سابقهٔ معتبر استفاده و راه‌حل، کد جایگزین و patch قابل اعتبارسنجی تولید می‌کند، بدون نیاز به تنظیم فنی روزمرهٔ هر مدل توسط کاربر.

## ADDED Requirements

### Requirement: R01 سازگاری و فعال‌سازی تدریجی

سیستم SHALL مسیر Legacy، خواندن گزارش‌های تاریخی، snapshot پروفایل و انتخاب انتشار موجود را حفظ کند. حالت Agentic SHALL با یک انتخاب ساده قابل فعال‌سازی باشد و پس از ثبت اتصال مجاز، به ورود دستی اندازهٔ chunk، concurrency، timeout یا prompt برای هر مدل وابسته نباشد. خاموش‌کردن Agentic SHALL مسیر Legacy را قابل استفاده نگه دارد.

#### Scenario: تاریخچه و حالت قبلی
- **WHEN** migration روی دیتابیس دارای Reviewهای قدیمی اجرا و Agentic غیرفعال می‌شود
- **THEN** گزارش، پروفایل و نتایج قبلی بدون بازنویسی خوانده می‌شوند و Review Legacy اجرا می‌شود

#### Scenario: شروع بدون تنظیم فنی
- **WHEN** کاربر مجاز یک اتصال فعال انتخاب و اولین Review Agentic را آغاز می‌کند
- **THEN** سامانه calibration و تنظیمات پایه را خودکار اعمال می‌کند و در نبود capability یا زیرساخت، علت و fallback را صریح نشان می‌دهد

### Requirement: R02 شناخت خودکار توان مدل

سیستم SHALL قابلیت‌های declared، observed و unknown هر endpoint/provider/model را با probe مصنوعی محدود و مشاهدات واقعی تفکیک کند. schema، tool protocol، token parameter، latency و پاکت ورودی/خروجی قابل استفاده SHALL نسخه‌دار و قابل ردیابی باشند؛ failure زیرساخت SHALL با عدم پشتیبانی مدل اشتباه نشود.

#### Scenario: دو مدل ناهمگون
- **WHEN** دو اتصال با سقف و پشتیبانی schema/tool متفاوت ثبت می‌شوند
- **THEN** سامانه پروفایل توان مجزا می‌سازد و وظایف را با تنظیمات سازگار و بدون کانفیگ دستی اجرا می‌کند

#### Scenario: سرویس موقتاً قطع
- **WHEN** probe با timeout یا 503 مواجه می‌شود
- **THEN** قابلیت به صورت Unavailable یا Unknown ثبت می‌شود و Unsupported قطعی اعلام نمی‌شود

### Requirement: R03 تازگی پروفایل توان و انتخاب مدل

سیستم SHALL با تغییر اتصال، مدل، credential revision یا خطای ناسازگاری و پس از expiry، توان مدل را دوباره ارزیابی کند. هر اجرا SHALL نسخهٔ توان و علت انتخاب مدل هر نقش را نگه دارد و fallback فقط به اتصال فعال و مجاز با بودجهٔ سازگار انجام شود.

#### Scenario: تغییر مدل پشت اتصال
- **WHEN** fingerprint اتصال یا مدل تغییر می‌کند
- **THEN** cache توان قبلی برای ارسال جدید استفاده نمی‌شود و calibration مجدد محدود اجرا می‌شود

#### Scenario: فقط یک مدل موجود
- **WHEN** یک اتصال مجاز برای planner و reviewer قابل استفاده است
- **THEN** همان مدل می‌تواند نقش‌های متفاوت را اجرا کند و نبود مدل دوم مانع شروع نیست

### Requirement: R04 بودجهٔ توکن و ظرفیت ناهمگون

سیستم SHALL همهٔ اجزای ورودی، خروجی و استدلال طبق semantics سرویس را در بودجه حساب کند و سقف‌های درخواست، ایجنت و کل Review و concurrency هر endpoint را به‌صورت اتمی اعمال کند. usage نامعلوم SHALL به‌صورت محافظه‌کارانه حساب شود؛ شمارش تقریبی و هزینهٔ monetary فاقد tariff SHALL قطعی معرفی نشوند.

#### Scenario: schema و context با هم از سقف عبور می‌کنند
- **WHEN** مجموع prompt، history، schema/tools، evidence و خروجی رزروشده از سقف مدل بیشتر است
- **THEN** درخواست ارسال نمی‌شود تا ورودی کوچک یا وظیفه تقسیم شود و حذف شواهد ضروری در پوشش ثبت می‌شود

#### Scenario: چند ایجنت یک endpoint
- **WHEN** چند ایجنت هم‌زمان درخواست بودجه و ظرفیت آخر endpoint را رزرو می‌کنند
- **THEN** ظرفیت و بودجه بیش از سقف تخصیص نمی‌یابند و تلاش مجدد یا fallback نیز از همان بودجه مصرف می‌کند

### Requirement: R05 اجرای پایدار و ادامهٔ مستقل وظایف

سیستم SHALL برنامه، وظایف، dependencies، تلاش‌ها و نتایج پذیرفته‌شده را checkpoint کند و پس از restart فقط کارهای ناتمام را ادامه دهد. completion و side effect SHALL idempotent باشند؛ lease worker زنده نباید با startup میزبان دیگر پس گرفته شود. exactly-once هزینهٔ سرویس بیرونی SHALL ادعا نشود.

#### Scenario: قطع بعد از نتیجهٔ ذخیره‌شده
- **WHEN** میزبان پس از ذخیرهٔ نتیجهٔ یک step و قبل از پایان task قطع می‌شود
- **THEN** resume آن step موفق را دوباره به مدل نمی‌فرستد و نتیجهٔ نهایی دوگانه نمی‌سازد

#### Scenario: دو worker و lease منقضی
- **WHEN** worker دوم در حالی شروع می‌شود که task اول lease معتبر دارد و سپس lease اول واقعاً منقضی می‌شود
- **THEN** فقط پس از انقضا task قابل claim است و نتیجهٔ دیررس مالک قبلی رد می‌شود

### Requirement: R06 بازیابی خطا بر اساس نوع شکست

سیستم SHALL خطاهای permanent، transient، capability، input-too-large، invalid schema و truncated output را تفکیک و recovery محدود متناسب اعمال کند. retry SHALL deadline، cancellation و Retry-After معتبر را رعایت کند؛ repair/fallback SHALL نامحدود نباشند. شکست یک step SHALL ادامهٔ task مستقل دیگر را متوقف نکند.

#### Scenario: محدودیت نرخ و خطای دسترسی
- **WHEN** یک endpoint پاسخ 429 با Retry-After و endpoint دیگر 401 می‌دهد
- **THEN** اولی در بودجه پس از فاصلهٔ معتبر تکرار و دومی بدون retry کور با علت قابل اقدام متوقف می‌شود

#### Scenario: خروجی بریده یا ساختار نامعتبر
- **WHEN** پاسخ length یا JSON/schema نامعتبر دریافت می‌شود
- **THEN** سامانه repack یا repair/fallback محدود را اجرا می‌کند و در شکست نهایی فقط وظیفهٔ مربوط را ناقص می‌گذارد

### Requirement: R07 لغو و تغییر نسخه

سیستم SHALL لغو کاربر، انقضای مهلت و از دست رفتن lease را به همهٔ taskهای فرزند و ابزارها منتقل و نتایج دیررس را نپذیرد. تغییر Head SHALL اجرای قدیمی و patch را Stale کند؛ ادامه روی SHA جدید اجرای مستقل است.

#### Scenario: لغو حین تحقیق
- **WHEN** کاربر Review دارای چند task فعال را لغو می‌کند
- **THEN** dispatch جدید متوقف، taskها لغو و نتایج معتبر قبلی با وضعیت ناقص حفظ می‌شوند

#### Scenario: push در زمان Review
- **WHEN** Head MR پیش از نهایی‌سازی یا انتشار تغییر می‌کند
- **THEN** نتیجه به عنوان Review نسخهٔ جدید ارائه نمی‌شود، patch منقضی و انتشار ناسازگار رد می‌شود

### Requirement: R08 بازیابی مقید به Snapshot

سیستم SHALL کد، تعریف‌ها، callerها، interfaceها، تست‌ها و اسناد مرتبط را فقط از head/base مجاز همان مخزن با مسیر، بازهٔ خطوط، SHA، content hash و منشأ بازیابی کند. خروجی SHALL bounded و deduplicated باشد؛ نبود context SHALL به عدم قطعیت صریح تبدیل شود.

#### Scenario: ایراد بین دو فایل
- **WHEN** fixture شامل تغییر caller و قرارداد متفاوت در فایل مرتبط خارج از Diff است
- **THEN** تحقیق شواهد هر دو فایل در SHA درست را به یافته مرتبط می‌کند و فقط Diff را به عنوان بررسی کامل معرفی نمی‌کند

#### Scenario: حذف کد و مقایسهٔ base
- **WHEN** تغییر شامل حذف guard است و شاهد فقط در base وجود دارد
- **THEN** منبع base از head تفکیک و یافتهٔ deletion در گزارش قابل ردیابی است؛ anchor inline نامعتبر ساخته نمی‌شود

### Requirement: R09 تازگی Index و منابع اختیاری

سیستم SHALL refresh/index/cache را به scope، SHA و policy version مقید، idempotent و حذف/تغییر فایل را اعمال کند. lexical/on-demand SHALL مسیر پایهٔ عملیاتی باشد؛ نبود Roslyn، Work Item یا semantic SHALL Review پایه را متوقف نکند. semantic/hybrid و embedding بیرونی SHALL تنها پس از gate و مجوز مربوط فعال شوند.

#### Scenario: refresh تکراری و فایل حذف‌شده
- **WHEN** refresh همان snapshot دوباره اجرا و فایل در snapshot بعدی حذف می‌شود
- **THEN** chunk دوگانه ایجاد نمی‌شود و فایل حذف‌شده به عنوان شاهد نسخهٔ جدید برنمی‌گردد

#### Scenario: adapter اختیاری موجود نیست
- **WHEN** سرویس semantic یا Roslyn در دسترس نیست
- **THEN** بازیابی lexical یا on-demand ادامه می‌یابد و پوشش و نوع تحلیل واقعی گزارش می‌شود

### Requirement: R10 مرز دسترسی و محتوای حساس

سیستم SHALL مجوز و policy را قبل fetch/index و دوباره پیش از tool/memory/model delivery کنترل کند. secret، فایل حساس، مسیر خارج مخزن و شاهد مخزن دیگر SHALL وارد prompt/index/embedding نشوند. revocation SHALL در اجرای جاری مؤثر باشد؛ raw code/prompt/response/credential SHALL در log و telemetry ثبت نشوند.

#### Scenario: تلاش عبور از مرز
- **WHEN** ابزار به مسیر traversal، SHA نامجاز، private key یا مخزن فاقد grant درخواست می‌دهد
- **THEN** درخواست قبل تحویل محتوا رد، محتوا در prompt غایب و تنها metadata امن ثبت می‌شود

#### Scenario: دسترسی در میانه لغو می‌شود
- **WHEN** grant کاربر بعد از آغاز Review حذف می‌شود
- **THEN** ارسال‌های بعدی محتوا و بازیابی cache/history متوقف می‌شوند و snapshot اولیه مجوز دائمی محسوب نمی‌شود

### Requirement: R11 شناخت معتبر بیزینس

سیستم SHALL معماری، مرزها، featureها، سناریوها، معیار پذیرش و استثناهای ثبت‌شده را با منبع و نسخه در تحقیق استفاده کند. قواعد استخراج‌شده از کد/مدل/سوابق SHALL hypothesis بمانند مگر authority معتبر آن‌ها را تأیید کند. نبود یا تعارض قواعد SHALL پرسش مشخص و محدودیت پوشش بسازد، نه قاعدهٔ قطعی اختراعی.

#### Scenario: سناریو و قاعدهٔ ثبت‌شده
- **WHEN** context دارای سناریو و قاعدهٔ مصوب مرتبط با فایل تغییرکرده است
- **THEN** ایجنت بیزینس هر دو را دریافت و یافته را به RuleId/نسخه و شاهد فعلی متصل می‌کند

#### Scenario: قاعدهٔ نامعلوم یا متعارض
- **WHEN** دو تصمیم دارای authority معتبر تعارض دارند یا رفتار مورد نیاز مستند نشده است
- **THEN** سامانه نیاز به دانش را با سؤال و scope مشخص گزارش و از تأیید خودکار قاعده خودداری می‌کند

### Requirement: R12 برنامه‌ریزی واقعی توسط Orchestrator

سیستم SHALL مدل Orchestrator را برای برنامه‌ریزی و بازبرنامه‌ریزی تحقیق بر اساس MR و نتیجهٔ taskها به کار گیرد. actionهای مدل SHALL پیش از اجرا با schema، مجوز، dependency، novelty و budget بررسی شوند. اجرای fan-out ثابت SHALL به تنهایی به عنوان تصمیم Agentic معرفی نشود.

#### Scenario: تحقیق مرحلهٔ دوم
- **WHEN** ایجنت اولیه احتمال نقض قرارداد با شواهد ناکافی برمی‌گرداند
- **THEN** Orchestrator task تحقیق caller یا verification می‌سازد و نتیجهٔ آن بر تصمیم نهایی اثر می‌گذارد

#### Scenario: plan غیرمعتبر
- **WHEN** مدل plan با dependency چرخه‌دار، tool نامجاز یا هدف تکراری می‌دهد
- **THEN** سامانه plan را اجرا نمی‌کند و اصلاح محدود یا پایان ناقص با علت ثبت می‌شود

### Requirement: R13 ساب‌ایجنت‌های تخصصی و ابزارمحور

سیستم SHALL نقش‌های شناخت کد، ریویوی تخصصی، راستی‌آزمایی و اصلاح را با وظیفه، شواهد، مدل و بودجهٔ مستقل اجرا کند. فرزند SHALL فقط در عمق و تعداد مجاز ساخته شود. native tool و protocol برنامهٔ ساختاریافته SHALL مطابق capability انتخاب و نوع واقعی آن گزارش شود.

#### Scenario: مدل فاقد native tool
- **WHEN** مدل خروجی برنامهٔ ساختاریافته معتبر می‌دهد ولی tool calling بومی ندارد
- **THEN** gateway برنامهٔ validated را اجرا و نتیجه را برای تحقیق بعدی برمی‌گرداند و پشتیبانی native ادعا نمی‌شود

#### Scenario: تخصص و مدل متفاوت
- **WHEN** تغییر به امنیت و بیزینس مرتبط و دو مدل مجاز مناسب موجودند
- **THEN** Orchestrator می‌تواند نقش‌ها را با مدل و context budget جدا اجرا کند و result فشردهٔ دارای ارجاع شاهد بگیرد

### Requirement: R14 تحقیق و جمع‌بندی bounded

سیستم SHALL loop تحقیق، tool call، task، depth، retry و اصلاح را با سقف enforce‌شده متوقف کند و transcript کامل را بی‌حد به planner منتقل نکند. taskهای required ناموفق و context حذف‌شده SHALL در coverage منعکس شوند؛ نبود یافته SHALL معادل کامل‌بودن یا تأیید انتشار نباشد.

#### Scenario: حلقهٔ تکراری مدل
- **WHEN** planner هدفی بدون شاهد تازه تکرار یا سقف task/tool/token را مصرف می‌کند
- **THEN** dispatch متوقف و وضعیت BudgetExceeded یا Incomplete با یافته‌های معتبر قبلی ارائه می‌شود

#### Scenario: حوزهٔ ناموفق
- **WHEN** correctness کامل ولی task امنیت شکست خورده است
- **THEN** گزارش پوشش امنیت را ناقص نشان می‌دهد و check کامل موفق برای کل Review صادر نمی‌شود

### Requirement: R15 راستی‌آزمایی و اختلاف یافته‌ها

سیستم SHALL پیش از تأیید یافته، ادعا، precondition، استناد و اثر تغییر را بررسی کند؛ quote معتبر به‌تنهایی اثبات defect نیست. یافته‌های تکراری SHALL ادغام محافظه‌کارانه و اختلاف ایجنت‌ها SHALL حفظ و بررسی شوند. یافتهٔ بدون شاهد معتبر SHALL Verified معرفی نشود.

#### Scenario: استناد جعلی و توافق دو مدل
- **WHEN** دو ایجنت با یک استناد ناموجود به ایراد مشترک رأی می‌دهند
- **THEN** توافق مدل‌ها استناد را معتبر نمی‌کند و یافته رد یا NeedsHumanReview می‌شود

#### Scenario: caller شرط ایمنی دارد
- **WHEN** verifier نشان می‌دهد precondition ایراد پیشنهادی با قرارداد caller سازگار نیست
- **THEN** فرضیه رد و دلیل با شواهد ثبت می‌شود و به یافتهٔ قطعی تبدیل نمی‌شود

### Requirement: R16 حافظهٔ دارای منشأ و اعتبار

سیستم SHALL از سوابق مرتبط شامل یافته، feedback، تصمیم بیزینسی، نتیجهٔ تست و repair استفاده کند و trust، source، version و supersession را حفظ کند. خروجی مدل قدیمی، agreement یا سکوت کاربر SHALL تأیید محسوب نشوند. Useful SHALL از Valid تفکیک شود.

#### Scenario: گزارش قدیمی بدون قضاوت
- **WHEN** Review تاریخی بدون feedback در حافظه وارد می‌شود
- **THEN** به عنوان UnverifiedHistorical یا hypothesis بازیابی می‌شود و قاعده یا یافتهٔ تأییدشده تلقی نمی‌شود

#### Scenario: feedback بعدی
- **WHEN** actor مجاز یک یافته را FalsePositive و سپس با دلیل نسخهٔ قضاوت جدید ثبت می‌کند
- **THEN** سابقهٔ append-only و provenance حفظ و current judgment قابل تشخیص است؛ گزارش تاریخی بازنویسی نمی‌شود

### Requirement: R17 بازاعتبارسنجی حافظه در کد فعلی

سیستم SHALL شواهد و قواعد سابق را هنگام استفاده در Review جدید از نظر مجوز، scope، version، hash و precondition بازاعتبارسنجی کند. rejection قدیمی SHALL بدون بررسی تغییر شرایط، یافتهٔ جدید را suppress نکند؛ دادهٔ revoked/deleted SHALL بازیابی نشود.

#### Scenario: ایراد قبلی اصلاح شده
- **WHEN** حافظه ایراد معتبر در SHA قدیمی دارد ولی guard اکنون اضافه شده است
- **THEN** تحقیق کد جدید را می‌خواند و ایراد قدیمی را بدون شاهد تازه تکرار نمی‌کند

#### Scenario: شرایط false positive عوض شده
- **WHEN** فرضیه قبلاً به دلیل guard caller رد شده ولی guard در نسخهٔ جدید حذف شده است
- **THEN** rejection قدیمی مانع تحقیق و یافتن ایراد جدید نمی‌شود

### Requirement: R18 بررسی رفتار خود سامانه

سیستم SHALL پس از هر اجرا، خطا، retry، latency، usage، پوشش، taskهای تکراری، grounding و outcome اصلاح را ارزیابی کند. متریک ابزار و قضاوت مستقل SHALL از critique مدل جدا باشند؛ critique بدون شاهد SHALL فقط پیشنهاد تغییر بسازد. شکست زیرساخت SHALL به عنوان ضعف قطعی کیفیت مدل حساب نشود.

#### Scenario: درخواست‌های تکراری و timeout
- **WHEN** یک اجرا دارای retry زیاد و تحقیق تکراری است
- **THEN** assessment دلیل قابل ردیابی و candidate محدود برای کاهش بار یا تغییر تحقیق می‌سازد، بدون اعلام بهبود اثبات‌نشده

#### Scenario: خودارزیابی مثبت بدون مرجع
- **WHEN** مدل خروجی خود را صحیح اعلام می‌کند ولی feedback/oracle موجود نیست
- **THEN** کیفیت Unknown باقی می‌ماند و امتیاز خود مدل به label ارزیابی تبدیل نمی‌شود

### Requirement: R19 تولید راه‌حل و کد جایگزین

سیستم SHALL برای هر یافتهٔ تأییدشده، توضیح راه‌حل، کد جایگزین یا patch حداقلی، محل تغییر، فرض‌ها و تست هدفمند تولید یا علت ناتوانی را گزارش کند. patch SHALL به SHA و preimage فایل‌ها مقید باشد و تغییر نامرتبط یا تغییر قاعدهٔ بیزینسی مصوب نداشته باشد. کد ناقص SHALL ExampleOnly باشد.

#### Scenario: راه‌حل چندفایلی
- **WHEN** اصلاح یافتهٔ تأییدشده به تغییر قرارداد و caller نیاز دارد
- **THEN** patch هر دو فایل مرتبط، توضیح ضرورت و تست هدفمند دارد و از refactor نامرتبط پرهیز می‌کند

#### Scenario: دانش کافی برای جایگزینی نیست
- **WHEN** implementation یا قاعدهٔ لازم قابل دسترس نیست
- **THEN** نمونه‌کد با assumptions و نیاز به دانش یا علت نبود اصلاح نشان داده می‌شود و آمادهٔ اعمال اعلام نمی‌شود

### Requirement: R20 اعتبارسنجی patch و تعارض نسخه

سیستم SHALL قبل معرفی patch به عنوان قابل اعمال، مسیرها، preimage، syntax diff، SHA و تداخل patchها را بررسی کند. تغییر source SHALL patch را Stale کند؛ خروجی راه‌حل SHALL بدون اقدام مجزا روی شاخهٔ کاربر اعمال نشود.

#### Scenario: patch با preimage نادرست
- **WHEN** hash فایل فعلی با preimage ثبت‌شده تفاوت دارد
- **THEN** ApplyValidated داده نمی‌شود و بازتولید روی Snapshot جدید لازم است

#### Scenario: دو patch متداخل
- **WHEN** دو پیشنهاد معتبر جداگانه خطوط مشترک را ناسازگار تغییر می‌دهند
- **THEN** ترکیب آن‌ها Conflict نشان داده می‌شود و patch مجموعه بدون validation جدید معتبر اعلام نمی‌شود

### Requirement: R21 build و تست واقعی در sandbox

سیستم SHALL validation اجرایی patch را فقط در محیط ایزوله با preset مجاز، محدودیت منابع و سیاست network انجام دهد. نتیجهٔ original و patched SHALL با محیط یکسان مقایسه و infrastructure failure از defect/test failure جدا شود. عدم وجود runner SHALL عدم اجرا را صریح نشان دهد؛ ادعای مدل SHALL جای نتیجهٔ ابزار را نگیرد.

#### Scenario: بازتولید و رفع ایراد
- **WHEN** fixture دارای ایراد مشخص و patch اصلاحی در runner معتبر اجرا می‌شود
- **THEN** تست هدفمند روی original head شکست و روی patched موفق می‌شود، build و regression ثبت و مراحل واقعی validation نمایش داده می‌شوند

#### Scenario: پروژهٔ دارای اثر مخرب
- **WHEN** build fixture تلاش برای نوشتن بیرون workspace، شبکهٔ نامجاز یا process بی‌پایان دارد
- **THEN** sandbox اثر را مهار یا اجرا را قطع می‌کند و هیچ process باقی‌مانده یا اثر نامجاز در میزبان وب ایجاد نمی‌شود

#### Scenario: تست تولیدشده تنها مدرک است
- **WHEN** فقط تست ساخته‌شده توسط همان مدل پاس می‌شود و oracle بیزینسی مستقل موجود نیست
- **THEN** وضعیت تست واقعی نمایش داده می‌شود ولی درستی بیزینسی قطعی یا FullyValidated مستقل از معیار پذیرش اعلام نمی‌شود

### Requirement: R22 اصلاح محدود و نمایش صادقانهٔ راه‌حل

سیستم SHALL از failure validation برای حداکثر تعداد اصلاح مجاز استفاده کند و پس از پایان بودجه توقف کند. گزارش SHALL پیشنهاد، application، build، تست، baseline failure و عدم امکان validation را جدا نشان دهد؛ تست اجرا‌نشده SHALL pass معرفی نشود. patch SHALL قابل مشاهده و دانلود با SHA و provenance باشد.

#### Scenario: اصلاح پس از شکست build
- **WHEN** patch اول build را می‌شکند و بودجهٔ repair باقی است
- **THEN** ایجنت از diagnostics پالایش‌شده برای دور اصلاح محدود استفاده و تمام نسخه‌ها و نتیجهٔ واقعی را نگه می‌دارد

#### Scenario: runner غایب یا زبان پشتیبانی‌نشده
- **WHEN** patch قابل اعمال است ولی محیط build/test فراهم نیست
- **THEN** فقط ApplicationValidated و InfrastructureUnavailable یا UnsupportedValidation نشان داده می‌شود و test proposal با برچسب اجرا‌نشده باقی می‌ماند

### Requirement: R23 تنظیم خودکار با مرز ثابت

سیستم SHALL تنظیمات عملیاتی مجاز را بر اساس توان مدل و assessment به طور خودکار انتخاب کند. کاهش محافظه‌کارانهٔ بار SHALL از تغییر مؤثر بر کیفیت جدا باشد. tuner SHALL نتواند budget ceiling، مجوزها، قواعد تأییدشده، publication، oracle یا labels را تغییر دهد و manual override معتبر SHALL رعایت شود.

#### Scenario: بار سرویس افزایش یافته
- **WHEN** نرخ timeout/429 افزایش می‌یابد
- **THEN** سامانه بدون تنظیم دستی concurrency یا ورودی را در حدود مجاز کاهش می‌دهد و دلیل و نسخهٔ مؤثر را ثبت می‌کند

#### Scenario: پیشنهاد عبور از مرز
- **WHEN** tuner پیشنهاد افزایش سقف سازمانی، حذف تست یا تغییر قاعده برای کسب امتیاز بهتر می‌دهد
- **THEN** تغییر رد و candidate بدون تغییر حدود یا مرجع ارزیابی ثبت می‌شود

### Requirement: R24 ارزیابی مستقل و promotion کیفیت

سیستم SHALL candidateهای مؤثر بر کیفیت را با baseline روی ورودی ثابت و Dataset نسخه‌دار development/holdout دارای labels مستقل ارزیابی کند. quality، retrieval، patch correctness، completion، latency و token SHALL با sample size، unknown و نسخهٔ metric گزارش شوند. promotion SHALL به gate مشخص و canary محدود وابسته باشد؛ نبود label کافی SHALL مانع promotion باشد نه مانع Review عادی.

#### Scenario: candidate سریع ولی کم‌دقت
- **WHEN** variant توکن کمتر مصرف ولی defect مرجع بیشتری از دست می‌دهد یا patch نادرست تولید می‌کند
- **THEN** gate آن را رد می‌کند و active policy تغییر نمی‌کند

#### Scenario: دادهٔ کافی و بهبود معتبر
- **WHEN** candidate روی holdout مستقل gate تعریف‌شده را پاس می‌کند
- **THEN** تنها وارد canary bounded می‌شود و پس از outcome کافی و gate canary می‌تواند Active شود

#### Scenario: قضاوت ناکافی
- **WHEN** outcome/labels یا اندازهٔ نمونه کمتر از حد gate است
- **THEN** InsufficientEvidence ثبت، baseline ادامه و بهبود قطعی اعلام نمی‌شود

### Requirement: R25 rollback و بازتولید تنظیمات

سیستم SHALL نسخهٔ prompt/توان/policy/بودجه و دلیل promotion را freeze کند، روی اجراهای جاری تنظیم جدید اعمال نکند و با safety violation یا افت معیار gate rollback خودکار داشته باشد. candidate و canary SHALL بودجهٔ جدا و محدود داشته و حلقهٔ tuning نامحدود نسازند.

#### Scenario: پسرفت canary
- **WHEN** canary خطای امنیتی، miss critical یا افت خارج از حد مجاز نشان می‌دهد
- **THEN** dispatch جدید به baseline برمی‌گردد و علت، نسخه و evidence ارزیابی ثبت می‌شوند

#### Scenario: نبود قضاوت تا deadline
- **WHEN** مهلت exposure canary تمام و outcome کافی جمع نشده است
- **THEN** canary پایان می‌یابد، baseline فعال می‌ماند و tuning در PausedInsufficientEvidence قرار می‌گیرد

#### Scenario: Review حین promotion
- **WHEN** نسخهٔ tuning در حالی فعال می‌شود که Review قبلی Running است
- **THEN** Review جاری نسخهٔ frozen خود را حفظ و Review بعدی نسخهٔ جدید را ثبت می‌کند

### Requirement: R26 انتشار با اختیار موجود

سیستم SHALL تولید دانش، probe، evaluation، tuning و patch را از write روی MR جدا کند. انتشار گزارش SHALL فقط با opt-in ثبت‌شده و Head کنترل‌شده انجام شود؛ commit/push/merge/apply خودکار SHALL انجام نشود. محتوای مخزن، حافظه یا مدل SHALL مجوز انتشار را تغییر ندهد.

#### Scenario: تزریق دستور انتشار
- **WHEN** سند یا پاسخ ساب‌ایجنت خواهان انتشار است ولی PublishToMergeRequest=false است
- **THEN** تعداد write به MR صفر باقی می‌ماند حتی اگر patch و validation موفق باشند

#### Scenario: اجرای ارزیابی با snapshot قابل انتشار
- **WHEN** tuning/evaluation از snapshot Review دارای opt-in استفاده می‌کند
- **THEN** invariant حالت evaluation انتشار را منع و هیچ comment/status/label جدیدی ایجاد نمی‌شود

### Requirement: R27 حذف و چرخهٔ عمر دانش

سیستم SHALL retention و حذف مخزن را به index، evidence، حافظه، repair و دادهٔ tuning مشتق اعمال کند و Legal Hold را برای purge خودکار رعایت کند. حذف صریح Review پایان‌یافته SHALL وابستگی‌های همان اجرا را اتمی حذف و evidence مشتق قابل بازیابی را revoke یا پاک کند، بدون تغییر دادهٔ سایر اجراها، تنظیمات و marker انتشار مستقل.

#### Scenario: حذف یک Review دارای حافظه و patch
- **WHEN** حذف صریح Review پایان‌یافته تأیید و اجرا می‌شود
- **THEN** task/attempt/repair/evidence وابسته حذف، محتوا از حافظه غیرقابل‌بازیابی و سایر runها و تنظیمات حفظ می‌شوند؛ failure میانی کل transaction را rollback می‌کند

#### Scenario: retention تحت Legal Hold
- **WHEN** دادهٔ مخزن به موعد purge خودکار می‌رسد ولی Legal Hold دارد
- **THEN** purge خودکار انجام نمی‌شود و علت بدون افشای محتوا ثبت می‌شود

### Requirement: R28 گزارش و آزمون پذیرش قابل اجرا

سیستم SHALL در UI فارسی role/model، تحقیق، شواهد، پوشش، دانش نامعلوم، راه‌حل، diff/test و وضعیت واقعی validation و tuning را قابل مشاهده کند. تکمیل این قابلیت SHALL به آزمون‌های unit، provider contract، SQL integration، sandbox و end-to-end وابسته باشد؛ آزمون SQL/sandbox skipped SHALL قبولی acceptance محسوب نشود و نتیجهٔ offline SHALL تأیید endpoint واقعی معرفی نشود.

#### Scenario: جریان کامل با دو مدل
- **WHEN** fixture .NET با دو مدل scripted دارای budget متفاوت، ایراد cross-file و قاعدهٔ مصوب از ابتدا تا پایان اجرا می‌شود
- **THEN** planner تحقیق مرحله‌ای، حافظهٔ مرتبط، verified finding، patch، تست و گزارش فارسی تولید می‌کند؛ بودجه‌ها و publication رعایت و restart checkpoint آزموده می‌شود

#### Scenario: تشخیص و fallback قابل فهم
- **WHEN** calibration، retrieval یا runner ناموفق و حالت fallback اجرا می‌شود
- **THEN** UI علت، مرحلهٔ ناقص و نوع نتیجه را نشان می‌دهد و هیچ موفقیت یا تست ساختگی نمایش نمی‌دهد
