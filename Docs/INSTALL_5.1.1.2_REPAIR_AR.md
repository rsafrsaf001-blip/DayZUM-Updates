# تركيب مرشح إصلاح DayZ Ultimate Manager V5.1.1.2

> هذه حزمة مصدر مرشحة، وليست EXE نهائياً. لا تستبدل EXE المستخدم ولا تنشرها قبل نجاح بوابات Windows.

## قبل التركيب
1. أغلق DayZ Ultimate Manager V5.
2. لا توقف السيرفر ولا تنقل مجلد DayZServer أو Workshop.
3. تأكد أن GitHub Desktop يعرض المستودع `DayZUM-Updates` والفرع `main`.
4. احتفظ بنسخة من مجلد المشروع المحلي خارج مجلد المستودع. لا تحذف مجلد `.git`.

## تطبيق المصدر
1. فك ضغط `DayZUM-Updates-5.1.1.2-REPAIR-CANDIDATE.zip` في مجلد مؤقت.
2. افتح المجلد الداخلي `DayZUM-Updates-main`.
3. انسخ محتوياته إلى مجلد المستودع المحلي الذي يفتحه GitHub Desktop.
4. وافق على دمج/استبدال ملفات المصدر عند الطلب. لا تستبدل مجلد `.git` ولا تحذف ملفات إعدادات المستخدم أو ملفات السيرفر.
5. افتح GitHub Desktop وتأكد أن التغييرات تخص ملفات المصدر والتوثيق والاختبارات وWorkflow فقط.

## تحقق Windows قبل Commit/Push
افتح PowerShell داخل جذر المستودع ونفّذ بالترتيب:

```powershell
python Tests\verify_source.py
.\Scripts\Check-Source.ps1
dotnet build src\DayZUM.V5\DayZUM.V5.csproj -c Release -warnaserror
```

يجب أن تنتهي الأوامر الثلاثة برمز خروج 0. يجب أن تعرض اختبارات Python نجاح 433/433، وأن تنفذ .NET harnesses التنفيذية دون فشل. إذا ظهر NOT RUN أو FAIL أو أي تحذير/خطأ في البناء، توقف وأرسل السجل؛ لا ترفع التعديل للنشر.

بعد ذلك شغّل `RUN_V5.bat` على بيئة اختبار/نسخة منفصلة، وليس على مجلد السيرفر الإنتاجي، وتحقق من فتح WPF والتنقل والإعدادات وTime Machine وEconomy.

## بعد نجاح التحقق
1. في GitHub Desktop راجع قائمة Changes كاملة.
2. Summary المقترح: `V5.1.1.2 reliability and release-gate fixes`
3. نفّذ Commit ثم Push.
4. افتح GitHub Actions وشغّل `Publish DayZ Ultimate Manager update` يدوياً على `main`.
5. الـWorkflow سيعيد تشغيل Check-Source والـharnesses وبناء Release مع `-warnaserror` قبل إنشاء/تحديث Release ونشر `update.json`.
6. تحقق من Release وملف `update.json` ورابط ZIP وبصمة SHA-256 قبل تجربة التحديث داخل البرنامج.

## تنبيه
التوقيع الرقمي للحزمة غير مفعّل في هذا المرشح؛ SHA-256 يتحقق من تطابق الملف مع المانيفست لكنه لا يثبت هوية الناشر إذا اختُرق حساب/مستودع GitHub. لا تعتبر هذه النسخة GO للنشر العام قبل إضافة توقيع موثوق ومراجعة الأمان المتبقية.
