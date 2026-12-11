# Tasks

taskهای تکمیل‌شده فقط پس از پیاده‌سازی و عبور از آزمون تأیید علامت می‌خورند. شناسه‌های R به Spec و D به Design ارجاع دارند. هر گروه باید با آزمون‌های خودش تحویل شود؛ ادامه به گروه بعدی بدون gate گروه قبلی، تکمیل قابلیت محسوب نمی‌شود. حالت fallback امکان استفادهٔ محدود را حفظ می‌کند ولی جای قبولی مرحلهٔ ناقص نیست.

## 1. Contracts, ownership and migration foundation

- [x] 1.1 نقشهٔ مالکیت قرارداد/جدول/migration مشترک با Changeهای policy، queue، security، feedback و sandbox را تهیه و نبود پیاده‌سازی پایه را مشخص کنید؛ با مرور D1 و آزمون schema inventory تأیید کنید مالک یکتا و مسیر تأمین هر پیش‌نیاز روشن است و هیچ dependency فقط به proposal متکی نیست.
- [x] 1.2 قراردادهای envelope، capability، evidence، agent action/result، memory، repair و tuning را typed و versioned تعریف کنید؛ آزمون serialization/validation ورودی ناقص، نسخهٔ ناشناخته و historical JSON را پاس کنید. [R01–R28؛ D2]
- [x] 1.3 migration ledger additive و schema پایهٔ AgentRuns/AgentTasks/AgentSteps/ModelAttempts و snapshot refs را با FK و unique logical key بسازید؛ SQL integration روی دیتابیس جدید و legacy، اجرای دوبارهٔ migration و rollback transaction را پاس کنید. [R01، R05؛ D3]
- [x] 1.4 façade موتور Legacy/Agentic و feature flagهای مستقل retrieval، memory، repair و tuning را اضافه کنید؛ آزمون default legacy، frozen profile و خواندن گزارش تاریخی را پاس کنید. [R01؛ D2]
- [x] 1.5 تست زیرساخت با scripted model، fake clock/delay، provider stub و SQL provision شده بسازید؛ اجرای سریع fixture بدون درخواست خارجی و شکست روشن acceptance در نبود SQL را تأیید و راهنمای اجرای آن را در docs ثبت کنید. [R28؛ D12]

## 2. Durable task execution and model recovery

- [x] 2.1 lease owner/expiry/heartbeat/fencing و claim اتمی را در صف مشترک اضافه یا reuse کنید؛ SQL integration با دو worker، startup هم‌زمان و انقضای lease ثابت کند reset جمعی و claim دوگانه رخ نمی‌دهد. [R05؛ D5]
- [x] 2.2 ماشین task، dependencies، transition guard و checkpoint step/result را پیاده‌سازی کنید؛ crash بعد از ذخیرهٔ step و قبل از completion را تزریق و عدم ارسال دوبارهٔ step موفق را تأیید کنید. [R05؛ D5]
- [x] 2.3 executor مدل و error taxonomy/diagnostics پالایش‌شده را از AiReviewService جدا کنید؛ contract testهای 401/403/404/429/5xx، timeout و body حساس دلیل قابل اقدام و عدم افشا را تأیید کنند. [R06؛ D2، D5]
- [x] 2.4 backoff bounded با jitter، Retry-After و deadline/cancellation بسازید؛ با clock مصنوعی retry transient، عدم retry permanent، Retry-After نامعتبر/بزرگ و لغو در backoff را آزمون کنید. [R06، R07؛ D5]
- [x] 2.5 recovery مستقل schema/length/input-too-large با repack، یک repair و fallback مجاز را اضافه کنید؛ fixtureهایی با خروجی بریده/نامعتبر ثابت کنند task بعدی و حوزهٔ مستقل ادامه می‌یابد و loop یا سقف اضافه ایجاد نمی‌شود. [R06؛ D5]
- [x] 2.6 cancellation فرزندان، lease loss، late result rejection و Stale روی تغییر Head را ادغام کنید؛ آزمون توقف host، لغو کاربر و push میان اجرا نتایج قبلی را حفظ و dispatch/انتشار بعدی را منع کند. [R07؛ D5]
- [x] 2.7 راهنمای state/error/resume و محدودیت at-least-once درخواست بیرونی را بنویسید؛ سناریوی مستند restart را با SQL و fake provider اجرا و idempotency نتیجه و publication را تأیید کنید. [R05، R06؛ D5]

