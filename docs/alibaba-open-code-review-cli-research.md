# پژوهش: ابزار CLI متن‌باز Alibaba برای «open code review»

تاریخ بررسی: ۹ دسامبر ۲۰۲۶. این گزارش فقط بر منابع اولیهٔ خود پروژه‌ها (مخزن، مستندات، کد، release و license رسمی) تکیه دارد. پیوندهای OpenCodeReview به commit `9bfa7269` و پیوندهای Qwen Code به commit `14b79ec9` ثابت شده‌اند تا ادعاها با تغییر شاخهٔ `main` جابه‌جا نشوند.

## نتیجهٔ کوتاه و رفع ابهام نام

محتمل‌ترین منظور، با فاصلهٔ زیاد، **[Alibaba OpenCodeReview](https://github.com/alibaba/open-code-review)** و CLI آن با نام **`ocr`** است: نام مخزن دقیقاً `open-code-review` است، زیر سازمان رسمی `alibaba` قرار دارد، README آن نصب بستهٔ `@alibaba-group/open-code-review` و اجرای `ocr review` را مستند می‌کند، و CLI مشخصاً برای code review ساخته شده است ([README رسمی](https://github.com/alibaba/open-code-review/blob/9bfa7269ea73f58e527bc0782156e94181f2fc06/README.md)).

گزینهٔ دومِ قابل‌اشتباه **[Qwen Code](https://github.com/QwenLM/qwen-code)** است: یک coding-agent عمومی و متن‌باز متعلق به اکوسیستم Qwen/Alibaba که قابلیت `/review` و wrapper غیرتعاملی `qwen review run` دارد، اما نام محصول «Open Code Review» نیست و review فقط یکی از قابلیت‌های آن است ([مستند رسمی Code Review](https://github.com/QwenLM/qwen-code/blob/14b79ec9e6ca2a064af6f5c6658a5e4c1d0502ca/docs/users/features/code-review.md)، [README رسمی](https://github.com/QwenLM/qwen-code/blob/14b79ec9e6ca2a064af6f5c6658a5e4c1d0502ca/README.md)). بنابراین اگر کاربر دقیقاً عبارت «open code review alibaba» را گفته، انتخاب پیش‌فرض درست `alibaba/open-code-review` است؛ فقط اگر صراحتاً Qwen، `/review` یا `qwen review run` را ذکر کند باید Qwen Code را در نظر گرفت.

## OpenCodeReview / `ocr`: ماهیت و قابلیت‌ها

`ocr review` یک diff گیت را حل می‌کند، فایل‌های تغییرکرده را به‌صورت معنایی گروه‌بندی می‌کند، برای هر گروه sub-agent می‌فرستد و findingها را جمع می‌کند. ورودی می‌تواند تغییرات staged/unstaged/untracked فضای کار، یک commit با `--commit`، یا بازهٔ branch/ref با `--from` و `--to` باشد؛ `ocr scan` نیز محتوای کامل فایل‌ها/دایرکتوری یا کل مخزن را بدون تکیه بر diff بررسی می‌کند ([CLI reference، بخش review و scan](https://github.com/alibaba/open-code-review/blob/9bfa7269ea73f58e527bc0782156e94181f2fc06/pages/src/content/docs/en/cli-reference.md)).

قابلیت‌های مهم دیگر عبارت‌اند از preview بدون فراخوانی LLM، rules و excludeهای پروژه‌ای، context کسب‌وکار با `--background[-file]`، effortهای کم/متوسط/زیاد، concurrency و بودجهٔ token/tool، resume از session محلی، تحلیل جداگانهٔ Behavior/Impact برای commit/range، session viewer محلی و اتصال ابزارهای بیرونی از طریق MCP ([CLI reference](https://github.com/alibaba/open-code-review/blob/9bfa7269ea73f58e527bc0782156e94181f2fc06/pages/src/content/docs/en/cli-reference.md)، [MCP docs](https://github.com/alibaba/open-code-review/blob/9bfa7269ea73f58e527bc0782156e94181f2fc06/pages/src/content/docs/en/mcp.md)، [review rules](https://github.com/alibaba/open-code-review/blob/9bfa7269ea73f58e527bc0782156e94181f2fc06/pages/src/content/docs/en/review-rules.md)).

## نصب و اجرای CLI

پیش‌نیاز مستندشده Git 2.41 یا جدیدتر است. مسیر اصلی نصب `npm install -g @alibaba-group/open-code-review` است؛ binaryهای release برای Linux، macOS و Windows روی amd64/arm64، اسکریپت نصب، Homebrew و build از source با Go/Make نیز مستند شده‌اند ([installation](https://github.com/alibaba/open-code-review/blob/9bfa7269ea73f58e527bc0782156e94181f2fc06/pages/src/content/docs/en/installation.md)، [install.sh رسمی](https://github.com/alibaba/open-code-review/blob/9bfa7269ea73f58e527bc0782156e94181f2fc06/install.sh)). اجرای متعارف:

```bash
npm install -g @alibaba-group/open-code-review
ocr config provider
ocr config model
ocr llm test

ocr review                          # تغییرات محلی
ocr review --from main --to HEAD    # بازهٔ commit/ref
ocr review --commit <sha>           # یک commit
ocr scan --path src                 # اسکن محتوای کامل
ocr review --format json --audience agent --output result.json
```

فرمان‌های config به‌صورت تعاملی provider/model و اتصال را تنظیم و تست می‌کنند؛ برای automation می‌توان config یا متغیرهای `OCR_LLM_*` را به‌کار برد ([README](https://github.com/alibaba/open-code-review/blob/9bfa7269ea73f58e527bc0782156e94181f2fc06/README.md)، [configuration](https://github.com/alibaba/open-code-review/blob/9bfa7269ea73f58e527bc0782156e94181f2fc06/pages/src/content/docs/en/configuration.md)).

## مدل‌ها، protocolها و self-host/offline

OCR به یک مدل خاص Alibaba قفل نیست. پیاده‌سازی رسمی چهار protocol را تفکیک می‌کند: Anthropic Messages، Anthropic روی AWS Bedrock با SigV4، OpenAI-compatible Chat Completions، و OpenAI Responses؛ providerهای ذخیره‌شده و `custom_providers` قابل انتخاب‌اند ([کد client رسمی](https://github.com/alibaba/open-code-review/blob/9bfa7269ea73f58e527bc0782156e94181f2fc06/internal/llm/client.go)، [configuration](https://github.com/alibaba/open-code-review/blob/9bfa7269ea73f58e527bc0782156e94181f2fc06/pages/src/content/docs/en/configuration.md)). در نتیجه endpointهای self-hosted/OpenAI-compatible و مدل محلی از جمله Ollama قابل استفاده‌اند، به‌شرط آن‌که مدل **native structured tool calling** داشته باشد؛ مدل‌هایی که فقط tool call را در متن روایت می‌کنند کار نمی‌کنند ([FAQ رسمی، local models/Ollama](https://github.com/alibaba/open-code-review/blob/9bfa7269ea73f58e527bc0782156e94181f2fc06/pages/src/content/docs/en/faq.md)).

«Self-host» به معنی قابل‌اجرابودن binary و endpoint مدل در زیرساخت خود کاربر است، نه وجود یک سرویس سرور مستقل الزامی. اجرای کاملاً air-gapped فقط زمانی عملی است که binary/dependencies قبلاً در محیط حاضر، مخزن گیت محلی، و endpoint مدل محلیِ سازگار در دسترس باشند. در native mode، diff و snippetهایی که ابزار read می‌خواند به endpoint مدل پیکربندی‌شده ارسال می‌شود، اما session JSONL و ruleها محلی می‌مانند ([FAQ، دادهٔ ارسالی](https://github.com/alibaba/open-code-review/blob/9bfa7269ea73f58e527bc0782156e94181f2fc06/pages/src/content/docs/en/faq.md)). در **Delegation Mode** خود OCR مدل را صدا نمی‌زند و host coding agent بازبینی را انجام می‌دهد؛ این حالت API key جداگانه برای OCR نمی‌خواهد، ولی طبیعتاً offline بودن آن به مدل/احراز هویت همان host agent بستگی دارد ([README، مقایسهٔ native/delegation](https://github.com/alibaba/open-code-review/blob/9bfa7269ea73f58e527bc0782156e94181f2fc06/README.md)، [delegate docs](https://github.com/alibaba/open-code-review/blob/9bfa7269ea73f58e527bc0782156e94181f2fc06/pages/src/content/docs/en/integrations/delegate.md)).

## ورودی، خروجی و قرارداد automation

ورودی اصلی diff/commit/range یا فایل‌های current working tree است، همراه با rule JSON، excludeها و background اختیاری. خروجی `text` انسانی، یک سند `json` قابل‌پردازش، یا گزارش `SARIF 2.1.0` برای GitHub Code Scanning است؛ `--output` فایل UTF-8 می‌نویسد و در JSON/SARIF progress روی stderr می‌رود تا stdout parseable بماند. findingها path، line، content و severity دارند و JSON علاوه بر summary می‌تواند coverage/manifest، usage، warning و session id بدهد ([CLI reference، flags و JSON](https://github.com/alibaba/open-code-review/blob/9bfa7269ea73f58e527bc0782156e94181f2fc06/pages/src/content/docs/en/cli-reference.md)).

قرارداد exit ساده است: `0` برای completion/skip (حتی صفر finding و بعضی warningها یا توقف صرفاً ناشی از budget) و `1` برای fatal error یا failure عملیاتی یک گروه مانند timeout/provider/config؛ در حالت failure نیز یافته‌های موجود پیش از خروج emit می‌شوند. پس CI باید علاوه بر exit code، `warnings` و `manifest.coverage.failed` را برای کامل‌بودن coverage بخواند ([CLI reference، exit codes](https://github.com/alibaba/open-code-review/blob/9bfa7269ea73f58e527bc0782156e94181f2fc06/pages/src/content/docs/en/cli-reference.md)).

## CI و Pull/Merge Request

مخزن رسمی یک composite GitHub Action و نمونه‌های آماده برای GitHub Actions و GitLab CI دارد. Action در PR، CLI را نصب می‌کند، merge-base/head را می‌سازد، `ocr review ... --format json` را اجرا می‌کند و inline review comment و summary می‌فرستد؛ workflowهای on-demand و checkpoint/range نیز مستند شده‌اند ([GitHub Actions example](https://github.com/alibaba/open-code-review/blob/9bfa7269ea73f58e527bc0782156e94181f2fc06/examples/github_actions/README.md)، [action.yml](https://github.com/alibaba/open-code-review/blob/9bfa7269ea73f58e527bc0782156e94181f2fc06/action.yml)). راهنمای CI رسمی همچنین GitLab CI را برای Merge Request پوشش می‌دهد و Gerrit/GitFlic را به‌عنوان integrationهای موجود معرفی می‌کند ([CI integration docs](https://github.com/alibaba/open-code-review/blob/9bfa7269ea73f58e527bc0782156e94181f2fc06/pages/src/content/docs/en/integrations/ci.md)).

نکتهٔ امنیتی مهم: نمونهٔ GitHub از `pull_request_target` استفاده می‌کند و کد PR نامطمئن نباید با secrets در همان trust boundary اجرا شود؛ مستند رسمی توضیح می‌دهد که Action blobها را fetch و diff را review می‌کند. برای pinning قابل‌بازتولید نیز بهتر است به tag یا SHA متصل شد، نه `@main` ([README نمونهٔ GitHub Actions](https://github.com/alibaba/open-code-review/blob/9bfa7269ea73f58e527bc0782156e94181f2fc06/examples/github_actions/README.md)).

## مجوز، بلوغ و فعالیت

کد تحت **Apache License 2.0** منتشر شده است ([LICENSE رسمی](https://github.com/alibaba/open-code-review/blob/9bfa7269ea73f58e527bc0782156e94181f2fc06/LICENSE)). پروژه binaryهای چندسکویی، بستهٔ npm، مستندات مفصل، تست/build رسمی، plugin برای چند coding agent و releaseهای versioned دارد. در تاریخ این بررسی آخرین release رسمی **v1.14.9 در ۴ دسامبر ۲۰۲۶** است و شاخهٔ اصلی نیز در ۹ دسامبر ۲۰۲۶ commit داشته است؛ این‌ها نشانهٔ فعالیت زیادند، ولی شمارهٔ نسخه یا تعداد قابلیت‌ها به‌تنهایی تضمین پایداری production یا کیفیت review نیستند ([release v1.14.9](https://github.com/alibaba/open-code-review/releases/tag/v1.14.9)، [commit بررسی‌شده](https://github.com/alibaba/open-code-review/commit/9bfa7269ea73f58e527bc0782156e94181f2fc06)، [contributing/build](https://github.com/alibaba/open-code-review/blob/9bfa7269ea73f58e527bc0782156e94181f2fc06/CONTRIBUTING.md)).

## محدودیت‌ها و ملاحظات تصمیم‌گیری

- کیفیت، هزینه و latency مستقیماً تابع مدل، اندازهٔ diff، effort و تعداد roundهاست؛ `high` سه round و `medium` دو round دارد و هزینه/زمان بیشتر می‌شود ([CLI reference](https://github.com/alibaba/open-code-review/blob/9bfa7269ea73f58e527bc0782156e94181f2fc06/pages/src/content/docs/en/cli-reference.md)).
- مدل محلی باید tool calling ساختاریافته و context کافی داشته باشد؛ صرف سازگاری اسمی با OpenAI API کافی نیست ([FAQ](https://github.com/alibaba/open-code-review/blob/9bfa7269ea73f58e527bc0782156e94181f2fc06/pages/src/content/docs/en/faq.md)).
- گروهی که prompt اولیه‌اش از ۸۰٪ سقف context عبور کند skip می‌شود و warning می‌گیرد؛ partial failure ممکن است یافته‌های ناقص تولید کند و automation باید coverage را بررسی کند ([FAQ، large groups](https://github.com/alibaba/open-code-review/blob/9bfa7269ea73f58e527bc0782156e94181f2fc06/pages/src/content/docs/en/faq.md)).
- session logها می‌توانند متن source را دربر داشته باشند و روی دیسک محلی ذخیره می‌شوند؛ retention/permissions آن‌ها باید با سیاست امنیتی سازمان هماهنگ شود ([CLI reference، session logs](https://github.com/alibaba/open-code-review/blob/9bfa7269ea73f58e527bc0782156e94181f2fc06/pages/src/content/docs/en/cli-reference.md)).
- این ابزار جایگزین approval انسانی نیست: LLM finding ممکن است false positive/negative باشد، و خروجی صفر finding تضمین بی‌نقص‌بودن تغییر نیست. خود قرارداد خروجی نیز «skip» را از «review شد ولی finding نداشت» جدا می‌کند؛ CI باید این دو را اشتباه نگیرد ([CLI reference، JSON skipped/complete](https://github.com/alibaba/open-code-review/blob/9bfa7269ea73f58e527bc0782156e94181f2fc06/pages/src/content/docs/en/cli-reference.md)).

## جایگاه Qwen Code در انتخاب

Qwen Code نیز Apache-2.0 است ([LICENSE](https://github.com/QwenLM/qwen-code/blob/14b79ec9e6ca2a064af6f5c6658a5e4c1d0502ca/LICENSE)) و `/review` آن local changes، file و GitHub PR را می‌پذیرد؛ effortهای چندمرحله‌ای، worktree ایزوله، `--comment` برای inline PR comments، `--fix` برای تغییر working tree، resume و headless `qwen review run ... --json --fail-on request-changes` را مستند می‌کند ([Code Review docs](https://github.com/QwenLM/qwen-code/blob/14b79ec9e6ca2a064af6f5c6658a5e4c1d0502ca/docs/users/features/code-review.md)). این گزینه برای کاربری مناسب‌تر است که از قبل Qwen Code را به‌عنوان agent تعاملی می‌خواهد؛ برای یک review CLI مستقل، خروجی SARIF/JSON مشخص و CIهای چند میزبان، `ocr` تطابق مستقیم‌تری با عبارت و نیاز است.

## توصیهٔ نهایی

برای ارزیابی یا integration در این مخزن، از **`alibaba/open-code-review` / `ocr`** شروع کنید. ابتدا `ocr review --preview --format json` را بدون هزینهٔ مدل روی یک diff واقعی اجرا کنید، سپس یک endpoint self-hosted دارای tool calling را با `ocr llm test` بسنجید، و در CI خروجی JSON/SARIF، exit code و coverage manifest را هم‌زمان gate کنید. Qwen Code را فقط در صورتی به‌عنوان گزینهٔ اصلی انتخاب کنید که هدف، یک coding-agent عمومی با review تعاملی و posting مستقیم روی GitHub PR باشد.
