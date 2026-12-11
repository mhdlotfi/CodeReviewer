# Reflection مستقل یافته‌ها

هر candidate پیش از پذیرش از checkهای قطعی duplicate، missing impact/evidence، invalid anchor، stale head و category/domain mismatch عبور می‌کند. شکست این guardها auto-accept را ممنوع می‌کند؛ candidate حذف خاموش نمی‌شود و با reason code به `NeedsHumanReview` می‌رود.

قرارداد `ReflectionDecisionContract` شامل `Accepted|Rejected|NeedsHumanReview`، evidence idهای مجاز، counter-case، uncertainty و evaluator version است. unknown reference، متن oversized، enum ناشناخته و uncertainty خارج از ۰..۱ رد می‌شوند. متن source، prompt خام و reasoning در قرارداد ذخیره نمی‌شود.

Runner از evaluator مستقل و deadline/budget جدا استفاده می‌کند. timeout، schema failure، context gap یا revocation به نتیجهٔ محافظه‌کارانه تبدیل می‌شود. retrieval caller/precondition/counter-evidence فقط از gateway مجاز و با revalidation پیش و پس از I/O انجام می‌شود.

Store append-only است؛ نسخهٔ تازه predecessor را با `SupersedesId` معرفی می‌کند، branch هم‌زمان رد می‌شود و تکرار همان decision idempotent است. payload با Data Protection و content hash محافظت می‌شود. Anchor/reflection ورودی reconcile هستند، نه authority نهایی: پذیرش فقط با citation معتبر و defect independently verified ممکن است.

ارزیابی رفتاری produced/rejected/unknown را جدا نگه می‌دارد. دادهٔ Shadow trusted label یا review memory نمی‌سازد و denominator false-positive فقط judgment مستقل/انسانی معتبر را حساب می‌کند.
