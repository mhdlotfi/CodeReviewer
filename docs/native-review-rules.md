# قواعد Native Review

قواعد عمومی با `BusinessRule` یکی نیستند. قواعد عمومی نحوهٔ بازبینی، domain و الگوی مسیر را تعیین می‌کنند؛ BusinessRule فقط از منبع versioned و با authority صریح می‌آید. prompt این دو type و authority را جدا نگه می‌دارد و تعارض با rule تأییدشده را به‌صورت `NeedKnowledge` گزارش می‌کند؛ مدل اجازه ندارد authority جدید بسازد.

ترتیب precedence از پایین به بالا `Server → Organization → Repository → Profile → Run` است. `Replace` مقدار پایین‌تر با همان id را جایگزین می‌کند؛ `MergeWithLower` متن و path globهای canonical را ادغام می‌کند. fingerprint از ترتیب canonical ساخته می‌شود و توضیح resolution شامل layer/version/id است، نه متن محرمانه.

Rule سازمان یا مخزن فقط با نقش Admin، grant جاری و version تازه ثبت می‌شود. رکوردها immutable و payloadها protected هستند؛ نسخهٔ run جاری پس از تغییر registry عوض نمی‌شود. تغییر fingerprint فقط itemهایی را invalidate می‌کند که path آن‌ها با pattern تغییرکرده match شود.

فایل rule داخل repository خودکار معتبر نیست. importer ابتدا path نسبی، traversal، symlink، head ثابت، policy path و sensitive-path را بدون read رد می‌کند؛ سپس محتوای bounded را فقط به‌عنوان candidate بدون اثر اجرایی hash می‌کند. approval جدا لازم است.

نمای `NativeReviewRulesView` فقط layer، version، source reference و تعداد rule را نشان می‌دهد و متن protected را render نمی‌کند.
