# BUILD 18 — CHECKFIX 01

## سبب المشكلة
كان فحص `Check-Source.ps1` يبحث عن النص `PREVIEW &amp; APPLY SAFE BASELINE` داخل `TimeMachinePageViewModel.cs`، بينما هذا النص هو عنوان زر داخل `Views/TimeMachineView.xaml`. لذلك كان الفحص يرفض المصدر رغم وجود زر Safe Baseline وربطه بالأمر `ApplySafeBaselineCommand`.

## الإصلاح
- أصبح الفحص يقرأ `Views/TimeMachineView.xaml` بصورة مستقلة.
- يتحقق من أزرار مقارنة اللقطة واستعادتها، وLast Known Good، وتطبيق Safe Baseline وربطها بأوامر ViewModel.
- يبقى التحقق من منطق المقارنة ورسائل التأكيد داخل `TimeMachinePageViewModel.cs`.
- أضيف فحص Python متقاطع بين XAML وViewModel، وأُحدّث `SOURCE_MANIFEST.json` إلى 327 فحصاً.

## نطاق التغيير
تعديل فحوص المصدر والتوثيق والمانيفست فقط. لا تغيير في سلوك التطبيق أو خدمات Time Machine/Safe Mode.

## نتائج بيئة إعداد الحزمة
يجب تشغيل `dotnet build` و`Scripts/Check-Source.ps1` واختبارات C# التنفيذية على Windows؛ لا تُسجّل هذه النتائج كناجحة ما لم تُنفذ فعلياً هناك.
