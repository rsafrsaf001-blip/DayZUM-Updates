# اختبارات BUILD 16 HOTFIX 01

## ما يمكن التحقق منه آلياً في المصدر

- عدم وجود تعريف ثانٍ لخاصية `IsBusy` في `ServerControlPageViewModel` أو `ModCenterPageViewModel`.
- استدعاء `OnIsBusyChanged` من الخاصية الموروثة مع تحديث `CanExecuteChanged` في الصفحات المشتقة.
- تطبيع أي قيمة RCon قديمة إلى `127.0.0.1` عند تحميل الإعدادات أو نسخها، وعرض القيمة الفعلية نفسها في Settings.
- إعادة ضبط حاجز الحفظ بعد نجاح قراءة `settings.json` الحالي.
- التعامل مع `NotSupportedException` عند قراءة `settings.json.previous` ذي SchemaVersion أحدث، مع إبقاء الحفظ محظوراً لحماية الملف.
- التمييز بين إلغاء المستخدم وانتهاء مهلة BattlEye RCon الداخلية البالغة أربع ثوانٍ.

## اختبار Windows آلي معزول

يوجد Harness مستقل لا يعدّل إعدادات التطبيق الحقيقية. ملفات الاختبار التجريبية تُنشأ داخل `%TEMP%` ثم تُحذف بأفضل جهد. عند سيناريو فشل القراءة المتوقع، قد يكتب مسجل تشخيص التطبيق ملفاً محلياً تحت `%LOCALAPPDATA%\DayZUltimateManagerV5\Logs`، وهو أثر تشخيصي مقصود:

```powershell
dotnet run --project Tests\ConfigurationServiceAtomicHarness\ConfigurationServiceAtomicHarness.csproj -c Release
```

السيناريوهات:

1. ينشئ `settings.json` تجريبياً، ثم يفتحه بقفل حصري لمحاكاة فشل I/O. يتأكد أن `SaveAsync` محظور أثناء الفشل. بعد تحرير القفل، يستدعي `LoadAsync` مرة أخرى ثم يتأكد أن الحفظ ينجح.
2. ينشئ `settings.json.previous` بإصدار SchemaVersion=2، ويتأكد أن التحميل لا يسقط التطبيق، وأن رسالة التحذير واضحة، وأن الحفظ محظور، وأن SHA-256 للملف السابق لم يتغير.

## اختبارات يدوية مطلوبة على Windows قبل اعتماد الإصلاح

1. شغّل `dotnet build src\DayZUM.V5\DayZUM.V5.csproj -c Release` وتحقق من `0 Warning(s), 0 Error(s)`. راجع أن تحذيرات CS0108 الثلاثة مواضع (أربعة أسطر سجل بسبب تكرار التحذير) لم تعد تظهر.
2. شغّل `Scripts\Check-Source.ps1` وتأكد من Exit Code 0.
3. شغّل `python Tests\verify_source.py` وتأكد من أن جميع الفحوص تنجح.
4. في نسخة اختبار فقط، ضع `RconHost` قديماً غير محلي داخل settings.json. افتح Settings وتأكد أن الواجهة تعرض `127.0.0.1`، ثم احفظ وأعد التشغيل، وتأكد أن القيمة المحفوظة/المستخدمة loopback.
5. جرّب Stop Server مع RCon محلي لا يرد: بعد نحو 4 ثوانٍ يجب أن تظهر رسالة timeout واضحة، ويجب ألا ينفذ البرنامج Kill أو taskkill.
6. جرّب إلغاء المستخدم أثناء انتظار RCon (إن أتاح الأمر إلغاءً في الواجهة مستقبلاً) وتأكد من بقاء الإلغاء منفصلاً عن رسالة timeout.

لا تغيّر ملفات الخادم الحقيقية أو كلمات مرور RCon أثناء هذه الاختبارات؛ استخدم نسخة اختبار وبيانات مؤقتة.
