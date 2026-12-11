# بازیابی متن مرتبط با بودجهٔ محدود

`LexicalRepositoryRetriever` مسیر، symbol و keyword را در head/base مجاز جست‌وجو می‌کند. cache این مسیر نسخهٔ index برابر ۲ دارد؛ cache قبلیِ تمام‌فایلی با آن مخلوط نمی‌شود. حالت پیش‌فرض on-demand است: manifest محدود خوانده، فایل‌های با امتیاز مسیری بالاتر زودتر دریافت و متن فایل‌ها برای referenceهای symbol جست‌وجو می‌شود. فایل caller با نام متفاوت نیز در محدودهٔ جست‌وجوی محتوا پیدا می‌شود. نبود manifest، خواندن مسیرهای صریح مجاز را متوقف نمی‌کند؛ نتیجه همچنان Partial است.

رتبه‌بندی قطعی و دارای reason است: مسیر تغییرکرده، نام مرتبطِ interface/test، تطبیق identifier کامل و keyword. ترتیب مساوی با هزینهٔ برآوردشده، مسیر ordinal و بازهٔ خطوط شکسته می‌شود. در inventory ناقص، حداکثر دو زیرپوشه از فراوانی ancestor مسیرهای تغییر انتخاب و با همان SHA خوانده می‌شوند؛ complete بودن زیرپوشه معادل کامل بودن مخزن نیست. ترتیب خواندن میان فایل‌های Diff و فایل‌های بیرون آن گردش می‌کند تا Diff بزرگ تمام بودجه را نگیرد. هر tree call همچنان سقف policy و تعداد درخواست خود را رعایت می‌کند. تطبیق متن فرضیهٔ ارتباط است؛ semantic call graph یا تأیید defect محسوب نمی‌شود. کشف فایل‌هایی خارج از سقف inventory/read تضمین نمی‌شود.

بخش‌بندی C# بلوک کامل declaration را با brace matching پس از حذف رشته و comment می‌گیرد؛ symbolهای تو‌در‌تو و فاصله‌های میان آن‌ها بدون نسخه‌های هم‌پوشان ذخیره می‌شوند. Markdown بر اساس section تقسیم می‌شود. این کار compiler analysis نیست؛ raw literal یا نبود بلوک قابل تشخیص به کل فایل برمی‌گردد. بخش بزرگ برای جا شدن در بودجه بی‌صدا بریده نمی‌شود؛ ممکن است حذف شود و نتیجه Partial شود.

packing سقف تعداد فایل و برآورد توکن UTF-8 متن، مسیر و framing را رعایت می‌کند؛ بخش تکراری و هم‌پوشان حذف می‌شود. خروجی هم مانند خواندن میان Diff و زمینهٔ مرتبط گردش می‌کند؛ قطعه‌های فقط brace/whitespace شاهد مرتبط محسوب نمی‌شوند. سقف از effective policy بیشتر نمی‌شود. رشد چند manifest ناقصِ متوالی هم سقف فایل snapshot را رعایت می‌کند؛ عبور از آن transaction را rollback و context موجود را با Partial و `CacheCapacity` برمی‌گرداند. قطعی، inventory ناقص، فایل خوانده‌نشده یا حذف به دلیل بودجه، پوشش کامل نمی‌گیرند. هزینهٔ اعلام‌شده تخمین محافظه‌کارانهٔ ورودی است؛ prompt کامل در dispatch با حسابداری مدل دوباره بررسی می‌شود. cancellation و grant پیش از fetch/cache و پیش از تحویل کنترل می‌شوند. نتیجه دارای SHA، path، range، hash و source kind است و می‌تواند با `LinkEvidence` به اجرای معتبر متصل شود.

این سرویس در DI ثبت شده ولی هنوز به prompt، Orchestrator و UI ریویو متصل نیست. [پالایش محتوای حساس و مرز تحویل](agentic-evidence-safety.md) در تسک ۴.۵ اضافه شده است؛ citation gateway در تسک ۴.۷ تکمیل می‌شود.

## پذیرش کنترل‌شده

```powershell
powershell -NoProfile -File tools/Test-AgenticFoundation.ps1 -Suite LexicalRetrieval
dotnet test CodeReviewer.slnx
```

این gate از SQL واقعی و سورس‌کنترل شبیه‌سازی‌شده استفاده می‌کند؛ caller/interface/test خارج از Diff، cache reuse، dedup، ترتیب قطعی، بودجهٔ کوچک، outage/resume، base، لغو و revoke در میانه آزموده می‌شوند. فقدان SQL یا Skip آزمون ضروری gate را رد می‌کند.

