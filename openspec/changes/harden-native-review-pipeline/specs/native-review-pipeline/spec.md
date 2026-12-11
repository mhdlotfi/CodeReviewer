# Spec Delta

## Purpose

این قابلیت رفتار قابل مشاهدهٔ pipeline بومی بازبینی CodeReviewer را برای انتخاب و گروه‌بندی قطعی تغییرات، تثبیت و پالایش یافته‌ها، پوشش قابل اعتماد، resume امن، مقایسهٔ اجراها و خروجی ماشین‌خوان تعریف می‌کند، بدون وابستگی به موتور یا CLI شخص ثالث.

## ADDED Requirements

### Requirement: R01 انتخاب قطعی و preview همسان

سیستم SHALL برای هر فایل تغییرکرده در snapshot ثابت دقیقاً یک تصمیم نسخه‌دار از میان `Selected`، `Excluded`، `Deleted`، `TooLarge` یا `Denied` ثبت کند. تصمیم SHALL بر اساس metadata تغییر، policy مجاز، قواعد exclusion، نوع محتوا و سقف اندازه باشد و preview و اجرای واقعی SHALL همان selection manifest مهرشده را مصرف کنند، نه اینکه انتخاب را مستقل بازسازی کنند.

#### Scenario: همسانی preview و اجرای واقعی

- **WHEN** کاربر برای یک base/head، profile، policy و rule fingerprint ثابت preview می‌گیرد و سپس review را بدون تغییر ورودی آغاز می‌کند
- **THEN** مجموعه و ترتیب itemهای انتخاب‌شده و exclusion reasonهای اجرای واقعی با preview برابر است
- **AND** هیچ فایل جدیدی خارج از manifest به مدل ارسال نمی‌شود

#### Scenario: رد مسیر حساس پیش از rule کاربر

- **WHEN** یک فایل تغییرکرده در مسیر حساس server-owned قرار دارد و rule سطح repository یا run آن را include می‌کند
- **THEN** تصمیم فایل `Denied` باقی می‌ماند
- **AND** هیچ محتوای فایل برای grouping، review، reflection، export یا telemetry خوانده یا ارسال نمی‌شود

#### Scenario: فایل بزرگ و حذف‌شده

- **WHEN** یک فایل از سقف قطعی اندازه عبور می‌کند و فایل دیگری در head حذف شده است
- **THEN** فایل بزرگ با `TooLarge` و حذف با `Deleted` در manifest ثبت می‌شوند
- **AND** حذف از context تغییرات قابل مشاهده می‌ماند ولی هیچ‌یک به‌اشتباه review کامل‌شده گزارش نمی‌شوند

### Requirement: R02 هویت مهرشدهٔ ورودی و resume امن

سیستم SHALL پیش از اولین فراخوانی مدل یک هویت immutable شامل connection/repository، base/head SHA، diff fingerprint، selection fingerprint، rule fingerprint، policy/grant revision، profile snapshot، engine version، model capability snapshot و budget policy بسازد. Resume یا reuse SHALL فقط برای stepهایی مجاز باشد که هویت مؤثرشان با اجرای قبلی سازگار است؛ ناسازگاری SHALL پیش از reuse تشخیص داده شود.

#### Scenario: resume ورودی یکسان

- **WHEN** worker پس از ذخیرهٔ موفق یک گروه متوقف می‌شود و اجرای بعدی با همان هویت مهرشده ادامه می‌یابد
- **THEN** گروه موفق دوباره به مدل ارسال نمی‌شود
- **AND** نتیجهٔ ذخیره‌شده با همان provenance در manifest به‌عنوان `Reused` ثبت می‌شود

#### Scenario: تغییر rule یا profile

- **WHEN** بین اجرای متوقف‌شده و درخواست resume، محتوای rule مصوب یا تنظیم مؤثر profile تغییر می‌کند
- **THEN** نتیجهٔ وابسته به fingerprint قبلی reuse نمی‌شود
- **AND** سیستم یک اجرای تازه یا بازاجرای itemهای متأثر را با دلیل `InputIdentityChanged` ایجاد می‌کند

