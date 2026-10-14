# خواندن محدود مخزن در commit مشخص

تسک ۴.۲ قراردادهای `RepositoryFileRequest/Result` و `RepositoryTreeRequest/Result` و پیاده‌سازی GitLab/GitHub را اضافه می‌کند. هیچ clone، shell، index یا نوشتن روی سورس کنترل انجام نمی‌شود. بازیابی رتبه‌بندی‌شده و اتصال context به مدل هنوز در تسک‌های بعد هستند.

فقط SHA کامل ۴۰ تا ۶۴ کاراکتر hexadecimal پذیرفته می‌شود؛ branch، مسیر نسبی خروج از مخزن، backslash و مسیر دارای percent encoding رد می‌شوند. سقف فایل حداکثر یک MiB، سقف inventory هزار ورودی و سقف درخواست درخت ۳۲ است. پاسخ HTTP پیش از materialize کامل با stream و byte cap خوانده می‌شود؛ header طول محتوا نیز بررسی می‌شود. JSON و UTF8 نامعتبر، NUL، hash ناسازگار و فایل بزرگ به context قابل استفاده تبدیل نمی‌شوند.

GitLab فایل را با `ref` برابر SHA می‌خواند و `commit_id`، مسیر، encoding و SHA256 محتوا را بررسی می‌کند. `last_commit_id` جای commit جاری نیست. درخت ابتدا commit مشخص را تأیید و سپس صفحات محدود inventory را با همان SHA دریافت می‌کند. نام BlobId و اندازهٔ unknown در inventory صرفاً metadata هستند و جای راستی‌آزمایی فایل نیستند. قرارداد مطابق [Repository files API](https://docs.gitlab.com/api/repository_files/) است.

GitHub از commit به root tree، زیرشاخه‌های مشخص و blob می‌رود؛ SHA و مسیر هر مرحله بررسی و hash واقعی Git blob پس از decode محاسبه می‌شود. symlink و submodule دنبال نمی‌شوند. `url` و download URLهای پاسخ هیچ‌وقت برای request جدید استفاده نمی‌شوند. inventory غیرrecursive، bounded و همراه پوشش است؛ `truncated` یا اتمام سقف درخواست/ورودی به Partial می‌رسد. قرارداد tree مطابق [GitHub Git trees](https://docs.github.com/en/rest/git/trees) است.

`RepositorySourceReader` مرز مصرف مجاز است: policy و grant پیش از fetch و پس از await دوباره کنترل می‌شوند؛ SHA باید head یا base همان scope باشد. مسیر ممنوع قبل از درخواست رد می‌شود. خروجی provider نیز از نظر path، SHA، hash و اندازه دوباره کنترل می‌شود. نمونهٔ حذف‌شده در head به Missing می‌رسد؛ خواندن base فقط با درخواست صریح برای BaseSha همان scope مجاز است.

نتیجهٔ فایل دارای State است: Found، Missing، Denied، TooLarge، Binary، Mismatch یا Unavailable. فقط Found محتوا دارد. اختلال سرویس از missing file جداست و cancellation کاربر ادامه پیدا نمی‌کند. هیچ token، body پاسخ خطادار یا محتوای واقعی در diagnostics چاپ نمی‌شود.

آزمون‌ها از HTTP شبیه‌سازی‌شده و SQL موقت استفاده می‌کنند، بدون اتصال واقعی به GitLab/GitHub:

```powershell
powershell -NoProfile -File tools/Test-AgenticFoundation.ps1 -Suite RepositoryReads
```

این gate traversals، SHA غلط، حد اندازه، باینری، hash mismatch، missing، permission denial، truncation، inventory محدود و revoke حین await را پوشش می‌دهد. سلامت شبکه/TLS اتصال واقعی از قبولی این تست‌ها نتیجه نمی‌شود.
