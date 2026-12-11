# قواعد نسخه‌دار و زمینهٔ پروژه

تسک ۴.۶ `add-contextual-review-retrieval` قواعد دارای RuleId/version، منبع، authority، feature/path، معیار پذیرش، استثنا و سناریو را اضافه می‌کند. BusinessRuleVersions مشترک مخزن است؛ حذف یک Review تاریخچهٔ قواعد را پاک نمی‌کند. payload هر نسخه با Data Protection و purpose مقید به اتصال، مخزن، RuleId و version محافظت می‌شود. migration additive و idempotent است.

`ProjectContext.ForFile` اکنون معماری، boundaries، مسیرهای قابلیت، روابط، سناریوها و استثناها را نگه می‌دارد. collectionها کپی می‌شوند؛ پاک‌کردن یک projection دادهٔ اصلی را تغییر نمی‌دهد. `ProjectFeature.Exceptions` برای JSON تاریخی مقدار پیش‌فرض خالی دارد.

## منبع و اعتبار

ورود ProjectContext و متن BusinessRules پروفایل به‌طور پیش‌فرض Hypothesis است؛ وجود متن در دیتابیس، نام «قاعده» یا ادعای مدل تأیید مالک محسوب نمی‌شود. import تکراریِ یک منبع و hash نسخهٔ جدید نمی‌سازد. تغییر authority یا محتوا فقط با grant مخزن و نقش Admin ممکن است و نسخهٔ تازه ثبت می‌کند؛ expectedVersion از overwrite هم‌زمان جلوگیری می‌کند. متن استخراج‌شده از repository document نیز بدون approval معتبر، قطعی نمی‌شود.

قواعد دستی owner با approval صریح VerifiedRule می‌شوند. هویت ثبت‌کننده را سرور از principal می‌گیرد. مدل ورودی authority/actor به API ثبت نمی‌دهد. ruleهای engineering و معیارهای اختصاصی business category جدا دارند؛ تأیید SOLID یا Onion به معنی دانستن رفتار محصول نیست.

`BusinessKnowledgeRetriever` scope، سیاست BusinessRule، exclusion مسیر و grant را قبل خواندن و قبل تحویل دوباره کنترل می‌کند. قواعد latest و متناسب با feature/path انتخاب می‌شوند. منبع legacy تغییرکرده یا حذف‌شده، approval متن قبلی را به متن جدید انتقال نمی‌دهد؛ `RuleSourceChanged` تولید می‌شود. محتوای حساس رد می‌شود.

تعارض دو قاعدهٔ مصوب دارای DecisionKey یکسان و معیار/استثنا/سناریوی متفاوت `NeedKnowledge` می‌دهد. DecisionKey شناسهٔ صریح تصمیم است؛ این مقایسه اثبات semantic تناقض تمام جملات نیست. نبود قاعدهٔ مصوب business، `UnknownBusinessKnowledge` و Partial می‌دهد. snapshot نتیجه دارای hash زمینه و نسخه/hash هر قاعده است؛ ابزار gateway و گزارش UI در مراحل بعد از آن استفاده می‌کنند. این مرحله Orchestrator کامل یا شناخت قطعی بیزینس را اعلام نمی‌کند.

## قواعد اعلام‌شده برای DMP

در ۲۰۲۶-۱۰-۱۴ کاربر اصول مهندسی نرم‌افزار، SOLID و Onion همراه «SQRS» را درخواست کرد؛ این عبارت CQRS تفسیر و در گفتگو اعلام شد. چهار engineering rule مصوب برای مخزن ۲۳ ثبت شدند. پروفایل «DMP — اصول مهندسی، SOLID، Onion و CQRS» با شناسهٔ `54b15413-7e28-ae2f-1a85-ab1523ac5d15` ساخته و حوزهٔ maintainability فعال شد. پروژه دارای architecture/boundaries مطابق همین قواعد شد؛ سناریوی رفتار محصول اختراع نشد.

CQRS جدا بودن مسئولیت command/query و نبود mutation در query را پوشش می‌دهد؛ دیتابیس جدا، Event Sourcing یا MediatR الزام پیش‌فرض نیست. SOLID هم به معنی interface یا abstraction اجباری برای هر کلاس نیست. بررسی باید شاهد و اثر عملی داشته باشد و به refactor نامرتبط تبدیل نشود.

ثبت از مسیر مدیریت محلی Development انجام شد: هویت Windows واقعی و مجوز SQL `CONTROL DATABASE` بررسی و تنها سپس نقش LocalDbOwner/Admin در همان فرایند نگاشت شد. grant آن اپراتور برای همان مخزن ثبت شد؛ هیچ claim دلخواه مدل یا هویت fixture در دیتابیس واقعی استفاده نشد. این مسیر endpoint HTTP یا tool مدل نیست و جای نقش‌دهی کاربران وب را نمی‌گیرد.

```powershell
dotnet run --project src/CodeReviewer.Web --no-build --launch-profile http -- --ConfigureEngineeringKnowledge <ReviewId>
dotnet run --project src/CodeReviewer.Web --no-build --launch-profile http -- --InspectBusinessKnowledge <ReviewId> --InspectApprovedKnowledge true --BusinessKnowledgePath <RepositoryRelativePath>
```

اجرای دوباره، نسخهٔ یکسان قاعده یا متن تکراری در پروفایل ایجاد نمی‌کند. فرمان اول مدیریت صریح استانداردهای تعریف‌شده برای DMP است؛ در اجرای عادی یا آزمون اتصال فراخوانی نمی‌شود. profile مخصوص DMP در صفحهٔ پروفایل‌ها قابل انتخاب است؛ engine Agentic هنوز به UI متصل نیست.

## آزمون واقعی و پذیرش

```powershell
powershell -NoProfile -File tools/Test-AgenticFoundation.ps1 -Suite BusinessKnowledge
dotnet test CodeReviewer.slnx
```

gate روی SQL واقعی، حفظ سناریو/استثنا، historical JSON، import idempotent، رمزگذاری و نسخهٔ approval، دو writer هم‌زمان، Hypothesis، تعارض NeedKnowledge، تغییر منبع، revoke، repository دیگر و secret را بررسی می‌کند.

preview اولیهٔ دیتابیس واقعی DMP صفر feature/قاعده داشت و به‌درستی UnknownBusinessKnowledge داد. نمونهٔ مستند موجود DMP جداگانه روی مسیر واقعی CreateGridReportHandler آزمایش شد: سه feature، چهار rule واردشده، دو rule مرتبط و یک سناریو پیش/پس از ForFile؛ boundaries/architecture حفظ و صفر VerifiedRule گزارش شد. این نمونه نقشهٔ کامل یا قواعد تأییدشدهٔ محصول محسوب نمی‌شود و بدون درخواست مالک جای دادهٔ اصلی قرار نگرفت.

پس از ثبت درخواست جدید کاربر، خواندن واقعی روی ChangeFaviconDomainService چهار engineering rule مصوب، یک hypothesis پروفایل و boundaries/architecture موجود برگرداند؛ نتیجه همچنان Partial/UnknownBusinessKnowledge بود، چون معیارهای اختصاصی محصول داده نشده‌اند. هیچ کد یا rule خام در log چاپ نشد، درخواست مدل یا انتشار روی MR انجام نشد؛ این مرحله importer/SQL و دادهٔ واقعی ثبت‌شده را می‌آزماید.