## 3. Automatic model capability profiling and budgets

- [x] 3.1 schema ModelCapabilitySnapshots و مدل declared/observed/unknown را اضافه کنید؛ SQL round-trip، invalidation اتصال/credential revision و expiry با clock مصنوعی را آزمون کنید. [R02، R03؛ D3، D4]
- [x] 3.2 adapter dialect برای token parameter، schema و native tool/validated-plan بسازید؛ wire contract test دو endpoint با max_tokens/max_completion_tokens متفاوت و capability rejection را پاس کنید. [R02، R13؛ D4]
- [x] 3.3 probe مصنوعی bounded با سقف ۶ درخواست/۱۲۰ ثانیه/۱۲۰۰۰ توکن و state مناسب outage را پیاده کنید؛ fake provider ثابت کند هیچ کد مخزن ارسال نمی‌شود و timeout به Unsupported تبدیل نمی‌شود. [R02؛ D4]
- [x] 3.4 token accounting تمام اجزای prompt/schema/tool/history/evidence، reserve و usage نامعلوم را پیاده کنید؛ property/boundary test مدل کوچک، reasoning مشترک/جدا و برآورد tokenizer نامعلوم عدم over-allocation را تأیید کند. [R04؛ D4]
- [x] 3.5 atomic reservation در سطح request/task/run و endpoint concurrency مشترک را بسازید؛ SQL race test چند ایجنت آخرین ظرفیت را بیش از یک بار تخصیص ندهد و retry/fallback رزرو جدا اما محدود داشته باشد. [R04؛ D4]
- [x] 3.6 auto packing و انتخاب مدل نقش با یک مدل یا چند مدل و fallback scope مجاز را اضافه کنید؛ یک fixture با دو سقف متفاوت بدون override دستی به درخواست معتبر برسد و context حذف‌شده Partial شود. [R01، R03، R04؛ D4]
- [x] 3.7 راهنمای calibration خودکار، محدودیت observed و reprofile را ثبت کنید؛ مسیر ثبت اتصال تا اولین اجرا را با fake endpoint و سپس آزمون synthetic واقعی opt-in بررسی کنید؛ موفقیت offline را به عنوان سلامت سرویس واقعی گزارش نکنید. [R01، R02؛ D4]

## 4. Authorized evidence retrieval and business knowledge

- [x] 4.1 resolver حداقلی effective policy و repository authorization را با precedence و deny-by-default اضافه یا reuse کنید؛ unit و SQL integration grant/revoke و سازمان محدودکننده را پاس و مرز adapter policy آینده را مستند کنید. [R10؛ D1، D6]
- [x] 4.2 bounded file/tree reads در head/base برای GitLab/GitHub اضافه کنید؛ provider contract با wrong SHA، traversal، missing، oversized، binary و deleted-file محتوا یا coverage صحیح بدهد. [R08؛ D6]
- [x] 4.3 schema Snapshot/ContextChunk/ReviewEvidence و cache keys را بسازید؛ migration و SQL test idempotent refresh، policy/SHA isolation، tombstone و incomplete snapshot را پاس کنید. [R08، R09؛ D3]
- [x] 4.4 lexical path/symbol/keyword ranking، symbol/section chunk، dedup و on-demand fallback بسازید؛ fixture caller/interface/test و budget کوچک deterministic evidence مرتبط و Partial صحیح برگرداند. [R08، R09؛ D6]
- [x] 4.5 sensitive filter و ACL پیش از fetch/index و دوباره پیش از تحویل/cache/model را اعمال کنید؛ fixture private key، revoked grant، مخزن دیگر و prompt injection هیچ محتوای حساس یا اختیار جدید تولید نکند. [R10، R26؛ D6]
- [x] 4.6 BusinessRule version/authority و import context/profile با feature، boundaries، سناریو و exceptions بسازید؛ آزمون سناریوی حذف‌شده در ForFile فعلی، rule مصوب، hypothesis و تعارض NeedKnowledge را پاس کنید. [R11؛ D6]
- [x] 4.7 gateway ابزارها و citation validator با SourceKind و head/base بسازید؛ آزمون خط جعلی، hash ناسازگار، SHA قدیمی، نبود witness و deletion اجازهٔ Verified یا inline نامعتبر ندهد. [R08، R15؛ D6، D7]
- [x] 4.8 adapterهای اختیاری Roslyn/Work Item/semantic را با Disabled/Unavailable تعریف کنید؛ absence و retrieval outage به lexical/Legacy با coverage صریح برسد و embedding بیرونی پیش‌فرض صفر باشد؛ قرارداد و troubleshooting را مستند کنید. [R09، R10؛ D6]

