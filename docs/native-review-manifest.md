# Manifest، coverage و recovery

Manifest حقیقت terminal اجرای Native است؛ status گزارش از تعداد finding یا task trace حدس زده نمی‌شود. Aggregator trace را با selection/item/group/anchor/reflection cross-check می‌کند و ناسازگاری `Completed` با required coverage را integrity failure می‌داند. گزارش تاریخی بدون manifest از projection صریح Legacy/Unavailable استفاده می‌کند.

Coverage در سه سطح path/item/domain جمع می‌شود. `Deleted` dispatch نمی‌شود، `Waived` فقط با authority معتبر کامل محسوب می‌شود، `TooLarge` بدون waiver و `Denied` limitation blocking دارند، witness/anchor مفقود و reflection ناقص نیز completion را متوقف می‌کنند. نبود finding با coverage ناقص در UI «کامل» نمایش داده نمی‌شود.

Recovery بر logical key و fingerprint است: selection/rules sealed، گروه موفق reused، model step موفق checkpoint، anchor/reflection versioned و usage settle idempotent است. cancellation، timeout، stale head، revocation و lease loss checkpoint قبلی را حفظ و late result را با fence رد می‌کنند.

UI `NativeReviewManifestView` state واقعی، selected/completed/failed/reused/waiver و limitation code امن را فارسی نمایش می‌دهد. path/source/prompt در diagnostics قرار نمی‌گیرد.
