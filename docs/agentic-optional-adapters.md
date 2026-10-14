# منابع اختیاری و fallback

تسک ۴.۸ قرارداد `IOptionalRepositoryAdapter` را برای Roslyn، WorkItem و Semantic تعریف می‌کند. در این مرحله adapter فعال نصب نشده است؛ تحلیل واقعی همچنان lexical/on-demand است. نصب Roslyn، اتصال سرویس Work Item و ساخت embedding جزو این مرحله نیست.

adapter فقط مسیر candidate با scope و SHA یکسان پیشنهاد می‌دهد. متن کد، شاهد تأییدشده یا قاعدهٔ بیزینس مصوب نمی‌سازد. مسیر canonical و ACL پیش از خواندن اعمال می‌شوند و متن از همان reader/cache محافظت‌شده می‌آید. مجوز قبل و بعد از بازیابی دوباره بررسی می‌شود. بودجهٔ فایل، خواندن و توکن query افزایش پیدا نمی‌کند.

| وضعیت | معنی |
|---|---|
| Disabled / NotRequested | host این منبع را درخواست نکرده؛ مسیر پایه مستقل ادامه دارد |
| Disabled / EvaluationGateRequired | semantic تا ارزیابی مستقل تسک ۹.۶ غیرفعال است؛ ثبت provider هم آن را فعال نمی‌کند |
| Unavailable / NotInstalled | منبع درخواست شده ولی provider موجود نیست |
| Unavailable / AmbiguousRegistration | بیش از یک provider برای همان نوع ثبت شده |
| Unavailable / LookupUnavailable | درخواست اختیاری خطا یا timeout داشته؛ جزئیات حساس exception خروجی نمی‌شوند |
| Available / PathCandidatesOnly | candidate مسیر دریافت شده؛ این وضعیت اثبات call graph یا defect نیست |

هر lookup اختیاری حداکثر دو ثانیه انتظار دارد و token لغو را به provider می‌دهد. provider باید cancellation را رعایت کند؛ پایان انتظار تضمین توقف پردازش سرویس بیرونی نیست. لغو کاربر fallback موفق ایجاد نمی‌کند. نتیجهٔ دارای SHA، مخزن یا مسیر نامجاز fail-closed می‌شود.

اگر منبع درخواست‌شده موجود نباشد، شاهد lexical حفظ و coverage کلی Partial می‌شود؛ coverage lexical جدا ثبت می‌شود. Unavailable مسیر lexical هرگز به Complete تبدیل نمی‌شود. نتیجهٔ gateway برای ابزارهای جست‌وجو metadata وضعیت منابع اختیاری را همراه شاهد می‌دهد. موتور Legacy موجود همچنان پیش‌فرض است؛ این مرحله انتخاب موتور یا UI جدید نمی‌سازد.

## آزمون

```powershell
powershell -NoProfile -File tools/Test-AgenticFoundation.ps1 -Suite OptionalAdapters
dotnet test CodeReviewer.slnx
```

آزمون SQL واقعی، fallback دارای caller و test، حفظ coverage و revoke را بررسی می‌کند. آزمون‌های قرارداد نیز outage، timeout، cancellation، scope/SHA/path نامجاز و صفر dispatch semantic را می‌سنجند.

برای مخزن مجاز واقعی، diagnostic زیر با هویت Windows اپراتور و CONTROL دیتابیس کار می‌کند؛ grant از قبل لازم است:

```powershell
dotnet run --project src/CodeReviewer.Web --no-build --launch-profile http -- --InspectOptionalRetrieval <ReviewId> --OptionalRetrievalPath <Path> --OptionalRetrievalSha <CommitSha> --Logging:LogLevel:System.Net.Http.HttpClient Warning
```

SHA ورودی یک commit صریح است؛ diagnostic ادعای تازگی head جاری MR نمی‌کند. از SQL و provider واقعی برای فایل یا cache محافظت‌شده استفاده می‌کند؛ run، job، انتشار، درخواست مدل یا embedding نمی‌سازد. خروجی فقط metadata است و تعداد خواندن زنده را نشان می‌دهد. در صورت عدم یافتن شاهد، آزمون موفق گزارش نمی‌شود.

در ۲۰۲۶-۱۰-۱۴ آزمون واقعی DMP در commit `52c88cd0a54c1a6f1d5ddcd191070b7ff692b618` برای `src/Backend/01. Core/DMP.Backend.Contracts/Settings/Repositories/ISettingQueryRepository.cs` اجرا شد. یک خواندن فایل انجام شد ولی شاهدی دریافت نشد؛ lexical و پوشش کلی Partial بودند. Roslyn و WorkItem ناموجود و Semantic غیرفعال گزارش شدند؛ فراخوانی مدل، embedding و publication صفر بود. این نتیجه رفتار fallback در نبود شواهد را تأیید می‌کند و قبولی مسیر مثبت بازیابی زنده نیست. مرحلهٔ ۴.۷ تا آزمون زندهٔ موفق باز می‌ماند.

## رفع مشکل

NotInstalled در این مرحله انتظار می‌رود. LookupUnavailable را با سلامت سرویس و رعایت cancellation در provider بررسی کنید؛ raw body یا credential را در diagnostics چاپ نکنید. خطای GitLab و پوشش ناقص lexical با نبود Roslyn متفاوت است؛ بدون شاهد واقعی نباید نتیجهٔ کامل یا Verified ساخته شود. برای semantic ابتدا dataset/evaluation و مجوز embedding تسک ۹.۶ لازم است.