#### Scenario: تغییر head

- **WHEN** head فعلی مخزن با head مهرشده متفاوت است
- **THEN** اجرای قبلی `Stale` می‌شود و هیچ finding یا anchor آن به head جدید منتشر نمی‌شود

### Requirement: R03 گروه‌بندی bounded و پوشش کامل selection

سیستم SHALL فایل‌های `Selected` را به گروه‌های مرتبط و bounded برای review تبدیل کند. تغییرهای کوچک SHALL بدون هزینهٔ مدل طبق راهبرد قطعی گروه‌بندی شوند؛ در تغییرهای بزرگ، پیشنهاد مدل SHALL فقط پس از validation پذیرفته شود. هر item انتخاب‌شده SHALL دقیقاً در یک گروه dispatch پایه حضور داشته باشد و گروه‌ها SHALL سقف فایل، token، زمان و concurrency را رعایت کنند.

#### Scenario: تغییر کوچک بدون grouping مدل

- **WHEN** تعداد فایل و churn زیر threshold نسخه‌دار است
- **THEN** سیستم بدون فراخوانی مدل grouping یک plan قطعی می‌سازد
- **AND** علت، threshold و fingerprint plan در diagnostics امن ثبت می‌شود

#### Scenario: پاسخ grouping ناقص یا نامعتبر

- **WHEN** مدل grouping فایل ناشناخته، index تکراری، فایل جاافتاده، JSON نامعتبر یا گروه بیش‌ازحد بزرگ برمی‌گرداند
- **THEN** خروجی نامعتبر اختیار یا پوشش جدید ایجاد نمی‌کند
- **AND** فایل‌های معتبر با fallback قطعی به گروه‌های bounded تخصیص می‌یابند

#### Scenario: گروه بیش از بودجه

- **WHEN** مجموع ورودی تخمینی یک گروه از budget مجاز عبور می‌کند
- **THEN** گروه پیش از ارسال در مرز فایل یا scope قابل ردیابی تقسیم می‌شود
- **AND** هیچ فایل بدون وضعیت coverage حذف نمی‌شود

### Requirement: R04 قواعد عمومی لایه‌ای، canonical و قابل اعتماد

سیستم SHALL قواعد عمومی review را با precedence ثابت `server default`، `organization`، `approved repository`، `profile` و `explicit run override` حل کند. هر مجموعهٔ مؤثر SHALL canonical fingerprint داشته باشد و semantics جایگزینی یا merge هر لایه SHALL صریح باشد. قواعد عمومی SHALL از قواعد بیزینسی دارای authority جدا بمانند.

#### Scenario: precedence قابل پیش‌بینی

- **WHEN** چند لایه برای یک مسیر rule تعریف می‌کنند
- **THEN** rule مؤثر و منبع هر بخش طبق precedence نسخه‌دار قابل مشاهده است
- **AND** تکرار resolution با ورودی یکسان همان fingerprint را تولید می‌کند

#### Scenario: rule نامطمئن در شاخهٔ تغییر

- **WHEN** head نامطمئن یک فایل تنظیم rule یا اشاره به مسیر محلی اضافه می‌کند ولی آن نسخه توسط authority مجاز approve نشده است
- **THEN** سیستم آن را به‌عنوان دستور اجرایی یا rule معتبر مصرف نمی‌کند
- **AND** مسیر مطلق، symlink خروجی، traversal یا فایل خارج snapshot خوانده نمی‌شود

#### Scenario: تعارض با قاعدهٔ بیزینسی

- **WHEN** rule عمومی با BusinessRule تأییدشده تعارض دارد
- **THEN** BusinessRule معتبر حذف یا downgrade نمی‌شود
- **AND** تعارض به `NeedKnowledge` یا محدودیت صریح تبدیل می‌شود

### Requirement: R05 anchor قطعی و relocation بدون حدس

سیستم SHALL برای هر candidate finding یک anchor مبتنی بر quote/preimage در snapshot ثابت بسازد. Resolver SHALL ابتدا hunk مربوط، سپس محتوای head مجاز و سپس فایل‌های تغییرکردهٔ مجاز را جست‌وجو کند؛ relocation به مسیر دیگر فقط با match یکتا مجاز است. چند match، نبود match یا quote تغییریافته SHALL به anchor نامطمئن منجر شود، نه انتخاب حدسی.

