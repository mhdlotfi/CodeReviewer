# تکمیل بخش ۶: تحقیق محدود، verifier و جمع‌بندی

تسک‌های ۶.۵ تا ۶.۷ در `add-contextual-review-retrieval` روی scheduler و gateway موجود پیاده شده‌اند. این بخش سرویس اجرایی و گزارش حفاظت‌شده تحویل می‌دهد. اتصال موتور کامل به worker و UI در بخش ۱۱ باقی مانده و مسیر معمول برنامه همچنان Legacy است.

## محدودیت تحقیق و فرزند

قبل از ثبت برنامه، تعداد وظایف، عمق واقعی زنجیرهٔ والد، بودجهٔ پیشنهادی فرزند و تعداد فرزندانِ زیرشاخه بررسی می‌شوند. novelty از هدف نرمال‌شده، نقش/حوزه و hash محتوای شواهد ساخته می‌شود؛ ساخت UUID تازه برای همان شاهد، پیشرفت تحقیق محسوب نمی‌شود. این تشخیص تطابق محافظه‌کارانه است و ادعای تشخیص تمام بازنویسی‌های معنایی هدف ندارد؛ سقف تعداد، درخواست و زمان همچنان مستقل اعمال می‌شود.

نقش تخصصی می‌تواند `Subtask` پیشنهاد کند؛ در native از `request_subtask` و در JSON از همان قرارداد نسخه‌دار استفاده می‌کند. میزبان ParentTaskId واقعی را تعیین می‌کند و درخواست از همان validator عبور می‌کند. فرزند اجازهٔ shell، انتشار یا افزایش سقف والد ندارد. نتیجهٔ والد با علت `ChildInvestigationRequested` حفظ می‌شود؛ اجرای فرزند مستقل توسط scheduler ادامه می‌یابد.

migration `agentic-investigation-limits-v1` بودجهٔ frozen هر task و شمارنده/hash درخواست ابزار هر AgentStep را به همان جدول‌های canonical اضافه می‌کند. رزرو مدل و ابزار روی قفل مشترک SQL اجرا سری می‌شوند. درخواست/توکن و ابزارِ همهٔ نوادگان در سقف هر والد حساب می‌شوند؛ retry و downgrade درخواست تازه هستند. شمارندهٔ ابزار در restart از صفر آغاز نمی‌شود؛ replay یک checkpoint کد، خواندن خارجی تازه نیست، ولی بازخوانی دانش/حافظه برای تازگی مصرف می‌شود. تکرار همان ابزار و آرگومان در step تازه، بدون پیشرفت، متوقف می‌شود. مهلت run و والدها نیز پیش از dispatch و پس از verification بررسی می‌شود.

توقف به علت novelty یا بودجه، نتیجه‌های پذیرفته‌شدهٔ قبلی را بازنویسی نمی‌کند. taskهای باقی‌مانده نتیجهٔ ناقص با علت دارند؛ dependency شکست‌خورده منتظرِ بی‌پایان باقی نمی‌ماند. خطای نهایی planner بعد از recovery محدود نیز به گزارش Incomplete با دلیل مشخص می‌رسد.

## راستی‌آزمایی مستقل و اختلاف

`FindingVerifier` یک task مجزا، با binding مدل، بودجه، checkpoint، ابزار و prompt مستقل است. یک اتصال مدل هم کافی است؛ استفاده از همان مدل در دو task به معنی oracle مستقل کیفیت یا اثبات صحت مدل نیست. verifier ادعای تازهٔ خودش را نهایی نمی‌کند؛ شناسه‌های candidate را از تخصیص scheduler می‌گیرد، caller/قرارداد و حالت مخالف را می‌خواند و assessment ساختاریافته می‌دهد.

assessment شامل precondition، اثر تغییر، حالت مخالف، نقل‌قول دقیق و CounterEvidenceIds است. میزبان کنترل می‌کند که شاهد به نقش تحویل شده، به همین run و scope تعلق دارد، hash/خط/متن دقیق معتبر است، head جاری تأیید می‌شود و شاهد حالت مخالف نیز citation معتبر دارد. quote معتبر به‌تنهایی Verified نمی‌سازد. نبود معیار بیزینس مصوب به NeedsHumanReview می‌رسد. پاسخ verifier نیز قضاوت مدل است و تضمین کشف همهٔ defectها نیست.

base/deletion بدون اثبات مستقل نبود رفتار در head، `NeedsHumanReview` با علت `DeletionNeedsIndependentAbsenceProof` می‌گیرد. این مرحله برای چنین موردی inline یا تأیید جعلی تولید نمی‌کند. timeout یا دسترس‌ناپذیری observerِ head، Unconfirmed است؛ تأیید قدیمی نمی‌سازد. lookup head محدود به ۱۵ ثانیه در هر مشاهده است.

