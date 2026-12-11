# مقایسهٔ coverage-aware یافته‌ها

هویت نسخهٔ ۱ از scope، kind/category، evidence key، precondition key و symbol key ساخته می‌شود. wording عنوان، توضیح و line number عضو identity نیست؛ بنابراین جابه‌جایی خط یا بازنویسی متن، defect یکسان را جدا نمی‌کند. evidence/precondition/symbol متفاوت identity متفاوت می‌سازد. تغییر الگوریتم نیازمند version تازه و fixture golden است.

Rename معتبر provider مسیر قبلی را به مسیر جاری نگاشت می‌کند. content match فقط وقتی یکتا است به Persisting کمک می‌کند؛ copy یا match مبهم محافظه‌کارانه جدا می‌ماند.

- `New`: identity فقط در اجرای جدید است.
- `Persisting`: identity در هر دو اجرا وجود دارد.
- `Resolved`: identity قبلی غایب است و path/precondition آن با پوشش کامل دوباره بررسی شده است.
- `NotReviewed`: یافته غایب است ولی path/domain لازم پوشش کامل ندارد؛ این حالت هرگز رفع تلقی نمی‌شود.

Comparison به grant هر دو run نیاز دارد، با hash manifest cache می‌شود و ordering آن deterministic است. خروجی comparison فقط projection خواندنی است و feedback، trusted memory یا tuning label تولید نمی‌کند. UI علاوه بر state، numerator/denominator پوشش و rename را نشان می‌دهد.
