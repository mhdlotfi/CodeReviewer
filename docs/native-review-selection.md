# انتخاب و پیش‌نمایش Native Review

Selection یک تابع قطعی است و برای تمام changed itemها—نه فقط فایل‌های انتخاب‌شده—رکورد می‌سازد. ترتیب gateها ثابت است: deny امنیتی، binary/provider-size، حذف، include/exclude تأییدشده، generated/noise، capability و token ceiling. include هرگز `Denied` را override نمی‌کند؛ فایل حذف‌شده dispatch نمی‌شود و `TooLarge` required بدون waiver مانع completion است.

stateها:

- `Selected`: وارد grouping و dispatch می‌شود.
- `Excluded`: با reason code صریح کنار گذاشته شده و فقط exclusion قابل waiver است.
- `Deleted`: برای coverage ثبت می‌شود ولی به مدل ارسال نمی‌شود.
- `TooLarge`: باید split/waive شود؛ نادیده‌گرفتن آن موفقیت کامل نیست.
- `Denied`: مسیر حساس است و نه preview متن آن را می‌خواند و نه include آن را بازمی‌گرداند.

مسیرها با separator `/` و Unicode NFC canonical می‌شوند؛ diff برای hash به LF و NFC تبدیل می‌شود. ترتیب ورودی روی selection fingerprint و input identity اثر ندارد. پس از seal، افزودن path یا تغییر diff hash با `SelectionDrift` متوقف می‌شود.

کامپوننت `NativeReviewPreview` مجموعه، ترتیب، reason و گروه‌های همان manifest sealed را فارسی نمایش می‌دهد. Preview فقط `SelectAndSeal` را اجرا می‌کند، model call و publication ندارد. waiver نیازمند نقش Admin، grant جاری و دلیل است؛ audit فقط hash actor/reason را نگه می‌دارد و path/source text وارد event امن نمی‌شود.
