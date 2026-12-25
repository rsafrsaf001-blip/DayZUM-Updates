# خريطة الطريق — تحديث DEV 0.6 BUILD 18

## المرحلة 1 — الدفعات 1–4 / BUILD 18
تم تنفيذ المصدر للدفعات الأربع: مركز القيادة الحي، Time Machine + Safe Mode، Automated Investigator، وTray / Windows notification balloons / Health Score. اجتازت فحوص المصدر الثابتة 330/330. بناء Windows وCheck-Source والـHarness التنفيذي واختبارات WPF/DayZ/RCon الحية ما زالت مطلوبة قبل الاعتماد التشغيلي.

تظل الخصائص المرفوضة خارج الخطة: لوحة جوال/ويب، Discord، مزامنة مجموعات Workshop، وحزم نقل/استنساخ الخادم. الإشعارات الحالية Shell balloons وليست Action Center Toast الحديثة.

---

# خطة DayZ Ultimate Manager V5 الشاملة

جميع الميزات التالية جزء من هدف الإصدار النهائي. تُنفذ هندسياً على مراحل داخل مشروع واحد، ولا يُسلّم الإصدار النهائي قبل اجتياز بوابات الجودة.

## المرحلة 1 — الأساس والتحكم ونقل V4
- Core / MVVM / SQLite data layer.
- Server Control + Game Launcher.
- التشغيل المنفصل والمشترك، مراقبة العمليات، منع النسخ المكررة، الإيقاف الآمن عبر RCon بعد إثباته.
- نقل الوظائف الأربع: تسجيل المودات، مزامنة Launcher، كشف المودات الموجودة، التثبيت وإدارة الإصدارات.
- Settings + security + one rolling previous version لكل ملف محمي.

## المرحلة 2 — المودات والإعدادات
- Mod Center / Workshop Discovery.
- إدارة الإضافة والتحديث والإزالة والإيقاف والاستئناف بموافقة واضحة.
- Dependency Graph، Load Order Advisor، Compatibility Matrix، PBO / BIKEY / BISIGN checks.
- Workshop ↔ Server SHA-256 parity.
- Configuration Studio، XML validation، Profiles، Change Preview.

## المرحلة 3 — التشخيص والمراقبة
- Log Center، RPT parser، local diagnostics.
- Deep Investigation، event correlation، crash timeline.
- CPU / RAM / process monitoring.
- Crash Watchdog، Session Intelligence، reports.

## المرحلة 4 — DayZ AI Expert
- سحابي فقط بعد اختيار مزود وتخزين API key بأمان.
- لا استدعاءات مدفوعة ولا رفع سجلات دون تفعيل وموافقة.
- DayZ knowledge sources، diagnosis grounded in citations/evidence، safe repair plans.
- AI Persistent Knowledge قابلة للمراجعة والتعديل والحذف.
- عند غياب الإنترنت تبقى أدوات الإدارة والتشخيص المحلية الأساسية.

## المرحلة 5 — الأنظمة المتقدمة وتجربة الاستخدام
- Digital Twin.
- Smart Simulator للتحليل الساكن وتوقع المخاطر دون ضمان runtime.
- Automation Center (الإجراءات الخطرة تتطلب موافقة).
- Unified Command System.
- Performance & Session intelligence المتقدمة.
- Knowledge Center.
- تحسينات الواجهة والمؤثرات الخفيفة مع تقليلها/إيقافها أثناء اللعب.

## المراكز الاثنا عشر
1. Dashboard
2. Server Control
3. Mod Center
4. DayZ AI Expert
5. Deep Investigation
6. Digital Twin
7. Smart Simulator
8. Performance & Sessions
9. Configuration Studio
10. Automation Center
11. Knowledge Center
12. Settings & Security

## بوابات الجودة
- Functional tests.
- Integration tests.
- Regression tests لوظائف V4 الأربع.
- Reliability / recovery tests.
- Security and secret-handling checks.
- Performance and responsiveness tests.
- Windows x64 publish / install validation.
- DayZ + Steam live tests على جهاز المستخدم.


## Phase 1 — BUILD 18
تم تنفيذ Time Machine + Safe Mode، Automated Investigator، وTray/notification balloons/Health Score في المصدر. تُراجع بوابات Windows والاختبارات الحية حسب `Docs/PHASE_STATUS_AR.md` و`Tests/PHASE_1_BATCHES_2_TO_4_MANUAL_TESTS_AR.md`. لم يبدأ العمل على مرحلة 2 أو 3.