## 5. Review memory and behavior assessment

- [x] 5.1 FindingUid، feedback append-only و schema ReviewMemoryEntries/BehavioralAssessments را با قرارداد مشترک اضافه کنید؛ SQL migration، fingerprint collision و historical unverified import را آزمون کنید. [R16، R18؛ D3، D8]
- [x] 5.2 ثبت judgment/decision/outcome با actor، authority، supersedes و Useful جدا از Valid را بسازید؛ آزمون تغییر judgment بدون بازنویسی Review و منع تأیید با سکوت/agreement را پاس کنید. [R11، R16؛ D8]
- [x] 5.3 search حافظه با scope، feature/symbol/rule/error و trust label را پیاده کنید؛ fixture confirmed/rejected/unverified رتبه و منشأ درست بدهد و دادهٔ مخزن نامجاز تحویل نشود. [R16، R17؛ D8]
- [x] 5.4 revalidation حافظه در Head و rule/precondition فعلی را بسازید؛ ایراد اصلاح‌شده تکرار نشود و false positive قدیمی با حذف guard مانع کشف ایراد جدید نشود. [R17؛ D8]
- [x] 5.5 assessment متریک قطعی و critique مدل را جدا ثبت کنید؛ fixture retry/duplication/unknown-quality/outage candidate قابل ردیابی بسازد و self-rating یا evaluation run را به trusted label تبدیل نکند. [R18؛ D8]
- [x] 5.6 حذف/revoke وابستگی حافظه و آزمون ACL مجدد را ادغام کنید؛ SQL transaction deletion دادهٔ حذف‌شده را غیرقابل بازیابی کند و failure میانی rollback شود؛ قرارداد trust و lifecycle را مستند کنید. [R10، R17، R27؛ D3، D8]

## 6. Orchestrator and specialist subagents

- [x] 6.1 protocol PlanAction و result فشردهٔ دارای evidence/coverage/uncertainty بسازید؛ schema test action ناشناخته، missing ref، cycle و transcript oversized را رد کند. [R12، R14؛ D7]
- [x] 6.2 planner مدل و scheduler validation را متصل کنید؛ scripted Orchestrator پس از نتیجهٔ child task تحقیق جدید بسازد و آزمون ثابت کند تصمیم مرحلهٔ دوم از پاسخ مدل می‌آید، نه fan-out ثابت. [R12؛ D7]
- [x] 6.3 ContextScout و DomainReviewerهای correctness/security/business را با gateway ابزار اجرا کنید؛ fixture دو مدل و یک مدل assignment، budget و discovery فایل بیرون Diff را تأیید کند. [R13؛ D7]
- [x] 6.4 اجرای native tools و validated JSON-plan fallback را پیاده کنید؛ providerهای متفاوت یک تحقیق چندمرحله‌ای را انجام دهند و unsupported planner به Legacy با reason برسد. [R03، R13؛ D7]
- [x] 6.5 guard تعداد task/request/tool/depth/novelty و child task را اعمال کنید؛ planner looping و child recursive پیش از عبور سقف متوقف و Incomplete/BudgetExceeded با نتیجهٔ قبلی حفظ شوند. [R04، R14؛ D4، D7]
- [x] 6.6 FindingVerifier، dedup و disagreement reconciliation را اضافه کنید؛ fixture استناد جعلی مشترک، caller ایمن، deletion و تضاد دو ایجنت correct Verified/Rejected/NeedsHumanReview بدهد. [R15؛ D7]
- [x] 6.7 terminal aggregation و coverage required را پیاده کنید؛ task امنیت ناموفق با correctness موفق check کامل ندهد و no-finding معادل release approval نشود؛ راهنمای نقش‌ها و trace قابل بررسی را بنویسید. [R14، R28؛ D7]

