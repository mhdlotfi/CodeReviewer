# اجرای ContextScout و ریویوکننده‌های تخصصی

تکمیل بعدی: [بخش ۶](agentic-stage-six.md) اکنون درخواست فرزند، محدودیت پایدار، FindingVerifier و جمع‌بندی مستقل را نیز متصل کرده است. Partial اجباریِ مرحلهٔ اولیه جای خود را به پوشش مبتنی بر محدوده و محدودیت واقعی داده است؛ candidate همچنان بدون verifier یافتهٔ نهایی نیست.

تسک ۶.۳ از `add-contextual-review-retrieval` اجرای taskهای ContextScout و DomainReviewer را به scheduler متصل می‌کند. سرویس `SpecialistAgentRunner` در DI ثبت شده است؛ `ReviewOrchestrator.RunChildrenAsync` فرزندان Ready را اجرا می‌کند و فراخوانی بعدی Advance نتیجهٔ آن‌ها را به planner می‌دهد. حالت معمول وب تا تکمیل موتور و UI همچنان Legacy است.

## مسیر اجرا

- ContextScout از مسیرهای تغییر، بازیابی lexical را از gateway آغاز می‌کند و می‌تواند از مدل، درخواست خواندن caller، قرارداد، interface یا تست خارج از Diff بگیرد. lexical شاهد ارتباط احتمالی است و call graph معنایی اعلام نمی‌شود.
- DomainReviewer صحت عملکرد، امنیت یا بیزینس، دستور مربوط به حوزه و شواهد مجاز را دریافت می‌کند. حوزه‌های دیگر موجود در پروفایل هم قابل تخصیص‌اند. نقش بیزینس قواعد نسخه‌دار، سناریوها، استثناها و authority را از GetBusinessRules می‌گیرد؛ اصول مهندسی جای معیار پذیرش محصول را نمی‌گیرند.
- پاسخ مدل، Tool یا Finish است. فقط ابزارهای خواندنی gateway با آرگومان ثبت‌شده، SHA، مسیر و بودجهٔ مجاز اجرا می‌شوند. Shell، publication، Usage جعلی یا VerifiedFinding بخشی از این قرارداد نیستند.
- خروجی نهایی شامل hypothesis یا finding candidate، refs، checked scope، unknownها و مصرف واقعی SQL است. در این مرحله coverage مستقل ارزیابی نشده و Partial باقی می‌ماند؛ candidate در جدول Findings یا حافظهٔ trusted به عنوان ایراد تأییدشده درج نمی‌شود.

## تخصیص مدل و اندازهٔ درخواست

یک مدل مجاز کافی است؛ ContextScout به مدل اصلی می‌رود. DomainReviewer، override مجاز حوزه را محترم می‌شمارد؛ بدون override، از حداکثر چهار مدل مجاز با capability سازگار، گزینهٔ مناسب را با ModelRoleSelector انتخاب می‌کند. snapshot توان، هویت اتصال، بودجهٔ task، دستور حوزه، سقف خروجی و timeout نقش در binding حفاظت‌شدهٔ session ثابت می‌شوند. مدل غیرفعال، مقصد خارج از مجموعهٔ مجاز یا credential revision تغییرکرده رد می‌شود.

ورودی ثابت و sectionهای کد/دانش با capability همان مدل اندازه‌گیری می‌شوند. شواهدی که جا نمی‌شوند با `ModelInputOmittedEvidenceOrKnowledge` گزارش می‌شوند؛ حذف متن به پوشش کامل تبدیل نمی‌شود. بودجهٔ request/task/run و ظرفیت endpoint از ModelBudgetStore مشترک می‌آیند. usage از ModelAttempts استخراج می‌شود؛ نبود اندازه‌گیری null است. مدل کوچک و بزرگ بدون تغییر دستی اندازهٔ chunk، در پاکت توان خود درخواست می‌گیرند.

## checkpoint و مرز اعتماد

task تخصصی همان AgentTask ساخته‌شده توسط scheduler است؛ task موازیِ مصنوعی برای ارسال مدل ایجاد نمی‌شود. tool و model turn در AgentSteps موجود checkpoint می‌شوند و بدنه با Data Protection حفاظت می‌شود. checkpoint موفقِ مرحله، task را زودتر Succeeded نمی‌کند؛ نتیجهٔ نهایی با RecordResult در session پذیرفته می‌شود. نتیجهٔ نهایی پذیرفته‌شده بدون درخواست مدل یا source دوباره خوانده می‌شود.

