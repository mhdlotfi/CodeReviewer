# بنیاد حافظهٔ ریویو

این مرحله تسک ۵.۱ است: هویت پایدار یافته، schema مشترک feedback/حافظه/ارزیابی رفتار و ورود محدود سوابق. backend قضاوت انسانی در [۵.۲](agentic-finding-judgments.md)، جست‌وجو در [۵.۳](agentic-memory-search.md) و بازاعتبارسنجی/assessment/lifecycle در [۵.۴–۵.۶](agentic-memory-final.md) آماده‌اند؛ حدود verifier مستقل و سرویس زنده در سند آخر روشن است.

## هویت یافته

`Findings.FindingUid` هویت canonical است و از خروجی مدل پذیرفته نمی‌شود. UUIDv5 از namespace شناسهٔ Review، fingerprint و metadata نرمال‌شده ساخته می‌شود. metadata شامل SHA snapshot، مسیر، خط، دسته، عنوان، شرح و شاهد است. تغییر confidence شناسه را عوض نمی‌کند؛ تغییر محل، شاهد یا defect می‌تواند هویت تازه بسازد. SHA1 در UUIDv5 فقط تولید شناسه است؛ hash حفاظت محتوا SHA256 است.

metadata کامل در تولید شناسه وارد می‌شود؛ دو متن مختلف با fingerprint برابر ادغام نمی‌شوند. occurrence یافته‌های کاملاً یکسان نیز جداست تا رکوردهای تکراری تاریخی بدون حذف متن backfill شوند. `FindingIdentities` منشأ محافظت‌شده را مستقل از شمارهٔ سطر SQL نگه می‌دارد؛ بازنویسی گزارش مرحله‌ای FindingUid یا feedback قبلی را حذف نمی‌کند.

migration additive با شناسهٔ `agentic-review-memory-v1` اجرا می‌شود. backfill در transactionهای حداکثر ۱۲۸ رکورد و با قفل مشترک انجام می‌شود؛ اجرای دوباره idempotent است. ستون nullable سازگاری درج‌های قدیمی را حفظ می‌کند؛ startup جدید backfill را کامل می‌کند و خطای آن مانع شروع می‌شود. backfill هیچ عنوان، شرح، JSON تاریخی یا وضعیت Review را تغییر نمی‌دهد. FindingUid از JSON مدل جداست و در History از ستون SQL خوانده می‌شود.

## مالکیت جدول‌ها

| جدول | کاربرد و مرز فعلی |
|---|---|
| FindingIdentities / Findings.FindingUid | هویت canonical مشترک با Change feedback |
| FindingFeedback | append-only؛ labelهای Valid، FalsePositive، Useful، NotUseful و AlreadyKnown با actor/authority/supersedes؛ UPDATE در SQL ممنوع است |
| ReviewMemoryEntries | scope، source run/finding/decision، trust، rule version، SHA، status، supersedes و claim رمزگذاری‌شده |
| BehavioralAssessments | متریک قطعی و critique در ستون‌های محافظت‌شدهٔ جدا؛ schema نسخه‌دار، کیفیت پیش‌فرض Unknown |

ثبت judgment از UI/API و اعتبار actor در تسک ۵.۲ پیاده می‌شود؛ صرف وجود جدول مجوز تأیید نیست. Useful مستقل از Valid است. نقد مدل، agreement یا سکوت صاحب پروژه هیچ label معتبر یا قاعدهٔ مصوبی ایجاد نمی‌کند. تولید assessment و ثبت متریک واقعی تسک ۵.۵ است.

## ورود تاریخی

`ReviewMemoryStore.ImportHistorical` نیازمند Admin و grant همان مخزن است. فقط Review پایان‌یافته وارد می‌شود و originهای evaluation/comparison/calibration/probe/smoke/diagnostic کنار می‌روند. حداکثر ۱۰۰۰ یافته بررسی می‌شود. مسیرهای حساس و متن دارای secret در **فیلدهای اصلی پیش از JSON escaping** فیلتر می‌شوند؛ این کنترل هنگام بازخوانی نیز تکرار می‌شود. claim با purpose مقید به run/id رمزگذاری و hash/provenance هنگام خواندن کنترل می‌شود.

هر رکورد واردشده `UnverifiedHistorical` است؛ هیچ ورودی caller برای افزایش trust وجود ندارد. SourceVersion همان SHA ریویوی قدیمی است و ادعای شاهد head جاری یا inline ندارد. کلید تاریخی deterministic است و import تکراری رکورد جدید نمی‌سازد. کنترل grant/اتصال قبل و بعد از عملیات و قفل transaction اعمال می‌شود.

حذف صریح Review پایان‌یافته، رکوردهای حافظه، feedback، هویت و assessment آن را در transaction حذف فعلی پاک می‌کند. index مشترک و Review دیگر حفظ می‌شوند. پوشش کامل dependencyهای آینده، revoke، supersedes و rollback در تسک ۵.۶ آزمون گسترده می‌گیرد؛ retention و Legal Hold در ۱۱.۷ هستند.

## آزمون و دادهٔ واقعی

```powershell
powershell -NoProfile -File tools/Test-AgenticFoundation.ps1 -Suite ReviewMemory
dotnet test CodeReviewer.slnx
```

gate شامل collision، legacy backfill، بازنویسی مرحله‌ای، duplicate، import محافظت‌شده و idempotent، بدون promotion، دادهٔ حساس، مخزن دیگر، revoke، evaluation exclusion، ممنوعیت UPDATE feedback و rollback خطای import روی SQL واقعی است.

diagnostic محلی Development، با هویت Windows واقعی و CONTROL دیتابیس و grant موجود:

```powershell
dotnet run --project src/CodeReviewer.Web --no-build --launch-profile http -- --ImportHistoricalMemory <ReviewId>
```

این دستور سوابق واقعی SQL را وارد و دوباره بازخوانی می‌کند؛ import دوم برای کنترل idempotency است. خروجی فقط count/trust metadata دارد. در ۲۰۲۶-۱۰-۱۴ روی DMP، Review `7d9bc67d-c97a-43c8-bc8e-e9115ffcf790` تعداد ۲۱ یافته وارد شد؛ بازخوانی هر ۲۱ مورد UnverifiedHistorical بود و import مجدد صفر رکورد تازه ساخت. همهٔ یافته‌ها FindingUid داشتند؛ درخواست مدل و publication صفر بود. این آزمون به GitLab یا LLM زنده نیاز ندارد و سلامت آن سرویس‌ها را ادعا نمی‌کند.
