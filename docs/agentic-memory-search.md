# جست‌وجوی حافظهٔ مجاز

این پیاده‌سازی تسک ۵.۳ است. `ReviewMemorySearch` و ابزار `SearchReviewMemory` سابقه‌های همان اتصال و مخزن مجاز را با منشأ، trust و SHA تاریخی می‌دهند. نتیجهٔ حافظه شاهد head جاری، inline یا تأیید defect جدید نیست؛ `NeedsHeadRevalidation` همیشه true است. بازاعتبارسنجی واقعی کد در ۵.۴ اضافه می‌شود.

## ورودی و رتبه‌بندی

| معیار | رفتار |
|---|---|
| مسیر | مسیر دقیق و نام فایل مرتبط با ranking lexical |
| symbol | identifier در متن claim و نام فایل |
| feature | تطبیق متنی با برچسب FeatureTextMatch؛ ارتباط بیزینسی قطعی استنتاج نمی‌شود |
| rule/version | تطبیق متنی RuleReferenceTextMatch؛ سابقه‌های فعلی tag نسخهٔ محافظت‌شده ندارند، پس coverage برای درخواست نسخه Partial است |
| error fingerprint | hash دسته، عنوان و شرح نرمال‌شده؛ برای یافتن claim مشابه، مستقل از SHA/محل قدیمی |

امتیاز ارتباط قبل از trust حساب می‌شود؛ trusted بودن، سابقهٔ نامرتبط را وارد نتیجه نمی‌کند. VerifiedFinding، RejectedFinding و UnverifiedHistorical با وزن متفاوت و ترتیب deterministic رتبه می‌گیرند. rejection برای تحقیق برمی‌گردد و هیچ suppression خودکاری ایجاد نمی‌کند.

tag نسخهٔ قاعده که فقط در ستون SQL و بدون payload معتبر باشد، مبنای تطبیق معتبر نمی‌شود؛ RuleVersionMetadataUnverified گزارش می‌شود. برای سابقهٔ فاقد نسخه نیز RuleVersionMetadataUnavailable صریح است. افزودن tag مصوب به سابقه نیازمند منشأ مستقل است؛ search آن را حدس نمی‌زند.

## supersession و اختلاف

نسخهٔ منسوخ پیش‌فرض برنمی‌گردد؛ host برای audit می‌تواند IncludeSuperseded بخواهد و EffectiveTrust=Superseded می‌گیرد. trust ذخیره‌شدهٔ قبلی و متن آن بازنویسی نمی‌شوند. revoked شدن نسخهٔ جدید، نسخهٔ قبلی را معتبرِ جاری نمی‌کند؛ وجود child حتی اگر revoked باشد در تشخیص supersession لحاظ می‌شود.

قضاوت Valid و FalsePositive کاربران متفاوت برای همان FindingUid با Disagreement و ConflictingHumanJudgments باقی می‌مانند. search حکم مشترک، اکثریت یا تأیید خودکار تولید نمی‌کند. Helpful/Useful و تصمیم/outcome همچنان از validity مستقل‌اند.

## مجوز و سقف‌ها

grant و fingerprint اتصال پیش از scan، پیش از خواندن و پیش از تحویل دوباره کنترل می‌شوند. metadata همان repository و source run بررسی می‌شود؛ محتوای مخزن دیگر یا مسیر حساس decrypt و تحویل نمی‌شود. finding فقط با UID در همان گزارش و سقف یک MiB خوانده می‌شود؛ برای جست‌وجوی یک یافته، همهٔ متن گزارش بارگذاری نمی‌شود.

سقف‌ها: ۱۰۰ candidate، ۱۰ run، ۱۰۰ entry برای هر finding و یک MiB حجم محافظت‌شده در هر scan. تاریخچهٔ بیش از سقف قبل از decrypt کنار گذاشته و Partial می‌شود. packing نیز MaxResults، MaxTokens و سقف policy را رعایت می‌کند؛ محاسبهٔ متن byte-based و محافظه‌کارانه است. کمبود budget، محدودیت scan، provenance نامعتبر یا تغییر رکورد Partial می‌سازند. outage SQL، Unavailable با صفر hit می‌دهد؛ خطای مجوز fallback موفق نیست.

پیش از خروج، فعال بودن رکورد، hash، source version، scope و supersession دوباره بررسی می‌شوند. حذف Review، revoke و payload خراب نتیجهٔ قابل استفاده نمی‌سازند. پس از پایان فراخوانی نیز caller باید مجوز را در مرز ارسال مدل کنترل کند؛ اتصال کامل به ایجنت‌ها در گروه ۶ انجام می‌شود.

gateway نتیجهٔ typed حافظه می‌دهد و Code EvidenceChunk جعلی نمی‌سازد. سقف نهایی envelope هم بررسی می‌شود. هیچ embedding، مدل، انتشار، commit یا تغییر قضاوت از search اجرا نمی‌شود. موتور Legacy همچنان پیش‌فرض است؛ UI حافظه در مرحلهٔ ۱۱.۲ اضافه می‌شود.

## آزمون

```powershell
powershell -NoProfile -File tools/Test-AgenticFoundation.ps1 -Suite MemorySearch
dotnet test CodeReviewer.slnx
```

gate SQL شامل رتبه/منشأ confirmed، rejected و unverified، supersession، disagreement، scope دیگر، revoke، حذف، budget کوچک، rule tag جعلی، تاریخچهٔ بزرگ و payload خراب است. تست gateway نیز نتیجهٔ تاریخی با صفر شاهد کد و صفر fetch provider را بررسی می‌کند.

```powershell
dotnet run --project src/CodeReviewer.Web --no-build --launch-profile http -- --TestMemorySearch <ReviewId> --Logging:LogLevel:System.Net.Http.HttpClient Warning
```

diagnostic Development با اپراتور Windows دارای CONTROL دیتابیس و grant موجود، فقط روی سوابق واقعی SQL جست‌وجو می‌کند. MemorySearchPath اختیاری است؛ پیش‌فرض مسیر اولین یافتهٔ گزارش است. در ۲۰۲۶-۱۰-۱۴ روی DMP و Review `7d9bc67d-c97a-43c8-bc8e-e9115ffcf790`، از ۲۱ candidate یک سابقهٔ مرتبط بازیابی شد؛ provenance صحیح، trust=UnverifiedHistorical و NeedsHeadRevalidation برقرار بود. مدل و publication صفر بود. این نتیجه سلامت GitLab یا صحت بیزینسی یافتهٔ قدیمی را اثبات نمی‌کند.
