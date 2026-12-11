# مرز مجوز و سیاست بازیابی

تسک ۴.۱، قرارداد پایهٔ `RepositoryAccessStore` و `RepositoryPolicyResolver` را فراهم می‌کند. خواندن فایل در تسک ۴.۲ و ذخیرهٔ snapshot/chunk در تسک ۴.۳ از این مرز استفاده می‌کنند؛ رتبه‌بندی زمینه، retrieval و اتصال gateway در تسک‌های بعد هستند. این تحویل به‌تنهایی شناخت کدبیس ایجاد نمی‌کند و مسیر Legacy را تغییر نمی‌دهد.

هیچ grant خودکاری برای anonymous، محیط Development یا دارندهٔ token سرویس ایجاد نمی‌شود. grant به شناسهٔ هویت تأییدشدهٔ سرور، connection و repository دقیق مقید است. فقط principal احراز‌شده با نقش `Admin` می‌تواند grant را ایجاد یا لغو کند. endpoint مدیریت یا mapping نقش‌ها هنوز اضافه نشده؛ متعلق به توسعهٔ security/UI است. مدل یا متن مخزن نباید principal یا grant بسازد.

شناسه از SID یا NameIdentifier یا نام احراز‌شده و نوع authentication ساخته می‌شود. `RepositoryAccessGrants` جدول canonical این قرارداد پایه است؛ migration مالک یکتا دارد. FK به Connections وجود ندارد، زیرا catalog فعلی آن جدول را هنگام ذخیره بازسازی می‌کند؛ resolver فعال‌بودن اتصال را هر بار بررسی می‌کند. حذف و ایجاد grant جدید revision تازه می‌سازد و authorization قبلی را نامعتبر می‌کند.

resolver محدودیت‌های organization/repository/profile را با intersection منابع مجاز، union مسیرهای ممنوع، کم‌ترین سقف فایل/توکن و AND فعال‌بودن ترکیب می‌کند. محدودیت سازمان قابل ضعیف‌شدن نیست. hash سیاست به actor، scope، SHA، grant revision و fingerprint بدون راز provider/endpoint نیز مقید است؛ برای cache آینده باید همین hash استفاده شود. تغییر endpoint یا نوع سرویس، authorization قبلی را نامعتبر می‌کند. prefix exclusion عمداً محافظه‌کارانه است. رد traversal از guard مشترک مسیر استفاده می‌کند؛ بررسی محتوای حساس در تسک ۴.۵ تکمیل می‌شود.

consumerهای آینده باید `Revalidate` را پیش از fetch/index، تحویل cache و ارسال context به مدل صدا بزنند. snapshot قبلی جای کنترل مجوز زنده را نمی‌گیرد. YAML و precedence پیشرفته از Change policy به همین مرز adapter متصل خواهند شد؛ نیاز به جدول grant دوم نیست. سیاست‌ها فعلاً از دادهٔ trusted برنامه به resolver داده می‌شوند، نه فایل نامطمئن مخزن.

آزمون آفلاین SQL، grant/revoke/regrant، حساسیت scope به حروف، تغییر اتصال، anonymous، نقش مدیر، deny-by-default و محدودیت سازمان را پوشش می‌دهد:

```powershell
dotnet test CodeReviewer.slnx --filter FullyQualifiedName~AgenticRepositoryPolicy
```
