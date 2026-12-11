# خروجی تک‌فایل ویندوز

از ریشهٔ مخزن اجرا کنید:

```powershell
powershell -File tools/Publish-WindowsSingleFile.ps1
```

خروجی `artifacts/CodeReviewer-Windows-x64-<timestamp>.exe` یک فایل اجرایی self-contained برای Windows x64 است و نصب جداگانهٔ .NET روی مقصد لازم ندارد. EXE هنگام اولین اجرا فایل‌های وب و کتابخانه‌ها را در `%LOCALAPPDATA%\CodeReviewer\bundles` باز می‌کند؛ بنابراین حساب اجرا باید در آن مسیر حق نوشتن داشته باشد. داده‌ها و کلیدهای رمزگذاری در `%LOCALAPPDATA%\CodeReviewer\data` نگهداری می‌شوند، مگر `Storage__DataDirectory` به مسیر پایدار دیگری تنظیم شود.

پیش از اجرا، دیتابیس SQL Server و connection string را برای همان حساب ویندوزی آماده کنید. برنامه دیتابیس را ایجاد نمی‌کند، ولی schema را هنگام startup ایجاد/ارتقا می‌دهد. مقدار اتصال را در environment امن مقصد ثبت کنید؛ آن را داخل EXE یا فایل‌های مخزن قرار ندهید. برای نمونهٔ داخلی با احراز هویت ویندوز:

اگر با دبل‌کلیک برنامه فوراً متوقف شود، پیام خطا در پنجرهٔ ویندوز نشان داده و خلاصهٔ آن در `%LOCALAPPDATA%\CodeReviewer\launcher.log` ثبت می‌شود. بدون تنظیم `ConnectionStrings__CodeReviewer` برنامه اجرا نخواهد شد. تنظیم متغیر در همان پنجرهٔ PowerShell فقط برای همان جلسه معتبر است؛ برای دبل‌کلیک باید آن را برای حساب کاربر یا سرویس به‌صورت پایدار تنظیم کنید.

دبل‌کلیک بدون تنظیم صریح محیط، برنامه را فقط روی `localhost:5000` در حالت Development با ورود محلی محدود به همان دستگاه اجرا می‌کند. صفحهٔ `/account/development-login` برای ورود با هویت Windows فعلی است و حساب باید مجوز `CONTROL` روی دیتابیس داشته باشد. برای اجرای کنترل‌شدهٔ Production، `ASPNETCORE_ENVIRONMENT=Production` را صریحاً در محیط سرویس تنظیم کنید و از reverse proxy/احراز هویت سازمان استفاده کنید.

```powershell
$env:ASPNETCORE_ENVIRONMENT='Production'
$env:ConnectionStrings__CodeReviewer='Server=SQL_HOST;Database=CodeReviewer;Integrated Security=True;Encrypt=True;TrustServerCertificate=True'
$env:ASPNETCORE_URLS='http://127.0.0.1:5140'
& .\CodeReviewer-Windows-x64-YYYYMMDD-HHMMSS.exe
```

برای دسترسی شبکه، HTTPS و کنترل دسترسی را در reverse proxy سازمان تنظیم کنید. این EXE جای بستهٔ IIS نیست؛ [بستهٔ معمول IIS](deployment.md) برای hosting داخل IIS استفاده می‌شود. از دیتابیس و پوشهٔ کلیدهای Data Protection با هم پشتیبان بگیرید. نسخهٔ جدید EXE می‌تواند همان دادهٔ پایدار را استفاده کند، اما worker فعلاً باید فقط در یک نمونه اجرا شود.
