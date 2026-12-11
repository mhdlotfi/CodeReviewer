# ارزیابی مستقل و Dataset پایلوت

بخش ۹، ارزیابی کیفیت را از نقد و اعتماد خود مدل جدا می‌کند. `EvaluationDatasetStore` ورودی و برچسب را با purposeهای مجزا رمزگذاری می‌کند. هر ورودی SHA، diff، policy، rule، oracle و hash فایل‌ها را freeze می‌کند؛ تغییر آن‌ها checkpoint قبلی را معتبر نگه نمی‌دارد. هویت variant شامل تنظیمات، mode و مدل نیز hash مستقل دارد؛ تغییر مدل با نام/hash تنظیمات قبلی راه resume را دور نمی‌زند.

## Dataset and authority

`PilotEvaluationDataset.Create` manifest تکرارپذیر ۴۰ snapshot کاملاً مصنوعی می‌سازد: ۲۰ development و ۲۰ holdout؛ در هر split پنج مورد سالم و پانزده مورد دارای دو defect مستقل وجود دارد. holdout در مجموع ۳۰ defect reference دارد. نمونه‌ها قرارداد cross-file، بیزینس، امنیت، async، حذف guard و patch را پوشش می‌دهند. snapshotها، callerها و قواعد مصنوعی‌اند و دادهٔ مخزن سازمانی یا اعتبارنامهٔ واقعی ندارند.

منشأ هر reference به assertion مستقل `Oracle.A/B` مقید است. آزمون پذیرش، همهٔ oracleها را در .NET sandbox کامپایل و اجرا می‌کند: وجود هر defect در original و عبور همهٔ assertionها پس از patchهای مرجع کنترل می‌شود. hash oracle و patch مرجع با label ثبت می‌شوند. این Dataset کوچک، پایلوت کنترل‌شده است و برتری آماری عمومی یا کیفیت روی مخزن واقعی را ثابت نمی‌کند.

تعریف label فقط با actor دارای نقش Reviewer/Admin و grant مخزن از oracle fixture یا قضاوت مستقل انسانی ثبت می‌شود. نسخهٔ موجود قابل بازنویسی نیست؛ نسخهٔ جدید DatasetId مستقل دارد. اولین EvaluationRun، Frozen را ثبت می‌کند. tuner فقط `IDevelopmentDatasetReader` دریافت می‌کند؛ نتیجهٔ این interface هیچ label متعلق به holdout ندارد. ورودی و label holdout فقط در evaluator مصرف می‌شوند و به executor مدل تحویل نمی‌شوند.

حذف Review منبع، Dataset و EvaluationRun وابسته را revoke، input/label و خروجی مشتق آن را غیرقابل‌بازیابی می‌کند. grant، scope و مسیرهای داده در هر خواندن و پیش/پس از اجرای variant دوباره کنترل می‌شوند.

## Metrics and gate

نسخهٔ metric برابر ۱ است. precision برابر TP/(TP+FP)، recall برابر reference کشف‌شده/همهٔ referenceها، و نرخ false positive در یافته‌ها برابر FP/(TP+FP) است. نرخ false alarm روی snapshot سالم جدا گزارش می‌شود. prediction تکراری یا چند prediction برای یک reference، TP اضافه نمی‌سازد. قضاوت unknown از denominator کیفیت جدا و تعداد آن آشکار است؛ رأی مثبت مدل دربارهٔ خودش نادیده گرفته می‌شود. denominator صفر NotAvailable است. بازهٔ Wilson 95٪ همراه اندازهٔ نمونه برای نسبت‌ها قابل محاسبه است.

completion فقط اجراهای eligible غیرلغوشده را در denominator می‌گیرد. patch correctness به hash patch دارای قضاوت مستقل وابسته است؛ build یا generated-test pass به‌تنهایی label صحت نیست. retrieval precision/recall بر relevance مستقل evidence محاسبه می‌شوند. median token برای تعداد زوج میانگین دو مقدار میانی و p95 latency با nearest-rank است. usage نامعلوم در gate، شواهد کافی ایجاد نمی‌کند.

Gate D10 به حداقل بیست holdout، پنج نمونهٔ سالم، سی defect reference، label/usage معلوم و معیار patch نیاز دارد. violation امنیت یا استناد جعلی پذیرفته‌شده و miss جدید critical، رد فوری است. precision، recall، completion و patch correctness نباید از baseline کمتر شوند. سپس دست‌کم ۱۰٪ بهبود token یا p95، یا پنج واحد درصد بهبود precision/recall لازم است؛ معیار هزینهٔ دیگر بیش از ۱۰٪ افزایش نمی‌یابد. نبود شواهد کافی `InsufficientEvidence` است و Review عادی را متوقف نمی‌کند.

## Reproducibility and publication

`IndependentEvaluator` ترتیب baseline/candidate هر item را با seed ثبت‌شده تعیین می‌کند و نتیجه را به input/variant hash می‌بندد. checkpoint پذیرفته‌شده دوباره به executor ارسال نمی‌شود. در قرارداد `EvaluationExecutionRequest`، PublicationAllowed فقط getter با مقدار false است؛ در SQL هم CHECK صفر را enforce می‌کند. snapshot دارای opt-in از Review منبع این invariant را تغییر نمی‌دهد.

executor می‌تواند Legacy، lexical، Agentic یا مدل متفاوت را با همان ورودی ثابت مقایسه کند. خروجی مدل به holdout label، oracle و split دسترسی نوشتن ندارد. نتیجهٔ scripted در آزمون، سلامت endpoint واقعی یا بهبود واقعی مدل را تأیید نمی‌کند.

## Semantic and hybrid retrieval

`EvaluatedSemanticRepositoryAdapter` فقط path candidate می‌دهد؛ متن و citation همچنان از مسیر مجاز lexical/source خوانده می‌شوند. فعال‌سازی به نسخهٔ همان adapter، gate معتبر همان مخزن، عدم پسرفت retrieval precision/recall و `Retrieval:Semantic:Enabled` نیاز دارد. embedding بیرونی علاوه بر آن به `Retrieval:Semantic:ExternalEmbeddingOptIn` وابسته است؛ پیش‌فرض هر دو false است.

شناسه‌های Dataset و Evaluation در `Retrieval:Semantic:DatasetId/EvaluationId` تنظیم می‌شوند. تغییر fingerprint adapter، policy مؤثر، revoke منبع یا عدم بهبود، gate را قابل استفاده نمی‌گذارد. نبود index یا outage، lexical fallback با پوشش صریح می‌دهد؛ متن exception خام نمایش داده نمی‌شود.

```powershell
./tools/Test-AgenticFoundation.ps1 -Suite Evaluation
```

این gate SQL و sandbox واقعی را اجباری و Skip را رد می‌کند؛ manifest، oracleها، مهاجرت و رمزگذاری، holdout، resume، کیفیت، نمونهٔ ناکافی و admission semantic را می‌آزماید.
