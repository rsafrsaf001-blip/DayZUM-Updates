
## V5.1 — Mod Library subscription fix (source implementation)
- Reads DayZ App ID 221100 subscriptions through the read-only local Steamworks client interface.
- Merges subscribed IDs with local Workshop content; subscribed items with incomplete downloads remain visible.
- Shows separate subscribed/downloaded/server-registered counters and Steam preview images when available.
- Removes the detached Workshop comparison route from primary navigation; Mod Library is the single user-facing destination.
- Steam unavailable / DayZ currently running falls back to local downloads. No subscribe/download/unsubscribe action is issued.
- Static checks and source-level harness added; Windows Release build and live Steam validation remain pending.
# V5.1 — Workshop Library Fix 01

- دمج استعراض ملفات DayZ Workshop المنزّلة محلياً داخل Mod Library، وإزالة الانتقال إلى صفحة Workshop المقارنة المنفصلة.
- إضافة Steam metadata العامة وصور المعاينة المخزنة محلياً، البحث، حالة manifest وحالة التسجيل بالسيرفر.
- فحوص المصدر: **397/397 PASS**، وتشمل اكتشاف مسار Workshop ودمج الاشتراكات وحالات الملفات والقوائم.
- Harness مكتبة المودات موجود ويحتاج تشغيله على Windows مع .NET SDK 10؛ لم يُنفّذ بناء WPF أو اختبار Steamworks حي في بيئة التجهيز.
- لا يوجد مفتاح ناشر أو سر داخل EXE؛ قراءة الاشتراكات تتم عبر واجهة Steamworks المحلية في عميل Steam الحالي.

---

# حالة البناء وضمان الجودة — DayZ Ultimate Manager V5 · DEV 0.6 · BUILD 18

## BUILD 18 — استكمال المرحلة 1

تشمل الحزمة الدفعات 2–4 من المرحلة 1: Time Machine + Safe Mode، Automated Investigator، وTray / Windows notification balloons / Health Score. حافظت على مركز القيادة الحي من BUILD 17 HOTFIX 01.

### ما تم تضمينه
- Snapshot root المحدد، server-scoped collection، manifest + SHA-256، retention، partial manifest، comparison، pre-restore، rollback وpath traversal/reparse-point protection.
- Safe Mode مع LKG واحدة وSafe Baseline، preview وconfirmation وحفظ عبر ConfigurationService.
- bounded log tail مع FileShare.ReadWrite|Delete، rotation/truncation، bounded queue/evidence، redaction، crash snapshots، auto-restart OFF default.
- Win32 tray icon، double-click restore، right-click Open/Exit، cleanup على exit، Windows shell notification balloons.
- Weighted Health Score with explicit Unknown exclusions.

### نتائج فحوص الإعداد
- Python `Tests/verify_source.py`: **330/330 PASS** (فحوص مصدر/بنية ثابتة فقط). يذكر السكربت صراحةً أن الـHarness التنفيذي لم يُشغّل عند غياب dotnet؛ ويشغّله آلياً عند توفر SDK.
- XML/XAML parsing وJSON parsing وZIP integrity: تُنفّذ ضمن verify_source.py.
- dotnet build: لم يُنفّذ في بيئة إعداد هذه الحزمة لعدم توفر .NET SDK؛ لا توجد نتيجة مؤكدة لصفر التحذيرات/الأخطاء بعد.
- Scripts/Check-Source.ps1: لم يُنفّذ هنا لعدم توفر PowerShell؛ السكربت يشغّل parser harness وPhase1RemainingHarness على Windows عند توفر dotnet.
- WPF interactive, Tray/balloons, Steam/DayZ/BattlEye live and crash-restart tests: تتطلب Windows وسيرفر اختبار؛ راجع خطة الاختبار اليدوي.

