# قضاوت، تصمیم و نتیجهٔ یافته

تسک ۵.۲ ثبت backend را پیاده می‌کند؛ UI و ابزار جست‌وجوی حافظه در مراحل بعد متصل می‌شوند. `FindingJudgmentStore` از FindingUid canonical همان Review پایان‌یافته استفاده می‌کند. هویت actor از principal احراز‌شدهٔ سرور و authority از مسیر انسانی استخراج می‌شوند؛ caller نمی‌تواند actor یا authority دلخواه بفرستد. نوشتن به Reviewer/Admin، grant مخزن و مجوز ReviewMemory نیاز دارد؛ مجوز خواندن نیز دوباره کنترل می‌شود.

## judgment و supersession

سه بعد مستقل به ازای هر actor وجود دارند:

| بعد | label |
|---|---|
| Validity | Valid / FalsePositive |
| Usefulness | Useful / NotUseful |
| Awareness | AlreadyKnown |

قضاوت تازه append می‌شود و به شناسهٔ قبلی همان actor، FindingUid و بعد اشاره می‌کند. تغییر نظر دلیل لازم دارد. caller باید `expectedPrevious` را با نسخهٔ جاری تطبیق دهد؛ نبود آن روی قضاوت موجود، قضاوت هم‌زمان، اتصال به actor دیگر یا تغییر بعد رد می‌شود. transaction و قفل run، همراه index یکتای supersedes مانع fork می‌شوند. زمان SQL با نوع datetime2 ثبت می‌شود تا با timestamp payload محافظت‌شده برابر بماند.

`ReadFeedback` همهٔ تاریخچه و `Current` قضاوت جاری هر actor را می‌دهند. اختلاف کاربران جدا باقی می‌ماند؛ اکثریت یا آخرین رأی یک کاربر جای حکم دیگران را نمی‌گیرد. UPDATE در جدول feedback ممنوع است و متن/JSON گزارش Review بازنویسی نمی‌شود.

قضاوت انسانی صریح Valid منشأ حافظهٔ VerifiedFinding و FalsePositive منشأ RejectedFinding در **نسخهٔ تاریخی همان Review** است. این trust مجوز تأیید یا انتشار ایراد در head جاری نیست؛ revalidation تسک ۵.۴ و verifier مستقل هنوز لازم‌اند. Useful، AlreadyKnown، سکوت، agreement مدل و ارزیابی ابزار بدون قرارداد راستی‌آزمایی فقط Hypothesis هستند. originهای diagnostic/evaluation/comparison/calibration/probe/smoke هرگز با قضاوت آزمایشی trusted نمی‌شوند.

## decision و outcome

`FindingDecisions` پذیرش پیشنهاد، رد پیشنهاد یا نیاز به تحقیق را با actor، authority، دلیل، زمان و supersedes نگه می‌دارد. `FindingOutcomes` Unknown، FixAccepted، FixRejected و RegressionObserved را ثبت می‌کند. برای FixAccepted، commit SHA کامل و دلیل انسانی لازم است؛ این declaration به‌تنهایی اثبات اجرای تست یا رفع defect نیست. commit با provider راستی‌آزمایی نشده و وضعیت validation patch ایجاد نمی‌کند.

هر decision/outcome زنجیرهٔ append-only مستقل همان actor و یافته دارد؛ UPDATE ممنوع است. پذیرش پیشنهاد یا نتیجهٔ اصلاح به‌تنهایی Valid نمی‌سازد. دادهٔ مدل مسیر نوشتن قضاوت انسانی در gateway ندارد؛ BusinessRule مصوب همچنان از store مستقل دانش ثبت می‌شود.

## حافظه و حفاظت

هر عمل، رکورد حافظهٔ جدید با source run/finding/action، SHA قدیمی، trust و supersedes می‌سازد. entry قبلی بازنویسی نمی‌شود. `ReadMemory` تاریخچه را برای audit می‌دهد؛ انتخاب فقط نسخهٔ جاری در search مرحلهٔ ۵.۳ اعمال می‌شود. payload قضاوت/تصمیم/نتیجه و حافظه رمزگذاری و هنگام خواندن با row metadata، hash و provenance کنترل می‌شود. دلایل حساس پیش از JSON escaping رد می‌شوند؛ مسیر نامجاز یا یافتهٔ گزارش دیگر پذیرفته نمی‌شود.

عمل و حافظه در یک transaction ثبت می‌شوند؛ خطای درج حافظه، feedback را rollback می‌کند. حذف صریح Review پایان‌یافته همهٔ این وابستگی‌ها را با حذف قبلی پاک می‌کند. migration مشترک `agentic-finding-judgments-v1` additive و idempotent است. موتور legacy و گزارش‌های تاریخی رفتار قبلی را حفظ می‌کنند.

## آزمون

```powershell
powershell -NoProfile -File tools/Test-AgenticFoundation.ps1 -Suite FindingJudgments
dotnet test CodeReviewer.slnx
```

gate روی SQL واقعی تغییر نظر، Useful مستقل، actorهای متفاوت، race با یک برنده، rollback، مجوز/revoke، دادهٔ حساس، منشأ commit، پاک‌سازی وابستگی‌ها و منع اعتماد به سکوت/agreement/diagnostic را بررسی می‌کند.

```powershell
dotnet run --project src/CodeReviewer.Web --no-build --launch-profile http -- --TestFindingJudgments <ReviewId> --Logging:LogLevel:System.Net.Http.HttpClient Warning
```

diagnostic Development با Windows identity واقعی، CONTROL دیتابیس و grant موجود اجرا می‌شود. از یک یافتهٔ واقعی SQL، **کپی موقت با origin تشخیصی** می‌سازد؛ به گزارش اصلی label نمی‌دهد. سپس قضاوت آزمایشی FalsePositive، Useful و Valid، تصمیم Defer و outcome Unknown را می‌نویسد و بازخوانی می‌کند. همگی در حافظهٔ Hypothesis می‌مانند و run موقت در پایان حذف می‌شود.

در ۲۰۲۶-۱۰-۱۴ این آزمون با سابقهٔ DMP `7d9bc67d-c97a-43c8-bc8e-e9115ffcf790` موفق شد: سه feedback، یک decision، یک outcome و پنج entry حافظه؛ صفر trusted test label، گزارش اصلی بدون تغییر، صفر درخواست مدل و publication. این آزمون عملکرد SQL با دادهٔ واقعی را می‌سنجد؛ صحت بیزینسی یافتهٔ DMP یا سلامت GitLab/LLM زنده را ادعا نمی‌کند.