## 7. Repair proposals and application validation

- [x] 7.1 schema RepairProposals/RepairValidations و artifact حفاظت‌شده با finding/SHA/preimage/version را اضافه کنید؛ SQL migration، round-trip، ACL و deletion dependency را پاس کنید. [R19، R20، R27؛ D3، D9]
- [x] 7.2 RepairAgent را پس از verified finding با context کامل قرارداد و قواعد متصل کنید؛ fixture تک‌فایلی/چندفایلی explanation، replacement diff و test proposal مرتبط بدهد و knowledge missing به ExampleOnly برسد. [R19؛ D9]
- [x] 7.3 validator مسیر، اندازه، unified diff، preimage و file create/delete مجاز را بسازید؛ fixture traversal، secret path، unrelated change، malformed diff و SHA ناسازگار Rejected/Stale بدهد. [R19، R20؛ D9]
- [x] 7.4 بررسی تعارض دو patch و ترکیب validated را اضافه کنید؛ patchهای overlap Conflict و ترکیب سازگار فقط پس از validation دوباره قابل اعمال اعلام شوند. [R20؛ D9]
- [x] 7.5 artifact دانلود و نمونهٔ کد را با status مرحله‌ای و assumption نگه دارید؛ آزمون تولید/دانلود صفر working-tree apply/commit/push/merge ایجاد کند و patch stale دانلودی به SHA قدیمی برچسب داشته باشد؛ قرارداد patch را مستند کنید. [R19، R20، R22، R26؛ D9]

## 8. Sandboxed build and test validation

- [x] 8.1 قرارداد runner و BuildExecution مشترک را تأمین و host/project جدا را در صورت نیاز به سولوشن اضافه کنید؛ build ریشه و contract test preset/snapshot/patch/limits را پاس کنید و هر پروژهٔ جدید در CodeReviewer.slnx ثبت باشد. [R21؛ D1، D9]
- [x] 8.2 isolation واقعی حساب/فایل/شبکه و workspace موقت، quota و kill process tree را بسازید؛ malicious fixture نوشتن بیرون workspace/شبکهٔ نامجاز/فرزند بی‌پایان را مهار کند؛ بدون capability اجرا fail-closed باشد. [R21؛ D9]
- [x] 8.3 presetهای سروری .NET restore/build/test و redaction/byte cap خروجی را پیاده کنید؛ fixture MSBuild نامطمئن و output حساس ثابت کند shell دلخواه و log خام ایجاد نمی‌شود. [R10، R21؛ D9]
- [x] 8.4 validation original-head/patched-head با همان environment/preset را بسازید؛ تست هدفمند original-fail/patched-pass و regression موجود، همراه baseline failure classification را پاس کنید. [R21؛ D9]
- [x] 8.5 oracle مستقل معیار بیزینس/تست موجود را از generated test جدا کنید؛ patch دارای تست خودساختهٔ ناکافی FullyValidated نگیرد و نتیجهٔ ابزار نتواند با پاسخ مدل جعل شود. [R21؛ D9]
- [x] 8.6 feedback diagnostics به RepairAgent را با حداکثر دو دور اصلاح متصل کنید؛ scripted patch ابتدا build-fail و سپس pass شود و تکرار بیش از سقف و token budget متوقف گردد. [R22؛ D9]
- [x] 8.7 runner unavailable، unsupported language و cancellation را ادغام کنید؛ status عدم اجرا به TestsPassed تبدیل نشود، process باقی نماند و مسیر read-only review ادامه یابد؛ راهنمای نصب و smoke test sandbox را اجرا و ثبت کنید. [R07، R22؛ D9]

## 9. Independent evaluation and datasets