dedup از متن ادعای نرمال‌شده و منشأ/محل/hash شاهد استفاده می‌کند؛ ادعاهای صرفاً شبیه ادغام نمی‌شوند. همهٔ ClaimIdها و taskهای مشارکت‌کننده باقی می‌مانند. agreement بدون verification معتبر، NeedsHumanReview است. verdictهای مخالف با تمام assessmentها حفظ می‌شوند و نتیجهٔ گروه NeedsHumanReview می‌شود. شاهد حذف‌شده یا revokeشده، نتیجهٔ Verified قابل استفاده تولید نمی‌کند.

## جمع‌بندی و trace

پوشش از ضرب مسیرهای تغییر در حوزه‌های required ساخته می‌شود. reviewer باید موفق، محدودهٔ مربوط کامل، context بدون حذف و شاهد head مجاز قابل بازیابی باشد. حوزهٔ امنیتِ ناموفق با correctness موفق پوشیده نمی‌شود. نتیجهٔ verification نامعلوم، task پایان‌نیافته، دانش نامعلوم یا head تأییدنشده، گزارش را ناقص می‌کند.

مدل Complete را پیشنهاد می‌کند؛ میزبان وضعیت Completed/Incomplete/TimedOut/Cancelled/Failed/Stale را تعیین می‌کند. Completed یعنی محدودهٔ درخواست‌شده پردازش شده است؛ نبود finding به معنی اجازهٔ release نیست. `ReleaseApproved` و `PublicationAuthorized` در این گزارش همیشه false هستند؛ انتشار آینده فقط با اختیار frozen و validator خودش انجام می‌شود.

گزارش در OrchestratorSessions حفاظت‌شده با revision/CAS ثبت می‌شود و وضعیت AgentRuns به‌روز می‌شود. پایان عمومی ReviewRuns و نمایش UI متعلق به اتصال موتور کامل است. trace شامل role/domain، task/parent/dependency، مدل و پروتکل اولیه، usage و فهرست واقعی ModelAttempts شامل تلاش‌های داخلی planner، protocol واقعی هر تلاش، خطا و توکن رزرو/مصرف‌شده است. متن prompt/پاسخ خام، code و reasoning وارد trace یا log نمی‌شود. حذف اتمی Review همین داده‌ها را با وابستگی‌های قبلی پاک می‌کند.

## آزمون

```powershell
powershell -NoProfile -File tools/Test-AgenticFoundation.ps1 -Suite SectionSix
$env:CODEREVIEWER_REQUIRE_SQL='1'
dotnet test CodeReviewer.slnx --no-restore
```

SQL الزامی است و suite پذیرش Skip را نمی‌پذیرد. fixtureها حلقهٔ planner، محتوای یکسان با UUID تازه، عمق بازگشتی، رقابت دو فرزند برای آخرین سهم والد، مهلت گذشته، native/JSON subtask، تحقیق caller توسط verifier، استناد جعلی، حذف، head نامعلوم، disagreement، حوزهٔ امنیت ناموفق، نبود release approval و round-trip/حذف گزارش را بررسی می‌کنند.

suite نهایی SectionSix با ۴۷ آزمون موفق، صفر شکست و صفر Skip اجرا شد. برای دو endpoint کنترل‌شدهٔ native/JSON، اجرای فرزند و verifier ابزارمحور نیز در همین suite قرار دارد.

اجرای نهایی کل پروژه با SQL الزامی: ۳۱۴ آزمون موفق، صفر شکست و صفر Skip. build ریشه بدون warning/error، کنترل whitespace و OpenSpec strict موفق بودند. هر هفت تسک بخش ۶ انجام شده‌اند؛ پیشرفت کل Change برابر ۳۹ از ۷۹ است. بخش بعدی، ۷، تولید راه‌حل و patch برای یافتهٔ تأییدشده است.

آزمون زندهٔ ۱۵ اکتبر ۲۰۲۶ با اتصال پیش‌فرض ذخیره‌شده، فقط متن مصنوعی و حداکثر چهار درخواست/۳۰هزار توکن رزرو/۱۲۰ ثانیه اجرا شد. دو درخواست واقعی HTTP 200 برگشتند: native با رزرو ۴۷۶۰ و مصرف ۳۴۰۰ + ۱۰۲۴، سپس JSON با رزرو ۴۳۹۷ و مصرف ۳۱۰۷ + ۱۰۲۴. هر دو TruncatedOutput بودند؛ سامانه این بار به گزارش Incomplete با علت PlannerFailure:TruncatedOutput و trace واقعی رسید. replan زنده موفق نشد؛ قبولی fixture کنترل‌شده جای gate کیفیت اتصال نیست. تماس source control و publication صفر بود؛ اجرای موقت حذف و گزارش DMP اصلی بدون تغییر تأیید شد. سقف observed خروجی حدسی افزایش نیافت.
