# BUILD 18 — CHECKFIX 03

## سبب توقف RUN_V5.bat
كان `Scripts/Check-Source.ps1` يشترط أن تكون قيمة `staticVerification.sourceChecksPassed` مساوية لـ326، بينما `Tests/verify_source.py` والمانيفست كانا قد وصلا إلى 329. لذلك فشل فحص المانيفست قبل مرحلة `dotnet publish`.

## الإصلاح
- تحديث العدد المتوقع في PowerShell إلى 330 بعد إضافة فحص انحدار جديد.
- إضافة فحص إلى `verify_source.py` يتأكد من تطابق العدد المتوقع في `Check-Source.ps1` مع `SOURCE_MANIFEST.json`.
- مزامنة عدد الفحوص الحالي في المانيفست والوثائق إلى 330/330.
- لا تغيير في وظائف التطبيق أو خدماته أو إعداداته.

## التحقق في بيئة إعداد الحزمة
- `python Tests/verify_source.py`: 330/330 PASS.
- فحص اتساق عدد الفحوص بين Python وPowerShell والمانيفست: PASS.
- لم يُنفّذ PowerShell أو `dotnet build/publish` في بيئة الإعداد الحالية؛ يجب تأكيدهما على Windows.