## آزمون سرویس واقعی

این diagnostic فقط در Development و با انتخاب صریح مخزن/اجرای ذخیره‌شده است. خواندن سرویس واقعی و chunk/ranking/packing را می‌آزماید؛ grant تولیدی، cache محتوا، صف، مدل و انتشار را تغییر نمی‌دهد. بنابراین خروجی `ProductionAclAndCacheTested=false` دارد؛ آزمون SQL جداگانه مسئول آن بخش‌هاست. هیچ کد، Diff، credential یا پاسخ خام چاپ نمی‌شود. مسیر expected از oracle انسانی یا بررسی مستقل تعیین می‌شود و به candidateها اضافه نمی‌شود؛ فقط پس از packing بررسی می‌شود. head در پایان دوباره خوانده می‌شود.

```powershell
dotnet run --project src/CodeReviewer.Web --no-build --launch-profile http -- --InspectLexicalReview <ReviewId> --LexicalSymbols <Symbol1,Symbol2> --ExpectedEvidencePath <RepositoryRelativePath> --Logging:LogLevel:System.Net.Http.HttpClient Warning
```

بودجهٔ این smoke: ۱۸۰ ثانیه، حداکثر پنج صفحهٔ Diff بیست‌تایی، inventory اولیه حداکثر هزار فایل و شانزده درخواست، حداکثر دو inventory زیرپوشه هر کدام هزار فایل و هشت درخواست، حداکثر دوازده خواندن فایل ۶۴KiB، ده فایل خروجی و تخمین شش‌هزار توکن. خروجی Partial موفقیت جست‌وجوی کامل محسوب نمی‌شود؛ exit صفر فقط دریافت شاهد، ثابت بودن head، نبود شکست فایل و پیداشدن expected در صورت تعیین را می‌گوید. خطای سرویس با metadata کوتاه و exit غیرصفر ثبت می‌شود.

## نتیجهٔ واقعی DMP در ۲۰۲۶-۱۰-۱۴

با انتخاب کاربر، MR شمارهٔ ۸ مخزن ۲۳ از اتصال ذخیره‌شده آزموده شد. MR merge شده بود و SHA فعلی `52c88cd0a54c1a6f1d5ddcd191070b7ff692b618` با SHA ریویوی قدیمی تفاوت داشت؛ فایل‌ها از SHA فعلی خوانده و در پایان ثابت بودن آن تأیید شد. oracle مستقل از tree محلی همان commit انتخاب شد: interface `ISettingQueryRepository` در Contracts/Settings/Repositories خارج از Diff است.

اولین اجرا در دریافت Diff timeout سی‌ثانیه‌ای داشت. اجرای بعد با صفحه‌های کوچک‌تر Diff را دریافت کرد، ولی بودجهٔ خروجی به قطعه‌های Diff اختصاص یافت و oracle در نتیجه نبود؛ این اجرا قبول گزارش نشد. پس از گردش بودجه در مرحلهٔ خواندن و packing، اجرای مستقیم با گزینهٔ موقت `--SourceControlConnections:UseProxy false` موفق شد: ۱۲ خواندن فایل، صفر شکست فایل، ۴۷ فایل metadata در دو زیرپوشهٔ Settings با coverage زیرپوشه Complete، تخمین خروجی ۵۹۷۳ توکن، `StableHead=true` و `ExpectedOutsideDiffFound=true`. interface مورد انتظار با بازهٔ خطوط ۸–۱۳ و SHA/hash واقعی در خروجی بود؛ `ISettingCommandRepository` نیز پیدا شد. مقدار oracle فقط بعد از packing بررسی شد و در candidateها درج نشد.

coverage کل همچنان Partial بود؛ inventory کل مخزن و همهٔ قطعه‌ها در بودجه جا نگرفتند. این آزمون سلامت دائمی شبکه، کیفیت یافته/patch یا پوشش تمام مخزن را ثابت نمی‌کند. تفاوت یک اجرای پراکسی و مستقیم علت قطعی timeout را ثابت نمی‌کند و هیچ تنظیم پراکسی تولیدی تغییر نکرد. در این smoke کد DMP به LLM فرستاده نشد، دادهٔ منبع cache نشد و چیزی روی MR منتشر نشد.
