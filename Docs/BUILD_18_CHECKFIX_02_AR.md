# BUILD 18 — CHECKFIX 02

## سبب توقف المشغّل
كان `Check-Source.ps1` يبحث عن النص `PREVIEW &amp; APPLY SAFE BASELINE` داخل `TimeMachinePageViewModel.cs`، رغم أن النص عنوان زر موجود في `Views/TimeMachineView.xaml`. لذلك أوقف فحص المصدر `RUN_V5.bat` قبل الوصول إلى `dotnet publish`.

## الإصلاح
- قراءة `Views/TimeMachineView.xaml` بصورة مستقلة والتحقق من عناوين الأزرار وربط الأوامر به.
- إبقاء التحقق من رسائل التأكيد ومعالجات الأوامر داخل `TimeMachinePageViewModel.cs`.
- إضافة فحص Python يمنع رجوع الخطأ نفسه.
- معالجة تحذيرات nullable التي ظهرت في سجل Windows: فحص null صراحةً بعد فك manifest، وإضافة نص احتياطي عند غياب SnapshotPath، وحساب اسم مجلد اللقطة في الاختبار التنفيذي بعد تحقق صريح من المسار.

## نتائج التحقق المتاحة في بيئة إعداد الحزمة
- `python Tests/verify_source.py`: 329/329 PASS.
- تحليل ملفات XAML/JSON وملف ZIP: PASS.
- لم تُنفّذ أوامر `dotnet build` أو `Check-Source.ps1` أو الاختبارات التنفيذية C# في بيئة الإعداد الحالية لعدم توفر .NET SDK وPowerShell. يجب التحقق منها على Windows قبل اعتبار النشر ناجحاً.