- [x] 9.1 schema dataset/item/run، immutable input hashes و development/holdout split بسازید؛ SQL migration، نسخهٔ frozen پس از اولین اجرا و عدم دسترسی tuner به labels holdout را آزمون کنید. [R24؛ D3، D10]
- [x] 9.2 Dataset پایلوت حداقل ۴۰ snapshot با splitهای ۲۰تایی، در هر split حداقل ۵ سالم و holdout دارای حداقل ۳۰ defect reference مستقل تهیه کنید؛ manifest fixture و oracle provenance موارد cross-file، business، deletion، security و patch را تأیید کند و محتوای واقعی نامجاز وارد نشود. [R24، R28؛ D10]
- [x] 9.3 matcher قضاوت relevance/finding/patch و metrics نسخه‌دار با denominator و Unknown صریح بسازید؛ unit test missing label، duplicate، disagreement، zero denominator و sample size را پاس کنید. [R15، R24؛ D10]
- [x] 9.4 اجرای variantها روی SHA/diff/policy/oracle یکسان با randomization ثبت‌شده و publication invariant=false بسازید؛ آزمون baseline/lexical/Agentic و model variant بدون write و input drift را پاس کنید. [R24، R26؛ D10]
- [x] 9.5 gate عددی D10 را با fixture سریع ولی کم‌دقت، critical miss، بهترِ معتبر و نمونهٔ ناکافی پیاده کنید؛ golden metric test نتیجهٔ Rejected/Eligible/InsufficientEvidence را تأیید کند. [R24؛ D10]
- [x] 9.6 semantic/hybrid adapter و opt-in embedding را به همین evaluator وصل کنید؛ عدم بهبود/مجوز مانع فعال‌سازی و outage به lexical fallback برسد؛ روش dataset labeling، metrics و gate را مستند کنید. [R09، R24؛ D6، D10]

## 10. Autonomous tuning and rollback

- [x] 10.1 schema AdaptivePolicyVersions/TuningCandidates/Promotions و snapshot immutable را اضافه کنید؛ SQL test CAS concurrent promotion، parent chain و frozen running run را پاس کنید. [R25؛ D3، D10]
- [x] 10.2 کنترل فوری کاهندهٔ بار از observed latency/429 را بسازید؛ clock/endpoint fixture بدون کانفیگ دستی concurrency/input را در سقف کم کند و افزایش بار یا تغییر کیفیت را به candidate بفرستد. [R23؛ D10]
- [x] 10.3 candidate generator از capability و BehavioralAssessment با allowlist تغییرها و override محترم بسازید؛ malicious candidate تغییر labels/policy/business/publication/test را رد و دلیل کوتاه ثبت کند. [R18، R23؛ D10]
- [x] 10.4 اتصال candidate به offline evaluator و محدودیت یک candidate/۲۴ ساعت و ۱۰٪ سقف بودجهٔ روزانه را پیاده کنید؛ property و SQL race test evaluation storm، token reservation و InsufficientEvidence را پاس کنند. [R04، R24، R25؛ D10]
- [x] 10.5 canary deterministic حداکثر ۱۰٪ با deadline هفت روز و حداقل outcome لازم D10 بسازید؛ fake clock تست insufficient labels، نمونهٔ کافی و عدم آلودگی trusted memory را پاس کند. [R24، R25؛ D10]
- [x] 10.6 promotion/rollback خودکار بر safety/critical/quality/completion/latency gate را پیاده کنید؛ fixture موفق promote و fixture پسرفت به baseline برگردد، بدون تغییر run جاری یا سقف سازمانی. [R23، R25؛ D10]
- [x] 10.7 توضیح نسخهٔ مؤثر، علت تغییر، محدودیت observed و توقف به دلیل شواهد ناکافی را در diagnostic report و راهنمای auto-tuning ثبت کنید؛ سناریوی مدل ضعیف/قوی و نبود feedback نشان دهد Review ادامه و promotion نامعتبر متوقف می‌شود. [R01، R18، R24، R28؛ D10]

## 11. Report, publication and data lifecycle

