# نصب تمیز CodeReviewer Clean RC3

## پیش‌نیاز
.NET 10 SDK، SQL Server، مجوز ایجاد Schema در دیتابیس مقصد، دسترسی خواندن دو جدول کاتالوگ در مبدا. از دیتابیس قبلی و پوشه کلیدها Backup بگیرید. برنامه قبلی را در طول انتقال متوقف کنید. نام و مسیر دیتابیس‌های واقعی خود را جایگزین مثال کنید. داده‌های قبلی در مبدا دست‌نخورده باقی می‌مانند.

### ۱. ساخت دیتابیس جدید
در SSMS (با حساب مجاز) روی سرور مقصد اجرا کنید:

```sql
CREATE DATABASE [CodeReviewerClean];
```

حساب اجرای برنامه باید بتواند Schema جدید را ایجاد کند. دیتابیس مقصد نباید جدول دیگری داشته باشد. برنامه راه‌اندازی روی یک دیتابیس قدیمی را رد می‌کند.

### ۲. تنظیم و انتقال یک‌باره اتصال‌ها
در PowerShell از ریشه سورس، با همان حساب ویندوز و روی همان ماشین قبلی (برای DPAPI) اجرا کنید. مسیر DataDirectory باید همان مسیر اصلی قبلی باشد؛ اگر قبلاً از مسیر پیش‌فرض استفاده می‌کردید `D:/CodeReviewer/Data` است. پوشه `keys` را حذف نکنید. `ApplicationName` در برنامه همچنان `CodeReviewer` است.

```powershell
$env:ConnectionStrings__CodeReviewer = Read-Host 'New SQL connection string'
$env:ImportCatalog__SourceConnectionString = Read-Host 'Old SQL connection string'
$env:Storage__DataDirectory = 'D:/CodeReviewer/Data'

dotnet restore CodeReviewer.slnx
if ($LASTEXITCODE -ne 0) { throw 'Restore failed' }
dotnet build CodeReviewer.slnx -c Release
if ($LASTEXITCODE -ne 0) { throw 'Build failed' }
try {
    dotnet run --project src/CodeReviewer.Web -c Release --no-build --no-launch-profile -- --ImportConnectionCatalog=true
    if ($LASTEXITCODE -ne 0) { throw 'Connection import failed' }
} finally {
    Remove-Item Env:ImportCatalog__SourceConnectionString -ErrorAction SilentlyContinue
}
```

Connection string را در محیط امن وارد کنید؛ در صورت استفاده از SQL authentication، از نمایش/ثبت کنسول و history خودداری کنید. ترجیحاً Windows authentication یا secret store مدیریت‌شده. برای اجرای دائمی تنظیم مقصد را از طریق محیط سرویس یا IIS انجام دهید. فایل appsettings قبلی حاوی اطلاعات اتصال SQL را مستقیم در سورس جدید کپی نکنید. اگر رمز SQL قبلاً در فایل سورس بوده، آن را تعویض کنید.

انتقال دقیقاً دو جدول `dbo.Connections` و `dbo.CatalogDefaults` را می‌خواند. شناسه‌ها، مدل، URL، وضعیت فعال، پیش‌فرض‌ها، پارامترهای ACP، revision و ciphertext حفظ می‌شوند. قبل از نوشتن، همه رازهای رمزنگاری‌شده با کلید قبلی بررسی می‌شوند؛ خرابی کلید باعث توقف انتقال می‌شود. هیچ داده خام راز در خروجی نوشته نمی‌شود. مقصد غیرخالی رد می‌شود. در صورت شکست، خطا را رفع کنید و روی همان مقصد بدون اتصال دوباره تلاش کنید؛ اگر ایجاد Schema به نیمه رسیده است، یک دیتابیس تازه بسازید.

برای ACP، نشست لاگین ابزار خارجی و فایل‌های پیکربندی آن خارج از SQL هستند؛ همان نصب و حساب را نگه دارید. اگر مسیر کلید/هویت قابل بازیابی نیست، اتصال‌ها را با کلیدهای اصلی از UI دوباره ثبت کنید؛ این ابزار رمز قدیمی را دور نمی‌زند. این انتقال برای Schema RC2 نوشته شده و نسخه‌های قدیمی‌تر نامعلوم بررسی نشده‌اند.

### ۳. اجرای برنامه
```powershell
dotnet run --project src/CodeReviewer.Web --launch-profile http
```

به `http://localhost:5140` بروید، اتصال‌های AI و سورس کنترل را تست کنید، یک MR کوچک با روش استاندارد اجرا کنید. پیام آغازین مورد انتظار `موتور بازبینی: Context-Aware · تحلیل گروهی تغییرات مرتبط` است. تاریخچه باید خالی و سه روش سیستمی موجود باشند.

### ۴. تست و پذیرش
```powershell
dotnet test tests/CodeReviewer.Web.Tests --filter 'FullyQualifiedName~GroupedReviewTests|FullyQualifiedName~ReviewProfilePolicyTests|FullyQualifiedName~CleanDatabaseTests'
```

برای تست انتقال SQL از یک سرور تست جدا با مجوز ایجاد دیتابیس استفاده کنید و متغیر `CODEREVIEWER_TEST_SQL` را تنظیم کنید. تست SQL ممکن است در نبود سرور Skip شود؛ Skip به معنی قبولی نیست. تست انتقال شامل رد کلید اشتباه، حفظ اطلاعات اتصال، عدم انتقال تاریخچه/پروفایل و رد انتقال تکراری است. سایر تست‌ها را نیز با `dotnet test CodeReviewer.slnx` اجرا کنید. Build و آزمون‌های RC3 هنوز در محیط واقعی اجرا نشده‌اند.

قبل از انتقال سورس سازمانی به مدل خارجی، مجوز سازمان را بررسی کنید. دسترسی‌های اختصاصی قبلی مخزن منتقل نمی‌شوند؛ دسترسی عادی سامانه بر اساس کاتالوگ مشترک و احراز هویت موجود است. اگر تفکیک کاربران و مخازن لازم است، قبل از استفاده تیمی کنترل دسترسی را بازبینی و تنظیم کنید. تنظیمات SQL داخلی این پروژه پذیرش گواهی سرور را مطابق نسخه قبلی انجام می‌دهند؛ در محیط عملیاتی سیاست TLS و گواهی مورد اعتماد را بازبینی کنید.

### ۵. Rollback
برنامه جدید را متوقف کنید و نسخه RC2 را با connection string قدیمی و همان کلیدها اجرا کنید. هیچ DROP، DELETE یا UPDATE در مبدا انجام نشده است. دیتابیس جدید مستقل باقی می‌ماند.
