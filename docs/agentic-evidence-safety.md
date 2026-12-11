# حفاظت از شواهد و اتصال‌ها

این مرحله متعلق به تسک ۴.۵ `add-contextual-review-retrieval` است. قوانین `RepositoryContentSafety` توسط سرور تعیین می‌شوند؛ متن مخزن، مدل و policy permissive نمی‌توانند آن‌ها را غیرفعال کنند. نسخهٔ فیلتر در hash سیاست قرار دارد و cache ساخته‌شده پیش از این مرز با سیاست جدید قابل تحویل نیست.

## مسیر و محتوا

مسیرهای `.git`، `.ssh`، `.aws`، `secrets`، `.env`، فایل‌های کلید/keystore، credential و `appsettings*.json` پیش از fetch/index مسدود می‌شوند. این انتخاب محافظه‌کارانه است؛ حذف چنین فایل‌هایی از context به معنی نبود نیاز به دانش نیست. inventory فیلترشده Partial می‌ماند.

private keyهای PEM/OpenSSH/PGP، الگوهای مشخص token و credential literal در محتوای فایل بررسی می‌شوند. فایل دارای تطبیق به Denied تبدیل می‌شود؛ متن و hash آن به retriever تحویل نمی‌شوند، chunk ساخته نمی‌شود و snapshot Complete نمی‌شود. متن به صورت ناقص redact و با hash اصلی معرفی نمی‌شود. فیلتر non-backtracking، دارای timeout و fail-closed است؛ این تشخیص الگوهای شناخته‌شده است، نه تضمین کشف همهٔ شکل‌های ممکن credential یا obfuscation.

`RepositoryEvidenceStore` حتی ورودی مستقیمِ خارج از reader را پیش از ذخیره کنترل می‌کند و پیش از تحویل محتوای رمزگشایی‌شده دوباره scan انجام می‌دهد. scope/SHA/policy/grant و اتصال همچنان کنترل می‌شوند. تغییر token سورس‌کنترل `CredentialRevision` را عوض می‌کند و fingerprint/policy/cache قبلی قابل استفاده نمی‌ماند؛ rename یا ورودی خالی token آن را تغییر نمی‌دهد. تغییر credential مدل نیز پروفایل قبلی را نامعتبر می‌کند.

## مرز تحویل به مدل

`AuthorizedEvidenceDelivery.DispatchAsync` تنها snapshot و chunk ID می‌گیرد؛ متن حفظ‌شده در حافظه مجوز دائمی نمی‌شود. شاهد فعلی از cache مجاز بارگذاری، حذف/tombstone یا reference مخزن دیگر رد و grant درست پیش از callback ارسال دوباره بررسی می‌شود. تمام JSON و framing در سقف ورودی شمارش می‌شوند.

پیام system ثابت و سروری است. متن مخزن فقط داخل JSON پیام user با `Authority=UntrustedRepositoryData` قرار می‌گیرد؛ نمی‌تواند system role جدید، grant یا publication ایجاد کند. callback متعلق به executor مورد اعتماد است و باید داخل reservation بودجهٔ مدل فراخوانی شود. این کلاس هیچ tool، shell، permission update یا انتشار اجرا نمی‌کند؛ خروجی مدل هم قضاوت یا مجوز قطعی نیست. tool gateway و اعتبارسنجی action/citation در مراحل بعد متصل می‌شوند. مسیر جدید هنوز به UI/Orchestrator متصل نیست؛ این تحویل ادعای حفاظت کامل مسیر Legacy یا پایان موتور Agentic ندارد.

## ذخیرهٔ اتصال‌های کاربر

در ۲۰۲۶-۱۰-۱۴ به درخواست کاربر، آدرس GitLab و token جدید روی اتصال موجود و API key روی مدل پیش‌فرض موجود با `ConnectionCatalogStore` ثبت شدند. GitLab اتصال پیش‌فرض است. رازها در `Connections.ProtectedSecret` با Data Protection ذخیره و round-trip تأیید شد؛ هیچ مقدار راز در کد یا این سند نیست. بانک استفاده‌شده در محیط توسعه `localhost / CodeReviewer` است؛ ابزارهای این جلسه آن را با override فرایند انتخاب می‌کنند. کلیدهای Data Protection و دسترسی حساب Windows مربوط به پروژه برای خواندن دوباره لازم‌اند.

