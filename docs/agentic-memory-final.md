# پایان مرحلهٔ ۵: بازاعتبارسنجی، رفتار و lifecycle

این سند تسک‌های ۵.۴ تا ۵.۶ را پوشش می‌دهد. جست‌وجوی حافظه و قضاوت انسانی در اسناد جدا آمده‌اند. backend این مرحله آماده است؛ Orchestrator، FindingVerifier عمومی و UI در گروه‌های ۶ و ۱۱ اضافه می‌شوند.

## بازاعتبارسنجی

`MemoryRevalidator` شناسهٔ حافظه را دوباره از search مجاز حل می‌کند، head را از observer مورد اعتماد host می‌گیرد، فایل را در همان SHA به‌صورت bounded می‌خواند و hash snapshot قواعد فعلی را ثبت می‌کند. پس از کار بیرونی، head، ACL، فعال بودن حافظه و نسخهٔ قواعد دوباره بررسی می‌شوند. تغییر head یا rule، revoke، witness ناموجود و outage نتیجهٔ قابل تأیید نمی‌سازند.

تشخیص معنایی precondition از `IMemoryPreconditionVerifier` **مستقل و نصب‌شده توسط host** می‌آید، نه متن repo یا رأی مدل. proof باید به head، hash فایل و snapshot قواعد جاری مقید باشد و witness واقعاً در فایل وجود داشته باشد. انتظار حداکثر پنج ثانیه و cancellation دارد. provider معنایی عمومی در این مرحله نصب نیست؛ پیش‌فرض NeedsInvestigation است. صرف وجود quote، defect را اثبات نمی‌کند.

| وضعیت | معنی |
|---|---|
| ResolvedDoNotRepeat | verifier مستقل، رفع precondition را در نسخهٔ فعلی نشان داده؛ ادعای تاریخی تکرار نمی‌شود |
| NeedsCurrentFindingVerification | precondition هنوز برقرار است؛ FindingVerifier گروه ۶ باید defect فعلی را بررسی کند |
| NeedsInvestigation | proof مستقل موجود یا معتبر نیست؛ حافظه فقط سرنخ تحقیق است |
| RuleChangedNeedsInvestigation / StaleHead | نسخهٔ مبنای بررسی در حین کار تغییر کرده |
| HeadUnavailable / CurrentWitnessUnavailable | سرویس یا شاهد فعلی در دسترس نیست |
| MemoryChanged / MemoryUnavailableOrSuperseded | حافظه revoke، حذف یا منسوخ شده یا در بودجهٔ خواندن قابل دسترسی نیست |

هیچ نتیجه‌ای VerifiedFinding جدید یا مجوز inline نمی‌دهد. rejection قدیمی حتی با quote یکسان، تحقیق جدید را suppress نمی‌کند. fixture با head تازه، guard اصلاح‌شده، guard حذف‌شده پس از FalsePositive، proof دارای hash غلط و rule تغییرکرده این رفتار را بررسی می‌کند.

## ارزیابی رفتار

در transaction پایان Review، `BehaviorAssessmentStore` counters واقعی ModelAttempts و هویت یافته‌ها را می‌خواند: attempts، failure، retry، rate limit، خطای زیرساخت، usage، duplication و latency. scope coverage از وضعیت اجرای کلی جداست و تکمیل run به معنی بررسی کامل همهٔ حوزه‌ها نیست. شمارنده‌های Legacy فاقد attempt telemetry با AttemptTelemetryAvailable=false و usage نامعلوم ثبت می‌شوند؛ صفر رکورد attempt، نبود شکست را ثابت نمی‌کند.

اجراهای interrupted هنگام recovery نیز capture می‌شوند. startup به‌صورت bounded برای حداکثر ۱۲۸ سابقهٔ پایان‌یافتهٔ فاقد assessment backfill می‌کند؛ متن گزارش تغییر نمی‌کند. capture اولیه idempotent و نسخه‌ها immutable هستند. نقد اختیاری مدل در ستون رمزگذاری‌شده و hash جدا ذخیره می‌شود؛ CritiqueTrust=Hypothesis و Quality=Unknown است. self-rating، سکوت یا origin ارزیابی label معتبر نمی‌سازد.

observed rate limit، retry و duplicate، hint نسخه‌دار ReduceConcurrency، InspectRecovery یا InspectDeduplication با AssessmentId می‌سازند. این‌ها candidate قابل پیگیری‌اند؛ هیچ تغییر config، promotion یا tuning اجرا نمی‌کنند. اعمال کنترل و ارزیابی مستقل در مرحلهٔ ۱۰ است. دسترسی به assessment نیازمند grant همان مخزن و مجوز حافظه است.

## حذف و revoke

`ReviewMemoryLifecycle.RevokeRun` نیازمند Admin، principal واقعی، grant و scope صحیح است. دادهٔ حافظه و مشتق‌های supersedes در transaction revoked می‌شوند؛ search و revalidation آن‌ها را بازنمی‌گردانند. revoke، گزارش و judgment تاریخی را بازنویسی نمی‌کند. باقی‌ماندن ciphertext برای audit، به معنی مجوز استفاده از آن نیست.

حذف صریح Review پایان‌یافته، حافظه و مشتق‌های supersedes، assessment، feedback، decision/outcome، identity و داده‌های اجرای متعلق به آن را در transaction فعلی حذف می‌کند. Review دیگر، index مشترک و profile باقی می‌مانند. failure میانی همهٔ حذف‌ها را rollback می‌کند. عمق مشتق‌ها ۱۰۰ است؛ cycle یا graph بیش از سقف شکست روشن و rollback دارد. retention، Legal Hold و referenceهای مراحل tuning/evaluation/repair بعداً در ۱۱.۶–۱۱.۷ پوشش گسترده می‌گیرند.

## آزمون

```powershell
powershell -NoProfile -File tools/Test-AgenticFoundation.ps1 -Suite ReviewMemory
dotnet test CodeReviewer.slnx
dotnet run --project src/CodeReviewer.Web --no-build --launch-profile http -- --TestMemoryStage <ReviewId> --Logging:LogLevel:System.Net.Http.HttpClient Warning
```

diagnostic Development از یافتهٔ واقعی یک کپی موقت با origin Stage5Diagnostic می‌سازد؛ assessment، revoke و حذف واقعی SQL را می‌سنجد. قضاوت آزمایشی Useful به گزارش اصلی داده نمی‌شود و trusted label ایجاد نمی‌کند. در پایان run موقت حذف و دست‌نخوردن گزارش اصلی بررسی می‌شود. مدل و publication اجرا نمی‌شوند.

در ۲۰۲۶-۱۰-۱۴ روی DMP، آزمون SQL واقعی موفق شد: Quality=Unknown، IsEvaluation=true، یک entry آزمایشی revoke شد، گزارش اصلی تغییر نکرد و run موقت حذف شد. head در یک تلاش با snapshot قدیمی متفاوت بود و StaleHead گزارش شد؛ در تلاش با scope تازه، مشاهدهٔ head به HeadUnavailable رسید. **مسیر مثبت بازاعتبارسنجی زندهٔ کد تأیید نشده است**؛ سلامت GitLab یا تشخیص معنایی واقعی ادعا نمی‌شود. gate قراردادی با provider و oracle کنترل‌شده روی SQL واقعی پاس شده است.