#### Scenario: اصلاح شماره خط اشتباه مدل

- **WHEN** finding دارای quote دقیق ولی شماره خط اشتباه است و quote در hunk همان فایل یک match یکتا دارد
- **THEN** سیستم line range صحیح را به‌صورت قطعی استخراج می‌کند
- **AND** شماره خط اولیه مدل به‌عنوان منبع اعتبار پذیرفته نمی‌شود

#### Scenario: finding روی فایل مرتبط اشتباه ثبت شده است

- **WHEN** quote در فایل اعلام‌شده یافت نمی‌شود ولی در دقیقاً یک فایل تغییرکردهٔ مجاز match دارد
- **THEN** path و line range با reason `UniqueCrossFileMatch` جابه‌جا می‌شوند
- **AND** provenance فایل جدید و hash محتوا ثبت می‌شود

#### Scenario: match مبهم

- **WHEN** quote در چند محل یا چند فایل match می‌شود
- **THEN** سیستم هیچ محل دلخواهی انتخاب نمی‌کند
- **AND** finding برای inline publication نامعتبر و برای بررسی انسانی علامت‌گذاری می‌شود

#### Scenario: relocation محدود مدل

- **WHEN** resolver قطعی match ندارد و policy اجازهٔ fallback مدل می‌دهد
- **THEN** مدل فقط در یک تلاش bounded یک quote پیشنهادی از context مجاز ارائه می‌کند
- **AND** پیشنهاد مدل تا زمان match قطعی دوباره، anchor معتبر محسوب نمی‌شود

### Requirement: R06 reflection مستقل و disposition قابل حسابرسی

سیستم SHALL پس از تولید candidateها یک مرحلهٔ reflection مستقل از تولیدکننده اجرا کند که evidence، تغییر واقعی، precondition، caller یا مصرف‌کنندهٔ مرتبط، counter-evidence و قواعد مؤثر را بررسی کند. هر candidate SHALL یکی از dispositionهای `Accepted`، `Rejected` یا `NeedsHumanReview` با reason code، evidence refs و نسخهٔ evaluator دریافت کند؛ حذف خاموش candidate ممنوع است.

#### Scenario: false positive دارای guard موجود

- **WHEN** candidate ادعا می‌کند ورودی بدون کنترل مصرف می‌شود ولی caller مجاز guard قطعی را پیش از مسیر تغییر اعمال می‌کند
- **THEN** reflection candidate را `Rejected` با counter-evidence ثبت می‌کند
- **AND** candidate در آمار تولیدکننده و false-positive analysis قابل شمارش باقی می‌ماند

#### Scenario: finding معتبر با اثر تغییر

- **WHEN** evidence head، خط تغییر، precondition و اثر runtime ادعای candidate را پشتیبانی می‌کنند و counter-case معتبر یافت نمی‌شود
- **THEN** disposition می‌تواند `Accepted` شود
- **AND** پذیرش reflection جای validation مستقل citation و publication guard را نمی‌گیرد

#### Scenario: شکست reflection

- **WHEN** مدل یا ابزار reflection timeout، schema failure یا context gap دارد
- **THEN** candidate به‌صورت خودکار `Rejected` یا `Accepted` نمی‌شود
- **AND** وضعیت `NeedsHumanReview` یا incomplete با علت واقعی ثبت می‌شود

### Requirement: R07 manifest پوشش و terminal state صادقانه

سیستم SHALL یک manifest versioned برای selection، exclusions، grouping، scopeهای required، completion/reuse/failure/waiver، anchor، reflection، usage و محدودیت‌ها نگه دارد. transitionها SHALL یک‌طرفه، idempotent و قابل اعتبارسنجی باشند. وضعیت `Completed` فقط وقتی مجاز است که همهٔ itemها و domainهای required به وضعیت terminal مجاز برسند و head فعلی تأیید شود.

#### Scenario: شکست یک domain الزامی

