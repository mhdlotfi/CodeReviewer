# Anchor و relocation امن

Resolver ابتدا unified hunk را با LF/CRLF، context/add/delete و no-newline marker parse می‌کند. ترتیب resolution ثابت است: `ExactHunk → ExactHead → UniqueCrossFile`. تطبیق باید exact و یکتا باشد؛ چند match به `Ambiguous` و نبود match به `Missing` می‌رسد و برای inline location معتبر نیست.

اگر resolver قطعی شکست بخورد، model حداکثر یک `RelocationSuggestion(path, quote)` bounded می‌دهد. suggestion authority نیست و فقط وقتی معتبر می‌شود که host آن را دوباره روی head دقیقاً و به‌صورت یکتا resolve کند. model اجازهٔ line guess یا path خارج از allow-list ندارد.

رکورد anchor شامل finding/run provenance، head، version، method، lineها و hash مسیر/quote/contract است. CAS manifest و unique version جابه‌جایی، tamper و active resolution متناقض را رد می‌کنند؛ تکرار payload یکسان idempotent است.

Anchor معتبر فقط مکان شاهد را اثبات می‌کند، نه وجود defect. Citation validation و reflection مستقل همچنان لازم‌اند. publication guard برای `Ambiguous`, `Missing`, `Stale` inline discussion تولید نمی‌کند. UI فقط وضعیت فارسی را نشان می‌دهد و quote خام در metric/event نمایش داده نمی‌شود.
