# runner مستقل و اعتبارسنجی اجرایی اصلاح

پروژهٔ `CodeReviewer.SandboxRunner` جدا از میزبان وب اجرا می‌شود؛ `CodeReviewer.Runner.Contracts` قرارداد مشترک snapshot، preset، limits و خروجی را نگه می‌دارد. میزبان وب فقط client HTTP دارد و فرمان پروژه را اجرا نمی‌کند. همهٔ پروژه‌ها در `CodeReviewer.slnx` ثبت شده‌اند.

## Installation

runner به Docker Linux و image SDK از پیش دریافت‌شده نیاز دارد. در این محیط smoke سرویس مستقل با image `mcr.microsoft.com/dotnet/sdk:10.0` اجرا شده است. image در هر اجرا به شناسهٔ immutable تبدیل می‌شود و hash محیط شامل image واقعی، سیاست isolation و presetهای سرور است. نبود Docker، image یا قابلیت لازم، خروجی InfrastructureUnavailable می‌دهد.

```powershell
docker pull mcr.microsoft.com/dotnet/sdk:10.0
dotnet build CodeReviewer.slnx
# Runner__Token باید به یک مقدار تصادفی حداقل ۳۲ کاراکتری در secret store تنظیم شود.
dotnet run --project src/CodeReviewer.SandboxRunner --no-launch-profile
```

نشانی پیش‌فرض فقط `http://127.0.0.1:5197` است. برای میزبان مجزا TLS و حساب سرویس محدود لازم است؛ endpoint وب در `Sandbox:Endpoint` و token در secret configuration با کلید `Sandbox:Token` قرار می‌گیرد. token در فایل راهنما یا لاگ نوشته نمی‌شود. مسیرهای `/capabilities` و `/execute` هر دو احراز هویت Bearer دارند.

`Runner:Presets` فهرست سروری شامل Id، ProjectPath و TestFilter است. preset پیش‌فرض `dotnet-tests` روی `Review.slnx`، restore/build/test اجرا می‌کند. مسیر پروژه و filter از خروجی مدل یا متن مخزن ساخته نمی‌شوند. `ConsoleContract` فقط برای fixtureهای مصوب پذیرش با اسمبلی مشخص سروری است. اضافه‌کردن preset به تنظیمات سرور نیاز دارد؛ درخواست مدل آن را اضافه نمی‌کند.

## Isolation

هر اجرا کانتینر تازه با UID/GID برابر 10001، root filesystem فقط‌خواندنی، `network=none`، حذف همهٔ capabilityها و no-new-privileges دارد. هیچ bind mount، Docker socket، credential یا دایرکتوری میزبان در آن قرار نمی‌گیرد. snapshot به صورت tar شامل regular fileهای دارای مسیر معتبر از stdin منتقل می‌شود؛ symlink و مسیر traversal وارد archive نمی‌شوند. workspace و tmp حافظه‌ای و محدودند؛ RAM، swap، CPU و تعداد process سقف مستقل دارند.

پروژه و MSBuild غیرقابل‌اعتمادند و فقط داخل کانتینر اجرا می‌شوند. timeout و cancellation با حذف اجباری کانتینر کل درخت process را متوقف می‌کنند؛ شکست پاک‌سازی نتیجهٔ موفق ایجاد نمی‌کند. نام کانتینر به ExecutionId وابسته است و در آزمون، نبود آن پس از لغو/timeout کنترل می‌شود.

restore با config سروری فاقد feed خارجی انجام می‌شود. پروژهٔ نیازمند package تأمین‌نشده، `RestoreFailedOfflineFeed / InfrastructureUnavailable` می‌گیرد و به‌عنوان ایراد مدل یا تست موفق حساب نمی‌شود. پشتیبانی feed مجاز مستلزم image/cache تأمین‌شدهٔ سرور است؛ بازکردن عمومی شبکه fallback نیست.

stdout/stderr همواره drain و byte-cap می‌شوند. متن خام پروژه ذخیره یا log نمی‌شود؛ artifact diagnostics فقط مرحله، exit code و کدهای compiler/MSBuild دارد. متن canary، credential، کد، stack trace و پیام دلخواه پروژه به گزارش منتقل نمی‌شوند.

## Original, patched and independent oracle

`SandboxPatchValidation` snapshot کامل مجاز را در Head می‌خواند، patch را دوباره در حافظه validate می‌کند و original و patched را با preset و محیط یکسان می‌فرستد. regression اجرای مستقلی روی همان snapshot اصلاح‌شده است. `BuildExecutions` هویت، phase، snapshot/patch hash و خروجی رمزگذاری‌شده را ثبت می‌کند؛ restart نتیجهٔ پذیرفته‌شده را دوباره اجرا نمی‌کند. حذف Review، validation و execution را همراه پیشنهاد اصلاح اتمی پاک می‌کند.

`FullyValidated` به original-test-fail، patched-test-pass و regression-pass با oracle مستقل نیاز دارد. `Sandbox:Oracles` فقط در تنظیمات سروری تعریف می‌شود: Id، Version، TargetedPreset، RegressionPreset، ProtectedPaths و ContentHash. تست‌ها/معیارهای محافظت‌شده باید از snapshot اصلی باشند و patch آن‌ها را تغییر نداده باشد. تست پیشنهادی همان مدل به خودی خود oracle مستقل نمی‌شود. نبود مرجع مستقل حداکثر TestsPassed می‌دهد؛ failure baseline و عدم اجرا جدا گزارش می‌شوند.

RepairAgent diagnostics پالایش‌شده را برای حداکثر دو دور اصلاح اضافه دریافت می‌کند. هر دور proposal تغییرناپذیر جدید و predecessor دارد و از همان بودجهٔ task/run استفاده می‌کند. تمام نسخه‌ها و شکست‌ها باقی می‌مانند. اتمام بودجه، شکست زیرساخت، baseline build failure و تغییر Head باعث retry اصلاح نامحدود نمی‌شوند.

## Verification

```powershell
./tools/Test-AgenticSandbox.ps1
./tools/Test-SandboxService.ps1
```

فرمان نخست SQL و sandbox را اجباری می‌کند و Skip را gate موفق نمی‌داند. آزمون‌ها اجرای واقعی .NET، مهار فایل/شبکه/سهمیه، MSBuild نامطمئن، canary، child بی‌پایان، cancellation، مرجع مستقل، ذخیره و حذف SQL و اصلاح bounded را پوشش می‌دهند. فرمان دوم سرویس مستقل را با token موقت روی loopback اجرا، restore/build/test با SDK 10 را کنترل و process همان smoke را متوقف می‌کند. این آزمون‌ها endpoint واقعی LLM یا pilot مخزن سازمانی را تأیید نمی‌کنند.
