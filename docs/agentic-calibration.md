# تشخیص خودکار توان مدل و بودجه

این بخش مرحلهٔ سوم `add-contextual-review-retrieval` است. Orchestrator، retrieval، حافظه و tuning کیفیت هنوز در مراحل بعد هستند. مسیر پیش‌فرض Legacy حفظ شده؛ مسیر دارای `ReviewProfile.EngineMode=Agentic` و feature flag فعال `ReviewEngine:Agentic:Enabled` از runtime تشخیص توان استفاده می‌کند، حتی اگر façade نبود Orchestrator را با fallback گزارش کند. خاموش بودن flag هیچ probe یا رزرو جدید Agentic در Review ایجاد نمی‌کند. UI انتخاب سادهٔ Agentic در مرحلهٔ ۱۱ تکمیل می‌شود.

## اتصال تا اولین اجرا

ثبت یا تغییر کلید اتصال، `CredentialRevision` تصادفی جدید ایجاد می‌کند. نام نمایشی یا ذخیرهٔ مجدد با کلید خالی نسخهٔ قبلی را حفظ می‌کند. fingerprint به ConnectionId، provider، endpoint، model، credential revision و adapter revision وابسته است؛ کلید API یا hash آن در fingerprint، snapshot و رویداد قرار نمی‌گیرد.

در اولین استفادهٔ Agentic از اتصال فعال، calibration خودکار انجام می‌شود. نتیجهٔ معتبر ۲۴ ساعت cache می‌شود؛ تغییر هویت، expiry یا خطای capability/context، cache را نامعتبر می‌کند. snapshot توان هر اتصال در اجرای جاری freeze می‌شود؛ تغییر توان، اجرای قبلی و checkpoint موفق را بازنویسی نمی‌کند. قطع سرویس cache کوتاه یک‌دقیقه‌ای `Unavailable` دارد. نقش‌ها فقط از مجموعهٔ اتصال‌های فعال و مجاز ورودی resolver انتخاب می‌شوند؛ planner نیازمند tool support آزموده‌شده یا plan JSON معتبر است. ادغام scheduler نقش‌ها در مرحلهٔ ۶ انجام می‌شود.

probe فقط متن مصنوعی ثابت دارد: پاسخ plain، پاسخ schema، فراخوانی tool بدون اجرای تابع، plan JSON و ورودی بزرگ‌تر. سقف مجموع ۶ درخواست، ۱۲۰ ثانیه و ۱۲۰۰۰ توکن رزروشده است؛ هر تلاش حداکثر ۲۰ ثانیه. retry کور انجام نمی‌شود. رد صریح پارامتر اول فقط یک آزمون `max_completion_tokens` را به جای `max_tokens` مجاز می‌کند. 401، 429، timeout و 503 عدم پشتیبانی مدل محسوب نمی‌شوند. Budget ناکافی به Unknown می‌رسد.

قفل SQL برای probe بین میزبان‌ها مشترک است؛ اتصال نگهدارندهٔ قفل به pool برنمی‌گردد. probe منتظر slotهای درحال اجرا می‌ماند و dispatch جدید در همان endpoint تا پایان probe متوقف است. deadline زمان انتظار قفل را هم شامل می‌شود.

## معنی توان و محدودیت‌ها

`ObservedInputTokens` و `ObservedOutputTokens` پاکت ورودی/پارامتر خروجی پذیرفته‌شده در آزمون‌اند، نه context window واقعی، طول خروجی تولیدشده یا کیفیت ریویو. adapter فعلی metadata معتبر برای سقف حقیقی مدل ندارد؛ declared limits برابر null می‌مانند. tokenizer اختصاصی موجود نیست؛ هر بایت UTF8 یک token برآورد می‌شود، همراه framing و safety reserve. این روش عمداً محافظه‌کارانه است و قیمت پولی محاسبه نمی‌کند. shared reasoning در همان output budget است؛ reasoning جدا فقط برای adapter دارای semantics صریح آن حساب می‌شود.

قبل از ارسال، system، prompt، schema، tools، history و evidence در سقف ورودی/خروجی/context بررسی می‌شوند. Diff روی مرز ردیف‌های برچسب‌دار کوچک می‌شود؛ حداکثر ۲۰ بخش خودکار برای هر فایل وجود دارد. ردیف تک‌خطی بسیار بزرگ یا مقدمهٔ اجباری بزرگ‌تر از پاکت، بررسی ناقص می‌دهد؛ دادهٔ لازم بی‌صدا حذف نمی‌شود. packer زمینهٔ اختیاری، حذف section را با `Partial` و تعداد بخش حذف‌شده برمی‌گرداند؛ ادغام retrieval در مرحلهٔ ۴ از این قرارداد استفاده می‌کند.

## رزرو و حساب مصرف

