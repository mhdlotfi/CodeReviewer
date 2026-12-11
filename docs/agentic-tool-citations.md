# ابزارهای مقید به invocation و اعتبار استناد

این پیاده‌سازی مربوط به تسک ۴.۷ است. `ReviewToolGateway.Bind` هویت واقعی، policy، ReviewRun و lease/fence وظیفه را از host می‌گیرد. مدل فقط از reference آرگومان ثبت‌شده استفاده می‌کند؛ تغییر actor، task، scope، hash یا شناسهٔ artifact invocation دیگر رد می‌شود. root/run باید Running و head برابر snapshot باشد؛ task منقضی یا نتیجهٔ دیررس اجازهٔ ساخت شاهد ندارد.

آرگومان‌های ثبت‌شده کپی، محدود و hash می‌شوند. مسیر canonical، مسیرهای حساس، SHA head/base و سقف فایل/خواندن/بایت کنترل می‌شوند. این registry در حافظهٔ همان invocation است؛ پس از restart، host باید از checkpoint مورد اعتماد آرگومان‌ها را دوباره ثبت کند. سقف ۶۴ فراخوانیِ این binding از loop محلی جلوگیری می‌کند؛ شمارش durable کل run، scheduler و depth در تسک ۶.۵ کامل می‌شود.

ابزارهای ReadFileAtSha، SearchRepository، FindSymbolReferences و FindRelatedTests شاهد واقعی دارای SourceKind، path، range، SHA و hash تولید و به run/task لینک می‌کنند. GetBusinessRules زمینهٔ typed و versioned از سرویس دانش می‌دهد و برای آن شاهد کد یا inline ساختگی نمی‌سازد. SearchReviewMemory تا پیاده‌سازی مرحلهٔ ۵ Unavailable است. gateway هیچ shell، انتشار یا تغییر permission ندارد. خروجیِ فقط reference باید در مرز `AuthorizedEvidenceDelivery` برای مدل بازخوانی شود؛ متن قبلی جای مجوز تازه را نمی‌گیرد.

## اعتبارسنجی citation

`CitationValidator` EvidenceId را از لینک SQL همان run/policy حل می‌کند؛ Scope، kind، SHA، hash و خطوط از artifact محافظت‌شده می‌آیند. متن quote باید دقیقاً با خطوط همان chunk و line ending واقعی برابر باشد. ID ناموجود، tombstone، source kind جعلی، hash یا SHA اشتباه و خط خارج range رد می‌شوند.

مشاهدهٔ head و نقشهٔ added-line از host/منبع معتبر می‌آیند، نه فیلد خروجی مدل. head قبل و بعد از بررسی خوانده می‌شود. outage به HeadUnavailable تبدیل می‌شود و هیچ مجوز verification/inline نمی‌دهد؛ head متفاوت StaleHead است. grant پیش از تحویل نهایی دوباره کنترل می‌شود.

ValidWitness فقط وجود متن واقعی را می‌گوید و هرگز وضعیت VerifiedFinding تولید نمی‌کند. شاهد base، documentation یا deletion به‌تنهایی برای defect فعلی کافی نیست؛ verifier مرحلهٔ ۶.۶ باید precondition، caller و شاهد مستقل head/absence را بررسی کند. inline فقط برای head code/test، بدون deletion و با added-line معتبر از Diff frozen ممکن است. سیاست publication opt-in همچنان مستقل است؛ اتصال نهایی publication در تسک ۱۱.۴ انجام می‌شود.

## پذیرش و آزمون واقعی

```powershell
powershell -NoProfile -File tools/Test-AgenticFoundation.ps1 -Suite ToolCitation
dotnet test CodeReviewer.slnx
```

gate روی SQL واقعی و provider کنترل‌شده، خط/quote/hash/SHA جعلی، witness ناموجود، head قدیمی یا unavailable، base/deletion، actor/scope/artifact نامجاز، بودجه، lease loss و ابزار دانش را بررسی می‌کند. نتیجهٔ کنترل‌شده جای سلامت سرویس واقعی نیست.

```powershell
dotnet run --project src/CodeReviewer.Web --no-build --launch-profile http -- --TestToolCitation <ReviewId> --CitationPath <RepositoryRelativePath> --Logging:LogLevel:System.Net.Http.HttpClient Warning
```

این diagnostic فقط Development، با اپراتور Windows واقعی و CONTROL دیتابیس اجرا می‌شود؛ grant مخزن باید از قبل موجود باشد. از MR واقعی head تازه می‌گیرد، یک run/task تشخیصی موقت می‌سازد، فایل را از gateway واقعی می‌خواند و citation صحیح و جعلی را می‌سنجد. run موقت در پایان حذف می‌شود و cache مشترک محافظت‌شده باقی می‌ماند. کلاینت مدل یا publication اجرا نمی‌شود؛ خروجی فقط metadata است. نبود head معتبر، پیش از ساخت run یا witness توقف ایجاد می‌کند.

در ۲۰۲۶-۱۰-۱۴ آزمون واقعی DMP با اتصال رمزگذاری‌شدهٔ ذخیره‌شده برای MRهای ۸ و ۶ انجام شد. اتصال مستقیم و اتصال با پراکسی هر دو در GET metadata مرج‌ریکوئست HTTP 500 دادند و آزمون پیش از خواندن فایل متوقف شد. موفقیت end-to-end روی endpoint واقعی گزارش نشده و gate زنده تا پاسخ سالم سرویس باز می‌ماند. کد یا credential در خروجی خطا چاپ نشد و چیزی روی MR منتشر نشد.

در بررسی بعدی، `/api/v4/user` بدون توکن و با توکن مصنوعی نامعتبر 401 داد؛ توکن ذخیره‌شده با هر دو هدر PRIVATE-TOKEN و Bearer برای user، version، project و MR پاسخ 500 گرفت. آخرین توکن اعلام‌شدهٔ مالک دوباره از stdin ثبت و بازخوانی رمزگذاری‌شده تأیید شد؛ با مقدار قبلی یکسان بود و آزمون ۴.۷ همچنان 500 گرفت. این شواهد خطا را به مسیر درخواست احراز‌شده محدود می‌کنند؛ بدون exception متناظر سرور، علت داخلی یا معتبر بودن خود توکن قطعی نیست.

برای پیگیری مدیر سرور، درخواست user در `2026-10-14T09:18:21Z` شناسهٔ `01M4WV9840AN030W6YFWRE3757` داشت. diagnostic فقط Development و با اپراتور دارای CONTROL دیتابیس اجرا می‌شود؛ status و شناسهٔ پالایش‌شده می‌دهد، نه body یا credential:

```powershell
dotnet run --project src/CodeReviewer.Web --no-build --launch-profile http -- --InspectSourceTransport <ReviewId> --SourceTransportProbe AuthenticatedUser --Logging:LogLevel:System.Net.Http.HttpClient Warning
```

بدون SourceTransportProbe، هفت probe خواندنی مقایسه می‌شوند. خطاهای GitLab اکنون `SourceControlHttpException` با status و شناسهٔ امن هستند و در UI به عنوان HTTP 500 داخلی گزارش می‌شوند. مسیر TLS قبلی مستقل باقی می‌ماند. برای رفع سمت سرور، لاگ exception همان request id لازم است؛ retry نامحدود، تغییر اعتبار witness یا اعلام قبولی انجام نمی‌شود.