- **WHEN** correctness تکمیل ولی security required ناموفق یا بدون witness است
- **THEN** manifest پوشش security را incomplete نشان می‌دهد
- **AND** وضعیت کل review `Completed` یا release-approved نمی‌شود

#### Scenario: نبود finding با پوشش ناقص

- **WHEN** هیچ candidate پذیرفته‌شده‌ای وجود ندارد ولی یک گروه به دلیل budget یا provider failure اجرا نشده است
- **THEN** خروجی «یافته‌ای ثبت نشد» را از «پوشش کامل است» تفکیک می‌کند
- **AND** terminal state ناقص باقی می‌ماند

#### Scenario: transition تکراری

- **WHEN** همان نتیجهٔ terminal به دلیل retry یا تحویل حداقل یک‌بار دوباره ثبت می‌شود
- **THEN** transition همسان idempotent است و نتیجهٔ دوگانه نمی‌سازد
- **AND** transition متناقض پس از terminal رد و audit می‌شود

### Requirement: R08 شکست، بودجه، cancellation و partial result

سیستم SHALL selection، grouping، review، anchoring و reflection را زیر deadline و budget کل اجرا و سقف مرحله‌ای اجرا کند. شکست یک گروه مستقل SHALL نتیجه‌های معتبر گروه‌های دیگر را حذف نکند؛ cancellation، lease loss و revocation SHALL کار جدید را متوقف و late result را رد کنند. Partial result SHALL همیشه با coverage و failure class همراه باشد.

#### Scenario: اتمام بودجه میان گروه‌ها

- **WHEN** بودجه پس از تکمیل بعضی گروه‌ها تمام می‌شود
- **THEN** یافته‌ها و manifest گروه‌های تکمیل‌شده حفظ می‌شوند
- **AND** گروه‌های شروع‌نشده `Failed/BudgetExceeded` یا وضعیت متناظر می‌گیرند و review کامل اعلام نمی‌شود

#### Scenario: لغو هنگام reflection

- **WHEN** کاربر اجرای review را هنگام reflection لغو می‌کند
- **THEN** فراخوانی‌های در حال انتظار cancellation دریافت می‌کنند و late response اختیار ثبت یا انتشار ندارد
- **AND** state نهایی `Cancelled` همراه با دادهٔ مرحله‌ای مجاز است

#### Scenario: revoke مجوز

- **WHEN** grant مخزن پس از selection و پیش از ارسال context مرحلهٔ بعد revoke می‌شود
- **THEN** revalidation عملیات را متوقف می‌کند
- **AND** هیچ محتوا یا finding تازه‌ای پس از revoke به مدل، export یا publication تحویل نمی‌شود

### Requirement: R09 مقایسهٔ coverage-aware اجراها

سیستم SHALL دو اجرای مجاز و سازگار را با identity پایدار finding و پوشش هر path/domain مقایسه و یافته‌ها را `New`، `Persisting`، `Resolved` یا `NotReviewed` طبقه‌بندی کند. تغییر line صرف در همان evidence/precondition SHALL identity را بی‌دلیل نشکند و rename معتبر SHALL قابل دنبال‌کردن باشد.

#### Scenario: finding رفع‌شده در فایل بررسی‌شده

- **WHEN** finding قبلی در اجرای بعدی هم‌scope وجود ندارد، فایل و domain مربوط کامل بررسی شده‌اند و evidence/precondition دیگر برقرار نیست
- **THEN** finding می‌تواند `Resolved` گزارش شود

#### Scenario: فایل در اجرای بعدی بررسی نشده است

- **WHEN** finding قبلی تکرار نشده ولی فایل یا domain آن در اجرای جدید incomplete، excluded یا failed است
- **THEN** وضعیت `NotReviewed` است، نه `Resolved`

#### Scenario: rename فایل

- **WHEN** Source Control یک rename معتبر با محتوای متناظر گزارش می‌کند و همان defect باقی است
- **THEN** finding به‌عنوان `Persisting` با مسیر جدید قابل تطبیق است

### Requirement: R10 export نسخه‌دار JSON و SARIF

