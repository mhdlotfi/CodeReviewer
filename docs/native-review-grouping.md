# Grouping معنایی و محدود

Planner ابتدا heuristic قطعی را اجرا می‌کند: فایل منفرد، تغییر کوچک، rename، production/test، contract/implementation، localization و در نهایت path-class عمومی. ترتیب خروجی و fingerprint مستقل از ترتیب پاسخ provider است. label و telemetry فقط category عمومی (`source`, `tests`, `contract`, `localization`, …) دارند و path/repository/source text را افشا نمی‌کنند.

قرارداد model فقط `Index`, `PathClass`, `ChurnBucket` و limitها را می‌فرستد؛ diff یا source body در درخواست grouping وجود ندارد و budget آن از review جدا است. validator index ناشناخته، تکراری یا جاافتاده، گروه خالی و label بزرگ را رد می‌کند و invariant نهایی این است که هر item انتخاب‌شده دقیقاً در یک گروه باشد.

هر گروه به `MaxFiles` و `MaxTokens` محدود است. splitter item را حذف نمی‌کند و fingerprint هر بخش را از strategy/index/path canonical/estimate می‌سازد. خطای provider، schema، timeout یا context به heuristic برمی‌گردد؛ failure grouping به‌تنهایی review را fatal نمی‌کند.

checkpoint با group fingerprint reuse می‌شود: گروه terminal موفق دوباره model call نمی‌زند، گروه `Running` با lease منقضی rerun می‌شود و usage فقط در transition موفق settle می‌شود. Preview ترتیب، strategy و تعداد فایل هر گروه را بدون label حساس نشان می‌دهد.
