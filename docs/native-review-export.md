# Export بازبینی Native

Export یک projection فقط‌خواندنی و بدون side effect است. نسخهٔ schema فعلی `1` است و وضعیت واقعی manifest (`Completed`, `Incomplete`, `Failed`, `TimedOut`, `Cancelled`, `Stale`) همراه coverage، warning، usage و findingهای قابل مشاهده صادر می‌شود. zero findings در اجرای ناقص به معنی موفقیت نیست.

JSON با content type `application/json; charset=utf-8`، نام فایل امن `review-{run:N}.json` و ordering ثابت path/line/id تولید می‌شود. سقف خروجی ۱۰ MiB است.

SARIF نسخهٔ `2.1.0` با content type `application/sarif+json; charset=utf-8` تولید می‌شود. فقط anchorهای `ExactHunk`, `ExactHead`, `UniqueCrossFile` location دارند؛ `Ambiguous`, `Missing`, `Stale` با properties وضعیت ولی بدون location جعلی صادر می‌شوند. Unicode و HTML از serializer استاندارد عبور می‌کند.

نمونهٔ حداقلی بدون دادهٔ حساس:

```json
{
  "schemaVersion": 1,
  "status": "Incomplete",
  "coverage": { "selected": 2, "completed": 1, "failed": 1 },
  "warnings": ["ReflectionUnavailable"],
  "findings": []
}
```

Export فقط پس از revalidation actor و repository scope ساخته می‌شود؛ rejected candidate، diagnostics داخلی، prompt/response/reasoning، secret path و دادهٔ run دیگر در projection قرار نمی‌گیرند. preview، shadow، comparison و export هیچ discussion/status/label/commit ایجاد نمی‌کنند.