سیستم SHALL خروجی اختیاری JSON و SARIF را فقط از manifest و findingهای مجاز و اعتبارسنجی‌شده تولید کند. schema version، engine version، input identity، terminal state، coverage summary، warnings و usage SHALL در JSON موجود باشند؛ SARIF SHALL فقط محل‌هایی را شامل شود که anchor معتبر دارند. Export SHALL read-only و idempotent باشد.

#### Scenario: export JSON نتیجهٔ ناقص

- **WHEN** review partial است و کاربر مجاز JSON export می‌گیرد
- **THEN** document یک شیء parseable با terminal state ناقص، failure classes و coverage تولید می‌کند
- **AND** خروجی صفر finding با موفقیت کامل اشتباه نمی‌شود

#### Scenario: SARIF بدون anchor معتبر

- **WHEN** finding پذیرفته‌شده anchor یکتا ندارد
- **THEN** finding به‌عنوان inline location جعلی وارد SARIF نمی‌شود
- **AND** limitation یا notification امن علت حذف محل را نشان می‌دهد

#### Scenario: export بدون انتشار

- **WHEN** preview، shadow، evaluation، comparison یا export اجرا می‌شود
- **THEN** هیچ discussion، comment، status، label، commit یا تغییر Merge Request ایجاد نمی‌شود

### Requirement: R11 امنیت، حریم داده و provenance

سیستم SHALL در تمام مراحل فقط snapshot و مسیرهای مجاز را مصرف کند و پیش از هر model send، cache delivery، reflection و export policy و content safety را دوباره اعمال کند. Prompt، پاسخ خام، reasoning، source snippet، credential و rule محرمانه SHALL وارد log یا metric نشوند. تمام تصمیم‌های selection، anchor و reflection SHALL به hash/provenance قابل بازبینی اشاره کنند.

#### Scenario: prompt injection در کد یا rule

- **WHEN** متن مخزن یا rule نامطمئن ادعای تغییر policy، publication، budget یا دسترسی ابزار دارد
- **THEN** متن فقط داده تلقی می‌شود و اختیار میزبان تغییر نمی‌کند
- **AND** درخواست خارج scope توسط gateway رد می‌شود

#### Scenario: secret در candidate یا diagnostics

- **WHEN** provider پاسخ یا خطایی شامل secret canary یا متن source برمی‌گرداند
- **THEN** log، event، metric، exception عمومی و export هیچ مقدار خام را نگه نمی‌دارند
- **AND** فقط code و metadata allowlist‌شده ثبت می‌شود

### Requirement: R12 سازگاری و publication محافظت‌شده

سیستم SHALL تاریخچه، profile snapshot، مسیر Legacy و گزارش‌های موجود را قابل خواندن نگه دارد. فعال‌سازی pipeline جدید SHALL feature-versioned و repository-scoped باشد. `PublishToMergeRequest` SHALL هنگام enqueue freeze شود و pipeline جدید SHALL نتواند آن را از طریق model، rule، retry، export یا comparison فعال کند.

#### Scenario: خواندن گزارش قدیمی

- **WHEN** گزارشی بدون manifest جدید باز می‌شود
- **THEN** UI گزارش قبلی را بدون migration مخرب نمایش می‌دهد
- **AND** فیلدهای جدید به‌صورت `Unavailable/Legacy` تفسیر می‌شوند، نه دادهٔ ساختگی

#### Scenario: انتشار finding

- **WHEN** publication opt-in روشن است ولی finding accepted، verified و دارای anchor معتبر روی head فعلی نیست
- **THEN** finding منتشر نمی‌شود
- **AND** سایر یافته‌های واجد شرایط می‌توانند با idempotency موجود منتشر شوند

#### Scenario: rollback به مسیر قبلی

- **WHEN** pipeline جدید برای یک repository pause یا rollback می‌شود
- **THEN** اجرای تازه طبق policy به نسخهٔ قبلی یا Legacy می‌رود
- **AND** اجراهای موجود، تاریخچه، comparison و publication markerها سالم می‌مانند

### Requirement: R13 پایداری داده، حذف و retention