### حدود معروفة يجب عدم إخفائها
- إشعارات هذه النسخة Windows Shell notification balloons وليست Windows Action Center Toast الحديثة.
- لا يوجد في بيئة التحضير تأكيد فعلي على سلوك Win32 Tray/balloon أو WPF runtime.
- مسار Profiles غير معروف ما لم يحدده المستخدم. اللقطة التي لا تستطيع الوصول إليه Partial ولا يجوز استخدامها للاستعادة.
- نشر Windows self-contained لم يُنفّذ في بيئة التحضير. يجب اعتماد 0 Warning / 0 Error وExit 0 وفحوص المصدر على جهاز Windows قبل اعتبار الحزمة جاهزة للاستخدام.

## أوامر بوابات Windows

```powershell
dotnet build src\DayZUM.V5\DayZUM.V5.csproj -c Release
.\Scripts\Check-Source.ps1
python Tests\verify_source.py
```

ثم شغّل الاختبار اليدوي في `Tests/PHASE_1_BATCHES_2_TO_4_MANUAL_TESTS_AR.md` على سيرفر تجريبي.


---

# V5.1.1.2 — Reliability repair candidate

## إصلاحات المصدر في هذه الدفعة
- Economy Center: قبل استبدال أي XML، تُجهّز نسخة `.previous` واحدة لكل ملف XML متغير. تُستبدل النسخة السابقة عند التعديل التالي ولا تُنشأ سلسلة نسخ أو مجلدات متراكمة. إذا فشل تجهيز النسخ السابقة أو الملفات الجديدة قبل الاستبدال، تبقى ملفات XML الحية دون تغيير. يستمر rollback المؤقت عند فشل استبدال مجموعة الملفات.
- Time Machine: أضيف حارس داخل الخدمة نفسها يمنع الاستعادة إذا كان السيرفر يعمل أو تعذر التحقق من حالته. يعاد التحقق بعد إنشاء pre-restore snapshot وقبل كل استبدال ملف. تم ربط الحارس بحالة ServerProcessService، وأضيف سيناريو harness.
- الإصدار والمانيفست: رُفع إصدار المصدر إلى 5.1.1.2، وتم تحديث تحقق PowerShell ومصدر Python والتوثيق والمانيفست.

## التحقق المنفذ في بيئة الإعداد
- `python Tests/verify_source.py`: **431/431 PASS** (فحوص مصدر ساكنة وبنية).
- `python Scripts/Generate-SourceManifest.py`: نجح، 131 ملفاً و431 فحصاً ساكناً، وتم التحقق من SHA-256 للملفات عبر المانيفست في الاختبار.
- اختبارات .NET التنفيذية الخمسة: **لم تُشغّل** لأن .NET SDK غير متوفر في بيئة الإعداد.
- `dotnet build`, `dotnet publish`, `Scripts/Check-Source.ps1`, WPF runtime، واختبارات DayZ/Steam/RCon الحية: **لم تُنفّذ**.

## بنود لم تُغلق ولا يجوز اعتبارها محلولة
- توقيع الحزمة والتحقق من توقيع الناشر (Authenticode/Ed25519): يحتاج مفتاح توقيع خاصاً محفوظاً لدى المالك/Secrets، ولا يجوز اختلاق مفتاح أو وضع سر داخل المستودع. SHA-256 وحده يكشف تلف النقل لكنه لا يثبت هوية الناشر.
- تثبيت GitHub Actions على commit SHAs موثوقة: يتطلب التحقق من SHAs الرسمية الحالية لكل Action قبل التثبيت؛ لم يتم تخمينها.
- تدقيق شامل لكل صفحات العربية/الإنجليزية وRTL، توحيد جذور بيانات LocalAppData مع ترحيل آمن، تدوير السجلات/تصنيف الأخطاء، وقياس أداء Investigator.
- Windows build/runtime and all executable harnesses remain mandatory before a GO decision.

**الحالة: REPAIR CANDIDATE — NO-GO للنشر العام إلى أن تنجح بوابات Windows والتوقيع ومراجعة الأمان المتبقية. لا تستبدل EXE العامل الآن.**
