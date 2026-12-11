# پیشنهاد اصلاح و اعتبارسنجی application

بخش ۷ Change `add-contextual-review-retrieval` پیشنهاد اصلاح را به یافتهٔ مستقل تأییدشده، مخزن مجاز و SHA ثابت متصل می‌کند. فعال‌سازی به snapshot ویژگی‌های Retrieval و Repair نیاز دارد. scheduler درخواست `RequestRepair` برای یافتهٔ تأییدنشده یا دارای اختلاف را نمی‌پذیرد. نقش RepairAgent همان قرارداد native tools یا JSON validated، رزرو بودجه و checkpoint مدل را مصرف می‌کند.

ایجنت فایل‌های کامل مرتبط و قراردادهای شاهددار را در Head می‌خواند. بخش حذف‌شدهٔ فایل، قاعدهٔ نامعلوم یا پذیرش ناکافی باعث `ExampleOnly` می‌شود. توضیح، unified diff، فرض‌ها و تست پیشنهادی با منشأ خود نگهداری می‌شوند؛ تست پیشنهادی اجراشده محسوب نمی‌شود. بررسی پس از پاسخ مدل، مجوز و نسخهٔ اتصال، قواعد و شواهد را دوباره کنترل می‌کند.

## Storage

migration additive با شناسهٔ `agentic-repair-artifacts-v1` جداول canonical `RepairProposals` و `RepairValidations` را می‌سازد. FK مرکب اجازهٔ اتصال یافتهٔ اجرای دیگر را نمی‌دهد. نسخهٔ پیشنهاد و predecessor ثابت‌اند و constraint یکتا از شاخه‌سازی هم‌زمان زنجیره جلوگیری می‌کند. محتوای artifact و رکورد اعتبارسنجی با Data Protection و purpose وابسته به شناسهٔ اجرا/پیشنهاد رمزگذاری و با hash کنترل می‌شود. سقف هر artifact برابر ۲۵۶ KiB و مجموع هر اجرا ۲ MiB است.

خواندن، دانلود و نوشتن به grant فعلی مخزن و مسیرهای policy وابسته‌اند؛ نقش Reviewer یا Admin برای نوشتن لازم است. revoke حتی artifact قبلاً ساخته‌شده را غیرقابل‌بازیابی می‌کند. حذف Review، پیشنهادها و validationها را پیش از هویت یافته در همان transaction حذف می‌کند؛ خطای میانی همهٔ حذف‌ها را rollback می‌کند.

## Application validation

parser فقط unified diff متنی canonical را می‌پذیرد. rename، binary، تغییر mode، مسیر absolute/traversal، alias ویندوز، فایل حساس، manifest ناسازگار و diff بدساخت رد می‌شوند. preimage و نتیجه به SHA256 دقیق UTF8 مقیدند؛ fuzzy apply وجود ندارد. CRLF و نبود newline پایانی حفظ می‌شوند. ایجاد و حذف فایل به allowlist صریح میزبان نیاز دارند؛ مدل نمی‌تواند این اختیار را ایجاد کند.

تغییر Head یا preimage وضعیت `Stale` می‌دهد. patchهای دارای محدودهٔ مشترک محافظه‌کارانه Conflict هستند. ترکیب محدوده‌های مجزا در حافظه انجام و patch ترکیبی دوباره از همان validator عبور می‌کند؛ معتبر بودن پیشنهادهای جداگانه به‌تنهایی برای ترکیب کافی نیست.

`ApplyValidated` فقط تطابق snapshot، preimage و کاربرد متن patch را نشان می‌دهد. این بخش اجازهٔ ثبت `BuildPassed`، `TestsPassed` یا `FullyValidated` بدون runner نمی‌دهد. build/test sandbox در بخش ۸ gate مستقل دارد.

## Download and verification

دانلود، متن patch همراه Head SHA، hash، preimageها و وضعیت آخر را برمی‌گرداند. دانلود با مشاهدهٔ SHA جدید برچسب Stale و SHA اصلی را حفظ می‌کند. سرویس تولید، ترکیب و دانلود هیچ فایل working tree را تغییر نمی‌دهد و commit/push/merge/publication ندارد. کد نمونه و تست پیشنهادی در artifact حفاظت‌شده باقی می‌مانند.

```powershell
./tools/Test-AgenticFoundation.ps1 -Suite Repair
```

gate پذیرش وجود SQL را اجباری می‌کند و Skip را قبول نمی‌کند. آزمون‌ها migration تکرارپذیر، round-trip رمزگذاری، زنجیرهٔ نسخه، revoke و scope، rollback حذف، hash جعلی، محدودیت مسیر و حجم، application تک‌فایلی/چندفایلی، تعارض، پایان‌خط و RepairAgent با native/JSON و دانش ناکافی را پوشش می‌دهند. موفقیت این gate معادل اجرای build/test روی patch یا سلامت endpoint واقعی نیست.