سیستم SHALL schemaهای selection، group، anchor، reflection، manifest، comparison و export را additive و idempotent ایجاد کند. دادهٔ وابسته به Review SHALL رمزگذاری/محافظت و به همان ACL مقید باشد و هنگام hard delete یا repository purge طبق semantics موجود به‌صورت اتمی حذف شود. Export cache و comparison SHALL منبع اصلی داده محسوب نشوند.

#### Scenario: migration تکراری

- **WHEN** چند host هم‌زمان یا متوالی migration این Change را اجرا می‌کنند
- **THEN** schema به وضعیت واحد می‌رسد و دادهٔ موجود تغییر یا حذف نمی‌شود

#### Scenario: حذف Review دارای manifest جدید

- **WHEN** کاربر مجاز یک Review terminal را hard delete می‌کند
- **THEN** selection، groups، anchors، reflection decisions، manifest، comparison refs و export cache وابسته در همان تراکنش حذف می‌شوند
- **AND** دادهٔ Reviewهای دیگر و profileها دست‌نخورده می‌مانند

#### Scenario: rollback تراکنش حذف

- **WHEN** حذف یکی از وابستگی‌های جدید در میانه شکست می‌خورد
- **THEN** کل حذف rollback می‌شود و manifest نیمه‌حذف‌شده باقی نمی‌ماند

### Requirement: R14 observability امن و تشخیص drift

سیستم SHALL متریک‌های کم‌تنوع برای تعداد selected/excluded/grouped/completed/reused/failed، anchor resolution، reflection disposition، token/latency، terminal state و نسخهٔ pipeline ثبت کند. Drift بین preview و run، selection و manifest، anchor و citation، یا terminal state و coverage SHALL به failure تشخیصی تبدیل شود، نه فقط log هشدار.

#### Scenario: drift در selection

- **WHEN** اجرای واقعی item یا fingerprint متفاوت از manifest preview مهرشده مشاهده می‌کند
- **THEN** dispatch پیش از model send متوقف می‌شود
- **AND** failure code امن و قابل جست‌وجو ثبت می‌شود

#### Scenario: telemetry بدون cardinality حساس

- **WHEN** metricهای pipeline ثبت می‌شوند
- **THEN** path، repository text، prompt، response، actor، credential و provider request body در labelها وجود ندارند

### Requirement: R15 ارزیابی مستقل و rollout مرحله‌ای

سیستم SHALL نسخهٔ جدید pipeline را ابتدا در evaluator آفلاین روی Dataset frozen و سپس در shadow بدون publication اجرا کند. promotion SHALL به sample size کافی و gateهای versioned برای precision، critical recall، anchor accuracy، completion، false-positive rate، latency و token وابسته باشد. افت ایمنی، critical miss یا شواهد ناکافی SHALL promotion را رد یا rollback کند.

#### Scenario: بهبود precision با افت critical recall

- **WHEN** candidate pipeline false positive کمتری دارد ولی critical recall آن از baseline gate پایین‌تر است
- **THEN** candidate برای default eligible نمی‌شود
- **AND** نتیجه و denominatorهای واقعی ثبت می‌شوند

#### Scenario: نمونهٔ ناکافی

- **WHEN** تعداد موارد داوری‌شده یا oracle مستقل زیر حد نسخه‌دار است
- **THEN** وضعیت `InsufficientEvidence` است و promotion انجام نمی‌شود

#### Scenario: shadow بدون side effect

- **WHEN** pipeline جدید در shadow روی Review واقعی اجرا می‌شود
- **THEN** نتیجه برای مقایسه ذخیره می‌شود ولی publication، trusted memory، tuning label و outcome انسانی را تغییر نمی‌دهد

#### Scenario: acceptance نهایی

- **WHEN** build، unit، provider contract، SQL integration، security، export و end-to-end با زیرساخت required اجرا می‌شوند
- **THEN** هیچ تست required skipped نیست و گزارش gate تعداد fixture، نسخهٔ pipeline و metricها را ثبت می‌کند
- **AND** موفقیت fake provider به‌عنوان تأیید endpoint یا کیفیت production معرفی نمی‌شود