lease و heartbeat برای انتظار مدل و ابزار ادامه دارند. ACL، fingerprint مدل و شاهدهای تحویل‌شده پیش از ارسال و بعد از پاسخ دوباره کنترل می‌شوند. تغییر rule/context یا وضعیت حافظه نیز payload قبلی را معتبر نگه نمی‌دارد. tombstone، revoke، لغو و lease loss مانع پذیرش پاسخ دیررس می‌شوند. repair ساختار حداکثر یک بار و retry transient در سقف profile/بودجه انجام می‌شود؛ خروجی بریده به شکست صریح تبدیل می‌شود. [native tools و fallback پروتکل در ۶.۴](agentic-model-protocol.md) اضافه شده‌اند؛ guard سراسری novelty/depth در مرحلهٔ ۶.۵ باقی مانده است.

RunReadyAsync شکست تخصیص یک مدل را در همان task ثبت می‌کند و نقش مستقل دیگر ادامه می‌یابد. نبود شواهد مجاز، نبود دانش بیزینس و ابزار ناموجود موفقیت کامل تولید نمی‌کنند. حافظهٔ تاریخی data-only با label و نیاز به بازاعتبارسنجی باقی می‌ماند؛ شناسهٔ آن به شاهد Head تبدیل نمی‌شود.

## آزمون

```powershell
powershell -NoProfile -File tools/Test-AgenticFoundation.ps1 -Suite Specialists
```

fixture با SQL واقعی و HTTP مدل کنترل‌شده، یک مدل و دو مدل با پاکت‌های متفاوت، اجرای ContextScout و حوزه‌های correctness/security/business، کشف caller خارج از Diff، قضاوت بیزینس نامعلوم، مرجع جعلی، revoke حین fetch، tombstone حین پاسخ، عدم ارسال دوبارهٔ نتیجهٔ پذیرفته‌شده و ادامهٔ نقش مستقل پس از شکست تخصیص را بررسی می‌کند.

اعتبارسنجی: اجرای کامل سولوشن با SQL الزامی، ۲۹۱ آزمون موفق و صفر Skip داشت. پس از افزودن انتخاب خودکار مدل بدون override، suite نهایی Specialists شامل ۹ آزمون موفق و صفر Skip شد؛ build نهایی سولوشن هم صفر warning/error داشت. آزمون‌های مرحلهٔ مشترک Orchestrator نیز در اجرای کامل موفق بودند.

آزمون زنده با source و LLM ذخیره‌شده:

```powershell
$env:ConnectionStrings__CodeReviewer='Server=localhost;Database=CodeReviewer;Integrated Security=True;Encrypt=True;TrustServerCertificate=True;Connect Timeout=5'
dotnet run --project src/CodeReviewer.Web --no-build -- --TestSpecialists <ReviewId>
```

فقط در Development و پیش از اجرای worker وب است. هویت Windows/CONTROL دیتابیس و grant مخزن لازم است. seed و task تشخیصی از میزبان می‌آیند؛ source و مدل واقعی‌اند. این diagnostic با SHA ذخیره‌شدهٔ همان Review کار می‌کند و سلامت Head جدید MR را ادعا نمی‌کند. نتیجه فقط metadata و کد خطای مجاز چاپ می‌کند؛ کد مخزن، پاسخ و Unknownهای خام مدل چاپ نمی‌شوند. اجرای موقت پاک می‌شود و گزارش اصلی مقایسه می‌شود؛ Passed=false کد خروج ناموفق دارد و هیچ انتشار انجام نمی‌شود.

نتیجهٔ زندهٔ DMP در ۱۵ اکتبر ۲۰۲۶: GitLab برای commit/tree/file پاسخ ۲۰۰ داد و دو شاهد بازیابی شد. یک درخواست به LLM پاسخ ۲۰۰ گرفت ولی با سقف خروجی observed=۱۰۲۴ توکن TruncatedOutput شد. نتیجهٔ task برابر Failed/Partial، claims صفر و publication صفر بود؛ گزارش اصلی تغییر نکرد و اجرای موقت حذف شد. موفقیت ریویوی زنده یا کیفیت یافتن defect تأیید نشده است؛ این نتیجه جای gateهای ۴.۷ و ۱۲.۶ را نمی‌گیرد.