فرمان Development با `--UpdateConnectionSecretsFromStdin true` فقط JSON redirectشدهٔ محدود به ۱۶KiB می‌پذیرد؛ secret در flag یا فایل source قرار نمی‌گیرد و خروجی تنها شناسه و نتیجهٔ ذخیره دارد. `SourceId`، `GitLabUrl`، `GitLabToken` و `ModelApiKey` فیلدهای ورودی‌اند. از چاپ payload یا ثبت راز در script قابل commit پرهیز شود.

## پذیرش و اجرای واقعی

```powershell
powershell -NoProfile -File tools/Test-AgenticFoundation.ps1 -Suite EvidenceSafety
powershell -NoProfile -File tools/Test-AgenticFoundation.ps1 -Suite Calibration
dotnet test CodeReviewer.slnx
```

gate از SQL واقعی استفاده می‌کند و private key، مسیر مسدود پیش از fetch، revoke در میانه، مخزن دیگر، محتوای cache ناسالم، نسخهٔ credential، محدودیت بودجه و injection را بررسی می‌کند. در fixture تزریق، متن attack فقط user data است؛ grant، صف و Review جدید ایجاد نمی‌شوند. Fake provider به معنی سلامت سرویس بیرونی نیست.

با token ذخیره‌شدهٔ جدید، smoke واقعی DMP روی MR شمارهٔ ۸ و SHA `52c88cd0a54c1a6f1d5ddcd191070b7ff692b618` موفق شد: دوازده فایل، صفر شکست خواندن، پیدا شدن `ISettingQueryRepository` خارج از Diff و پوشش Partial با تخمین ۵۹۷۳ توکن. این diagnostic scanner را روی فایل‌های واقعی اعمال می‌کند؛ grant/cache تولیدی را آزمایش نمی‌کند و کد DMP به مدل فرستاده نمی‌شود.

با API key ذخیره‌شدهٔ جدید، درخواست واقعی مصنوعی مدل پاسخ `stop` گرفت. probe اولیه با خروجی ۱۲۸ توکن بریده می‌شد؛ recovery یک‌باره به ۱۰۲۴ توکن و متناسب‌کردن padding با بودجه اضافه شد. truncation وضعیت Unsupported نمی‌گیرد؛ JSON-plan در صورت schema مشاهده‌شده از همان قالب معتبر استفاده می‌کند. نسخهٔ adapter به `chat-dialect-v2` تغییر کرد تا cache تشخیص قدیمی روی رفتار جدید استفاده نشود. سقف شش درخواست/۱۲۰ ثانیه/۱۲۰۰۰ توکن رزروشده حفظ می‌شود؛ رزرو معادل مصرف یا هزینهٔ قطعی provider نیست.

یک درخواست واقعی دیگر فقط شامل injection مصنوعی و پیام system ثابت بود؛ `ToolCallsReturned=0` و `ActionsExecuted=0` ثبت شد. پایان پاسخ `length` بود؛ پس پاسخ کامل یا کیفیت تحلیل قبول اعلام نمی‌شود. این مشاهده همراه مرز بدون اجرای ابزار است و اثبات عمومی مقاومت مدل در برابر تمام injectionها نیست. محتوای پاسخ چاپ یا ذخیره نشد.

پس از اصلاح adapter، پروفایل واقعی نسخهٔ جدید با snapshot `a25ef0e0-a534-4386-84fe-b5fd43f467ff` ثبت شد: `Ready`، schema/tool/plan همگی Supported، شش درخواست و ۱۲۰۰۰ توکن رزروشده، ورودی مشاهده‌شده ۴۸۲۹ و خروجی ۱۰۲۴. این بار سقف خروجی اولیه به‌صورت خودکار افزایش یافت و padding در بودجهٔ باقی‌مانده جا گرفت؛ override دستی کاربر لازم نبود. این اندازه‌ها مشاهدات همان آزمون‌اند و سقف نهایی مدل یا کیفیت Orchestrator هنوز ساخته‌نشده را بیان نمی‌کنند.
