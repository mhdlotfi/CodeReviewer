# اتصال agentهای محلی با ACP

CodeReviewer برای agentهای محلی از **Agent Client Protocol v1** استفاده می‌کند. در این روش نام ابزار در کد hard-code نمی‌شود؛ هر برنامه‌ای که ACP را روی stdio پیاده کند با ثبت فرمان و آرگومان‌هایش قابل استفاده است. خود agent مالک login، credential و session سرویسش می‌ماند و CodeReviewer هیچ API key آن را ذخیره نمی‌کند.

## نمونه تنظیمات

| ابزار | فرمان | آرگومان‌ها |
| --- | --- | --- |
| OpenCode | `opencode` | `["acp"]` |
| Codex از طریق adapter رسمی ACP | `npx` | `["-y","@agentclientprotocol/codex-acp"]` |
| agent دیگر | نام یا مسیر executable | آرایه آرگومان‌های ACP همان agent |

CodeReviewer هنگام ساخت session، گزینه‌های config که agent اعلام می‌کند (مثل `model`) را می‌خواند و اگر agent فهرست مدل بدهد، همان فهرست در تنظیمات قابل انتخاب است. مدل انتخابی در session با `session/set_config_option` اعمال می‌شود. اگر agent هیچ مدلی اعلام نکند، مقدار داخلی `account-default` ذخیره می‌شود و تصمیم مدل به حساب فعال خود agent واگذار می‌ماند. فهرست عمومی agentها و شیوه توزیع آن‌ها در [ACP Registry](https://cdn.agentclientprotocol.com/registry/v1/latest/registry.json) منتشر می‌شود؛ نسخه فعلی CodeReviewer نصب registry را خودکار نمی‌کند و فرمان را دستی می‌گیرد.

## قرارداد ارتباط

هر درخواست در یک پوشه موقت مستقل اجرا می‌شود. CodeReviewer:

1. process را بدون shell و با argumentهای مجزا اجرا می‌کند؛
2. پیام‌های newline-delimited JSON-RPC 2.0 را روی stdin/stdout ردوبدل می‌کند؛
3. با `initialize` نسخه ۱ و capabilityها را مذاکره می‌کند؛
4. با `session/new` یک session در پوشه موقت می‌سازد؛
5. prompt را با `session/prompt` می‌فرستد و `agent_message_chunk`های `session/update` را جمع می‌کند؛
6. در cancellation اعلان `session/cancel` می‌فرستد و process را متوقف می‌کند.

CodeReviewer قابلیت file-system یا terminal را به agent اعلام نمی‌کند و درخواست permission را با `cancelled` پاسخ می‌دهد. agent همچنان process محلی همان کاربر است؛ فقط فرمان‌های مورد اعتماد را ثبت کنید.

## پیش‌نیازها و عیب‌یابی

- فرمان باید در `PATH` همان processای باشد که CodeReviewer را اجرا می‌کند، یا مسیر مطلق executable داده شود. در ویندوز shimهای npm ترجیحاً با `.cmd` یا مسیر کامل `.exe` ثبت شوند؛ shim `.ps1` هنگام redirect شدن stdin منتظر بسته‌شدن pipe می‌ماند و پاسخ نمی‌دهد.
- login باید برای همان کاربر سیستم انجام شده باشد؛ login حساب دسکتاپ در IIS Application Pool یا Windows Service با هویت دیگر قابل استفاده نیست.
- آرگومان‌ها باید یک آرایه JSON باشند، نه command line آزاد؛ برای مثال `["acp"]`.
- دکمه «دریافت مدل‌ها از agent» پیش از ذخیره، `initialize` و `session/new` را واقعی اجرا می‌کند و قرارداد ACP، executable نهایی، نسخهٔ agent، مدل فعال حساب، روش‌های login اعلام‌شده و پشتیبانی از انتخاب مدل را نمایش می‌دهد. همین داده‌ها مبنای آماده‌سازی زیرساخت هستند.
- دکمه «آزمایش مدل ذخیره‌شده» یک turn واقعی ACP می‌فرستد و ممکن است از سهمیه حساب استفاده کند.
- خطای `Authentication` معمولاً از `session/new` با کد استاندارد `-32000` می‌آید؛ login را در خود agent کامل کنید.
- اگر agent پیش از پاسخ بسته شود، کد خروج و راهنمای بررسی آرگومان/login نمایش داده می‌شود ولی محتوای stdout/stderr آن در پیام خطا تکرار نمی‌شود.
- اگر agent روی stdout دادهٔ غیر-JSON بنویسد (banner یا لاگ)، ACP نقض می‌شود؛ خروجی تشخیصی ابزار باید به stderr برود.
