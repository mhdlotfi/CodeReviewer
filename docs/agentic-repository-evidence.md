# Snapshot و cache شواهد مخزن

تسک ۴.۳ ذخیره و refresh نسخه‌دار زمینه را فراهم می‌کند. این زیرساخت هنوز به تولید prompt، جست‌وجوی lexical، Orchestrator یا UI متصل نیست؛ آن‌ها در تسک‌های بعد هستند. اپلیکیشن برای این تحویل اجرا نشده و هیچ درخواست واقعی به مدل یا سورس کنترل ارسال نشده است.

## مالکیت و schema

migration مشترک `agentic-repository-evidence-v1` به ledger موجود افزوده شده است. `RepositorySnapshots` scope و state را نگه می‌دارد؛ `RepositorySnapshotFiles` وضعیت manifest و هر فایل را ثبت می‌کند؛ `ContextChunks` محتوا و محدودهٔ خط را نگه می‌دارد؛ `ReviewEvidence` و `EvidenceLinks` استناد هر اجرا/وظیفه را به chunk وصل می‌کنند. FK و unique key جلوی reference یتیم، لینک task متعلق به اجرای دیگر و chunk منطقی تکراری را می‌گیرند. SQL هیچ محتوای خامی در ستون‌های metadata ندارد.

کلید cache به connection، repository، SHA، hash سیاست، fingerprint سرویس و نسخهٔ index مقید است. hash سیاست خود شامل actor، revision مجوز، head/base و محدودیت‌های مؤثر است. تغییر policy، grant، endpoint یا SHA امکان خواندن snapshot قبلی با scope جدید را نمی‌دهد. ذخیرهٔ manifest و فایل در transaction انجام می‌شود و refresh هم‌زمان برای یک کلید snapshot یا chunk دوگانه نمی‌سازد.

## حالت‌ها و حذف فایل

`Complete` یعنی manifest کامل و فایل‌های لازم در cache تعیین تکلیف شده‌اند؛ به معنی ریویوی موفق، استناد semantic معتبر یا تأیید انتشار نیست. manifest ناقص، فایل Pending/Unavailable/Binary/TooLarge/Mismatch و فایل دارای متن بدون chunk، snapshot را Incomplete نگه می‌دارند. فایل خالی بدون chunk قابل تعیین تکلیف است. Missing نتیجهٔ مشخص نبود فایل است و محتوای قابل استفاده ندارد.

manifest ناقص، مسیرهای ندیده را حذف‌شده فرض نمی‌کند. manifest کامل می‌تواند مسیر حذف‌شده را tombstone کند؛ chunk آن از خواندن فعلی و ایجاد استناد جدید خارج می‌شود. در SHA جدید، cache مستقل است و متن SHA قبلی به جای فایل حذف‌شده تحویل نمی‌شود. اگر محتوای تأییدشده در همان SHA و مسیر تغییر کند، snapshot Invalidated می‌شود؛ تکرار Begin آن را دوباره معتبر نمی‌کند. نسخهٔ index جدید باید به‌صورت آگاهانه ساخته شود.

chunkهای قدیمیِ tombstone‌شده برای referenceهای گزارش موجود حفظ می‌شوند. حذف Review پایانی، `EvidenceLinks` و `ReviewEvidence` همان اجرا را همراه سایر وابستگی‌ها اتمی حذف می‌کند؛ index مشترک و تنظیمات/grantها باقی می‌مانند. purge مشترک و retention متعلق به تسک ۱۱.۷ است.

## حفاظت، حدود و استناد

محتوا با Data Protection و purpose مقید به SnapshotId/ChunkId رمزگذاری می‌شود. محدودهٔ chunk از متن واقعی فایل بریده می‌شود؛ caller نمی‌تواند متن دیگری برای همان range تحویل دهد. line ending و hash متن حفظ می‌شوند. grant و اتصال در transaction کنترل می‌شوند و پیش از تحویل دوباره بررسی می‌شوند؛ scope نامجاز قبل از رمزگشایی رد می‌شود. write/readهای داخل worker، fence و lease جاری را نیز رعایت می‌کنند.

حد فایل یک MiB، حد فایل‌های snapshot سقف effective policy، حد draftهای هر فایل ۲۵۶، حد chunkهای هر snapshot ۴۰۹۶ و حد متن chunkهای ذخیره‌شده مجموعاً دو MiB است؛ chunkهای تاریخی نیز از quota مصرف می‌کنند. عبور از حد، transaction را rollback می‌کند. رمزگذاری metadata را حذف نمی‌کند؛ [پالایش مسیر/محتوا و کنترل دوبارهٔ تحویل](agentic-evidence-safety.md) اکنون در مسیر جدید اعمال می‌شود. مسیر retrieval هنوز به UI ریویو متصل نیست.

`LinkEvidence` scope مخزن و head اجرای مقصد را کنترل می‌کند، فقط chunk فعلی می‌پذیرد و برای همان run/chunk شناسهٔ ثابت می‌دهد. task link باید متعلق به همان run باشد. استناد، SourceKind، SHA، path، range و content hash را از دادهٔ cache می‌گیرد؛ این reference اثبات وجود متن است، نه اثبات defect. اعتبارسنجی citation و inline در تسک ۴.۷ ادامه پیدا می‌کند.

## Refresh و پذیرش آفلاین

`RepositorySnapshotRefresher` درخت محدود را از `RepositorySourceReader` می‌گیرد، manifest را ثبت می‌کند و فایل‌های مجاز را ذخیره می‌کند. cancellation پیش از دریافت/نوشتن رعایت می‌شود؛ قطعی یک فایل به موفقیت snapshot تبدیل نمی‌شود. حالت پیش‌فرض این refresher هر فایل یک chunk کامل است؛ [بازیابی lexical و on-demand](agentic-lexical-retrieval.md) مسیر مستقل با index version برابر ۲ و بخش‌های symbol/section دارد. manifestهای ناقص متوالی نمی‌توانند سقف فایل snapshot را افزایش دهند؛ transaction اضافه‌ظرفیت rollback می‌شود.

```powershell
powershell -NoProfile -File tools/Test-AgenticFoundation.ps1 -Suite RepositoryEvidence
dotnet test CodeReviewer.slnx
```

gate مستقل، SQL واقعی و provider شبیه‌سازی‌شده می‌خواهد؛ نبود SQL یا Skip آزمون لازم شکست gate است. آزمون‌ها migration، idempotency، race، جداسازی SHA/policy/actor/repository/version، revoke، tombstone، outage، quota، rollback میانی، reference اجرا و حذف Review را بررسی می‌کنند. قبولی آن‌ها سلامت TLS سرویس واقعی یا کیفیت مدل را اثبات نمی‌کند.