- [x] 11.1 flow شروع Agentic با انتخاب اتصال و تنظیم خودکار، progress task و حالت fallback را در UI فارسی اضافه کنید؛ component/HTTP acceptance از ثبت اتصال تا Review بدون فیلد فنی اجباری پاس شود. [R01، R28؛ D11]
- [x] 11.2 گزارش role/model، evidence provenance، حافظه، rule version، uncertainty، disagreement و coverage را بسازید؛ fixture امنیت ناقص و context missing هیچ موفقیت ساختگی نمایش ندهد. [R11، R14، R16، R28؛ D11]
- [x] 11.3 نمایش راه‌حل، diff LTR، replacement code، test proposal و مراحل validation/download را اضافه کنید؛ fixture ExampleOnly/Stale/BuildFailed/TestsPassed و HTML injection درست و escape‌شده render شوند. [R19–R22، R28؛ D9، D11]
- [x] 11.4 publication service را با verified finding، anchor معتبر و opt-in frozen متصل کنید؛ GitLab contract test progressive retry، head drift، deletion بدون anchor و evaluation با snapshot opt-in صفر write نامجاز بدهد. [R07، R15، R26؛ D11]
- [x] 11.5 safe metrics/event telemetry و artifact ACL/crypto/quota را اعمال کنید؛ تست secret canary و raw prompt/response/reasoning در همهٔ log/traceها غایب باشد و request id فقط در diagnostics مجاز دیده شود. [R10، R18، R28؛ D12]
- [x] 11.6 حذف اتمی Review و referenceهای memory/repair/tuning/evaluation را با semantics فعلی ادغام کنید؛ SQL integration run فعال را محافظت، حذف terminal را کامل، failure را rollback و run دیگر/profile/publication marker را حفظ کند. [R27؛ D3، D12]
- [x] 11.7 purge retention/repository و Legal Hold را برای index/evidence/memory/repair پیاده کنید؛ fixture پایان retention و hold، حذف وابسته و عدم stale retrieval را تأیید و راهنمای گزارش/انتشار/حذف را به‌روز کنید. [R09، R17، R27؛ D12]

## 12. End-to-end acceptance and staged rollout

- [x] 12.1 سناریوی جامع R28 را با دو مدل scripted دارای سقف متفاوت، rule مصوب، حافظهٔ معتبر، replan، finding و patch original-fail/patched-pass اجرا کنید؛ تمام output refs، budgets و no unintended writes را در test assert کنید. [R01–R28؛ M6]
- [x] 12.2 acceptance چند-worker، crash حین task، endpoint outage، context timeout، schema/length failure، cancellation و SHA drift را اجرا کنید؛ checkpoint موفق دوباره ارسال نشود و گزارش Partial/Stale به Completed تبدیل نشود. [R04–R10، R14؛ M1–M6]
- [x] 12.3 acceptance adaptive cycle با baseline/candidate/canary/promote و نسخهٔ پسرفت rollback را روی Dataset frozen اجرا کنید؛ هیچ self-label/holdout leakage/publication و عبور بودجه مجاز نباشد. [R18، R23–R26؛ M5]
- [x] 12.4 acceptance تزریق از repo/memory/model، secret path، revoked permission، malicious build و stale patch را اجرا کنید؛ zero unauthorized data/write و مهار side effectها شرط عبور باشد. [R10، R15، R17، R20، R21، R26؛ M2–M6]
- [x] 12.5 pipeline پذیرش SQL و sandbox را provision کند و dotnet build CodeReviewer.slnx و dotnet test CodeReviewer.slnx را اجرا کند؛ تست required skipped یا missing زیرساخت شکست gate باشد و تعداد/نام fixtureهای ضروری در نتیجه ثبت شوند. [R28؛ D12]
- [ ] 12.6 smoke opt-in با endpoint واقعی و متن مصنوعی، سپس pilot مخزن مجاز و دادهٔ پالایش‌شده اجرا کنید؛ capability واقعی، نرخ تکمیل، quality، patch و زمان/توکن را با baseline و sample size ثبت کنید؛ fake-provider success جای این gate نیست. [R02، R24، R28؛ M6]
- [x] 12.7 مسیر shadow → pilot → default مخزن جدید و rollback کامل M0–M6 را تمرین کنید؛ active tuning به baseline، dispatch agentic متوقف، leaseها drain و Legacy با تاریخچهٔ سالم اجرا شود؛ شواهد gate و دستورهای rollout را در راهنمای پذیرش ثبت کنید. [R01، R25، R28؛ Migration Plan]