هر RPC واقعی از جمله retry، repair ساختار و fallback رزرو مستقل SQL دارد. سقف پیش‌فرض run برابر ۴۰ درخواست، ۱۲۰۰۰۰ token و ۳۰ دقیقه از آغاز Review است؛ مهلت کم‌تر پروفایل و deadline مستقل task رعایت می‌شوند. زمان انتظار/ calibration نیز از زمان run جدا نمی‌شود. مهلت RPC به زمان باقی‌مانده کاهش می‌یابد و پس از deadline رزرو جدید رد می‌شود. سقف‌ها پس از اولین رزرو ثابت می‌مانند. concurrency مشترک هر endpoint فعلاً یک است و تمام مدل‌ها/roleهای دارای همان endpoint آن را رعایت می‌کنند.

usage کامل معتبر، رزرو را reconcile می‌کند؛ usage ناقص، timeout یا crash تمام رزرو را مصرف‌شده حساب می‌کند. انقضای slot هزینه یا تعداد درخواست را برنمی‌گرداند. settlement تکراری دوباره حساب نمی‌کند. اگر provider مصرف بیش از رزرو گزارش کند، عدد کامل در reservation حفظ و dispatch بعدی مسدود می‌شود. سقف برنامه تضمین توقف محاسبه یا هزینهٔ provider نیست. حذف Review پایانی، ledger مخصوص آن را اتمی پاک می‌کند ولی cache توان اتصال باقی می‌ماند.

## آزمون آفلاین

adapter فعلی `chat-dialect-v2` است. اگر probe اولیه با سقف ۱۲۸ توکن به `length` برسد، یک تلاش با سقف ۱۰۲۴ در همان بودجه انجام می‌شود؛ تکرار truncation Unknown می‌ماند. padding با ظرفیت باقی‌ماندهٔ probe تنظیم می‌شود. در صورت schema مشاهده‌شده، آزمون برنامهٔ JSON از schema همان Action استفاده می‌کند. این تغییر پس از آزمون واقعی کلید جدید در ۲۰۲۶-۱۰-۱۴ اضافه شد؛ [نتیجه و مرز حفاظت](agentic-evidence-safety.md).

```powershell
powershell -NoProfile -File tools/Test-AgenticFoundation.ps1 -Suite Calibration
powershell -NoProfile -File tools/Test-AgenticFoundation.ps1 -Suite All
dotnet test CodeReviewer.slnx
```

SQL Server واقعی و fixtureهای دیتابیس موقت لازم‌اند؛ فقدان SQL یا Skip تست ضروری gate را رد می‌کند. fake HTTP از SDK واقعی عبور می‌کند و dialect، tool/schema، سقف probe، timeout، credential rotation، freeze/resume، packing دو مدل، race رزرو، usage نامعلوم و عدم انتشار را می‌آزماید. هیچ endpoint بیرونی در این آزمون‌ها فراخوانی نمی‌شود.

## آزمون زنده با انتخاب صریح

این دستور فقط در Development اجرا می‌شود؛ اتصال پیش‌فرض مدل باید فعال باشد. فقط probe مصنوعی می‌فرستد و گزارش/patch منتشر نمی‌کند. SQL و Data Protection باید مانند اپلیکیشن تنظیم شده باشند. این کار ممکن است هزینهٔ سرویس مدل داشته باشد.

```powershell
dotnet run --project src/CodeReviewer.Web --no-build --launch-profile http -- --CalibrateDefaultModel true --ReprofileModel true
```

خروجی فقط شناسهٔ snapshot، وضعیت و metadata توان/بودجه دارد؛ body پاسخ یا اطلاعات ورود چاپ نمی‌شود. `ReprofileModel` اختیاری است و cache را پیش از آزمون نامعتبر می‌کند. موفقیت fake provider به معنی سلامت endpoint واقعی نیست.

در ۲۰۲۶-۱۰-۱۴، پس از درخواست کاربر برای آزمون واقعی، اتصال پیش‌فرض ذخیره‌شده با SQL محلی و فرمان بالا آزموده شد: پنج درخواست مصنوعی HTTP 200 گرفتند؛ `ProbeState=Ready`، `Tools=Supported`، `Schema=Unsupported`، `Plan=Unsupported`، `Protocol=NativeTools` و `TokenParameter=MaxTokens` ثبت شدند. رزرو کل probe برابر ۱۱۴۰۱ توکن و مرز ورودی/خروجی مشاهده‌شده ۸۳۳۵/۱۰۲۴ بود. رزرو کل معادل مصرف واقعی یا مبلغ پرداختی نیست؛ مرز مشاهده‌شده هم سقف قطعی مدل نیست. Snapshot آزمون `530f796d-7f97-49e9-a3a1-0a2dfd933564` است. هیچ کد مخزن به مدل فرستاده نشد و worker یا انتشار شروع نشد. این نتیجهٔ یک اجرای زنده است و کیفیت ریویو یا سلامت دائمی سرویس را تأیید نمی‌کند.
