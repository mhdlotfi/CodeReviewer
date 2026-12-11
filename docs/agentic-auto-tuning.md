# تنظیم خودکار بازبینی

فعال‌سازی `ReviewEngine:Agentic:Tuning` مستقل از فعال‌سازی موتور و بازیابی است. هر اجرا شناسه و hash نسخهٔ مؤثر را freeze می‌کند؛ تغییر active version یا rollback، تنظیمات اجرای در حال انجام را بازنویسی نمی‌کند. نسخهٔ مبنا از توان مشاهده‌شدهٔ مدل ساخته می‌شود؛ این مشاهده تضمین ظرفیت endpoint نیست.

کنترل عملیاتی در خطای 429، timeout و latency بالا فقط concurrency و اندازهٔ ورودی را پایین می‌آورد. این کنترل میان مدل‌های یک endpoint ظرفیت هم‌زمان مشترک دارد، ولی سقف ورودی هر مدل جداست. افزایش بار یا تغییر کیفیت باید از مسیر candidate و ارزیابی مستقل عبور کند.

نسخهٔ freezeشدهٔ concurrency بر slotهای فیزیکی SQL اعمال می‌شود و از `ReviewEngine:Agentic:MaxEndpointConcurrency` فراتر نمی‌رود؛ سقف پیش‌فرض سرور ۴ است. کنترل عملیاتی observed می‌تواند این سقف را پایین‌تر بیاورد. اجرای rollback نسخهٔ frozen را بازنویسی نمی‌کند.

تغییرهای مجاز شامل روش بسته‌بندی ورودی، top-k، اندازهٔ بخش کامل، timeout، retry، عمق تحقیق، نسخهٔ شناخته‌شدهٔ prompt/schema و مدل‌های مجاز نقش‌هاست. تغییر labels، مجوز مخزن، قواعد کسب‌وکار، اختیار انتشار، تست مرجع، کد اجرایی یا سقف سازمانی رد می‌شود. `ReviewProfile.AdaptiveManualOverrides` نام تنظیمات قفل‌شده را نگه می‌دارد؛ مدل اختصاصی انتخاب‌شدهٔ حوزه نیز با انتخاب خودکار جایگزین نمی‌شود.

در هر scope فقط یک candidate در ۲۴ ساعت ساخته می‌شود. بودجهٔ candidate پیش از ارسال رزرو می‌شود و مجموع probe و درخواست واقعی هر مدل از ۱۰٪ سقف روزانهٔ همان مدل عبور نمی‌کند. تنظیم‌های سرور `Tuning:DailyModelTokenCeiling` و `Tuning:CandidateTokenBudget` سقف‌اند. usage نامعلوم با کل رزرو حساب می‌شود؛ تسویهٔ تکراری هزینهٔ دوباره ندارد. اعلام مصرف بیشتر از رزرو، candidate را از ادامه محروم می‌کند؛ این حسابداری تضمین صورتحساب provider نیست.

ارزیابی به Dataset frozen و `IEvaluationVariantExecutor` مستقل و ثبت‌شده نیاز دارد. `Tuning:EvaluationDatasetId` به‌تنهایی کافی نیست. در نبود executor، Dataset یا feedback معتبر، candidate در حالت `PausedInsufficientEvidence` متوقف می‌شود و Review با مبنا ادامه می‌یابد. خروجی scripted برای اثبات کیفیت endpoint واقعی پذیرفته نیست.

پس از gate آفلاین، canary هفت روز مهلت دارد. hash شناسهٔ candidate/run انتخاب را ثابت می‌کند و سهمیهٔ SQL نیز در هر لحظه تعداد اجراهای منتخب را به حداکثر ۱۰٪ اجراهای واجد شرایط محدود می‌کند. snapshot replay سهمیهٔ تازه مصرف نمی‌کند. origin این اجراها `canary` است و رأی انسانی روی آن‌ها trusted memory تولید نمی‌کند.

promotion به حداقل ۱۰ اجرای منبع و ۲۰ outcome داوری‌شده و مقایسهٔ مستقل با مبنا نیاز دارد. safety، citation جعلی، critical جدید، افت کیفیت/تکمیل یا افزایش هزینه/latency gate را رد می‌کنند. deadline بدون شواهد کافی به توقف و مبنا منتهی می‌شود. promotion با compare-and-swap ثبت می‌شود و منبع حذف‌شده شواهد مشتق و active مربوط را لغو می‌کند.

آزمون:

```powershell
./tools/Test-AgenticFoundation.ps1 -Suite Tuning
```

fixtureها از SQL واقعی و clock کنترل‌شده استفاده می‌کنند؛ مدل ضعیف/قوی بدون Dataset مستقل هیچ درخواست ارزیابی ارسال نمی‌کند. این suite کیفیت یک endpoint زنده را اندازه نمی‌گیرد.
