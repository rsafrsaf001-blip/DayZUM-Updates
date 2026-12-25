
## V5.1 — Mod Library subscription fix (source implementation)
- Reads the signed-in DayZ account subscriptions through local Steamworks `ISteamUGC` (App ID 221100), with a bounded read-only bridge.
- Merges subscriptions with local Workshop files; subscribed items remain visible while downloads are pending.
- Shows distinct subscribed/downloaded/server-registered counts and Steam preview images when available.
- Removes the obsolete Workshop comparison page and view files; Mod Library is the only user-facing mod library.
- If Steam is unavailable or DayZ is running, the library gives a simple bilingual fallback and retains local items. No subscribe/download/unsubscribe action is issued.
- Source verification: 397/397 passed. Windows Release build, executable Workshop harness and live Steam validation remain pending.
# أحدث تحديث — V5.1 Workshop Library Fix 01

## ما تم تغييره في المصدر
- دمج مكتبة Steam Workshop المحلية داخل **Mod Library** وإزالة صفحة Workshop المنفصلة من التنقل، حتى لا تظهر صفحة مقارنة فارغة خارج القائمة.
- اكتشاف المجلدات الرقمية في `steamapps/workshop/content/221100` تلقائياً من مسار السيرفر أو المسار المضبوط، وقراءة `meta.cpp` وعداد PBO.
- قراءة `appworkshop_221100.acf` لتمييز المجلدات المدرجة في بيان تنزيل Steam عن المجلدات المحلية غير المدرجة.
- جلب الأسماء وصور المعاينة العامة عبر واجهة Steam العامة، مع تخزين الصور محلياً وعدم حذف النتائج المحلية عند تعذر الاتصال.
- إضافة البحث والعدّادات وإعادة الفحص، وتصحيح تصادم مفتاح ترجمة قديم كان سيغيّر تسمية اللغة في Settings.
- إبقاء قائمة التنقل الأساسية من ثمانية أقسام وإزالة زر OPEN WORKSHOP المنفصل.

## ما لا تدّعيه هذه الدفعة
- المكتبة تعرض العناصر ذات الملفات المحلية المنزّلة؛ لا تستطيع تأكيد اشتراك Steam الخاص أو عرض العناصر غير المنزّلة من دون واجهة Steamworks محمية بمفتاح ناشر على خادم آمن. لم يُضمّن أي مفتاح في EXE.
- لا تقوم المكتبة بالاشتراك أو التنزيل أو نسخ المودات أو تعديل تسجيل السيرفر تلقائياً.

## التحقق
- فحوص المصدر الحالية: شغّل `python Tests/verify_source.py`؛ النتيجة المتوقعة موثقة في تقرير الحزمة بعد التنفيذ.
- تم تضمين `Tests/WorkshopLibraryHarness` لاختبار اكتشاف المجلدات وبيان Steam وmeta.cpp وPBO والتسجيلات على Windows مع .NET 10.
- لم يُنفّذ `dotnet build` أو WPF/Steam runtime في بيئة إعداد الحزمة لعدم توفر .NET SDK/Windows؛ لا يُعلن نجاح البناء قبل تشغيله على Windows 11.

---

# حالة التسليم — DayZ Ultimate Manager V5 · DEV 0.6 · BUILD 18

## أحدث نسخة — إكمال المرحلة 1 في المصدر
- حافظت الحزمة على مركز القيادة الحي المقبول في BUILD 17 HOTFIX 01.
- أضيفت Time Machine وSafe Mode، Automated Investigator، Tray، Windows Shell notification balloons، وHealth Score.
- فحوص Python المصدرية: **330/330 PASS**.
- لم يُنفذ `dotnet build` أو `Scripts/Check-Source.ps1` أو الـHarness التنفيذي في بيئة الإعداد؛ يلزم .NET 10 SDK وPowerShell على Windows لتأكيد البوابات، ثم الاختبارات اليدوية في `Tests/PHASE_1_BATCHES_2_TO_4_MANUAL_TESTS_AR.md`.
- الإشعارات Shell balloons وليست Windows Action Center Toast الحديثة. مسار Profiles لا يُخمن؛ غيابه يجعل اللقطة Partial.
- لم يبدأ أي عمل خارج المرحلة 1.

---

# حالة التسليم — DayZ Ultimate Manager V5 · DEV 0.5 · BUILD 17 HOTFIX 01

## سجل تاريخي — BUILD 17 HOTFIX 01 (الأساس المعتمد للدفعة 1)
أُصلح استيراد LocalizationManager، واستخراج GUID العاري في bans، والتعامل المحافظ مع قوائم اللاعبين غير المفهومة، ومهلة keep-alive حتى حد 45 ثانية. أضيف C# executable parser harness مع fixtures.

## سجل تاريخي: Phase 1 / Batch 1 — Live Command Center
المصدر الحالي يضم جلسة RCon محلية دائمة، قائمة لاعبين/حظر، إجراءات إدارة بتأكيد واضح، كونسول محدود ومنقح، وجدولة إعادة تشغيل هادئة قابلة للإلغاء ومربوطة بعملية السيرفر الأصلية. تفاصيل الوظائف والقيود في `Docs/PHASE_1_BATCH_1_LIVE_COMMAND_CENTER_AR.md`.

## التحقق الفعلي في بيئة التحضير
- `python Tests/verify_source.py`: **270/270 PASS** (source/static). The executable parser fixture harness is run separately when .NET SDK is present.
- ملفات JSON/XML/XAML تُفحص ضمن اختبارات المصدر.
- لم يُنفذ .NET build أو PowerShell Check-Source أو WPF runtime أو DayZ/Steam/BattlEye RCon حي في بيئة التحضير.
- لا تُعد الدفعة مقبولة تشغيلياً حتى تُنجز خطوات Windows اليدوية في `Tests/PHASE_1_BATCH_1_MANUAL_TESTS_AR.md`.

---

# حالة التسليم — DayZ Ultimate Manager V5 · DEV 0.4 Reliability Fix 01 · BUILD 16

## تحديث BUILD 16 الحالي
- استعادة `settings.json`: عند فساد JSON تُحفظ نسخة الحجر الوحيدة `.corrupt` ويُجرّب تحميل `settings.json.previous`؛ وإذا تعذر عزل الملف أو قراءته تُحظر الكتابة في الجلسة حتى لا تُطمس النسخة السابقة.
- تطبيع خصائص النصوص وتسجيلات المودات التي قد تصل كـ`null` من JSON، مع منع حفظ Schema أحدث من المدعوم.
- حفظ الإعدادات وRCon والصيانة اليومية وتطبيق ملف التشكيلة عبر نسخة مرشحة؛ لا تُعتمد الذاكرة إلا بعد نجاح الحفظ.
- إدخال إعدادات رقمية مع تحقق من النطاق، واحترام مربع تفعيل RCon، ومسح PasswordBox بعد نجاح الحفظ فقط.
- تقييد BattlEye RCon إلى `127.0.0.1` لأن بروتوكوله غير مشفّر، مع توضيح ذلك في الواجهة.
- منع العثور على عملية DayZ بالاسم فقط عند غياب المسار، وتنسيق Start Both/Stop مع إلغاء مهلة الإطلاق دون قتل العملية قسرياً.
- إضافة حدود عمق وعدد وخصائص تعداد آمنة لفحوص الملفات، ومعالجة أخطاء كل مود بصورة مستقلة، وحماية `knowledge.json` من الاستبدال الصامت عند تلفه.
- استيراد V4 من ملف يختاره المستخدم مع معاينة وتأكيد، وتوحيد حل مسارات Workshop، وتقوية فحص أسماء المجلدات وملفات التشكيلات.
- مزامنة Recovery Vault مع الإعدادات الحية، وتحديث حالة السيرفر/اللعبة كل 3 ثوانٍ أثناء عرض الصفحات ذات الصلة.
- تحديث رقم BUILD والتوثيق والمانيفست إلى 16.

## التحقق والقيود
- `Tests/verify_source.py`: **206/206 PASS**، وتشمل تحليل XML/XAML واختبارات مصدر ساكنة وZIPs المرجعية.
- لم يُنفذ `dotnet build` أو `dotnet publish` أو `Scripts/Check-Source.ps1` في بيئة إعداد الحزمة الحالية لعدم توفر .NET SDK/PowerShell هنا.
- لم يتم تشغيل WPF أو DayZ/Steam/BattlEye RCon فعلياً؛ هذه اختبارات لازمة على Windows 11 قبل الاستخدام الموثوق.
- لم يتم توحيد جذور بيانات `%LOCALAPPDATA%`؛ أُجّل ذلك عمداً لتجنب نقل بيانات المستخدم أو إخفائها دون ترحيل آمن.
- شريط تمرير القائمة الجانبية بقي مخفياً وفق متطلب التصميم السابق، مع استمرار التمرير.
- مراجعة تسريب الذاكرة: تمت إضافة إزالة صريحة لمعالجات أحداث الصفحات عند التخلص منها، لكن `PropertyChangedEventManager` نفسه يستخدم weak-event semantics؛ لذلك تقرير التسريب الأصلي لم يُعتمد كحقيقة مثبتة.

# حالة التسليم — DayZ Ultimate Manager V5 · BUILD 13C

## ما هو موجود في الحزمة
- واجهة إنجليزية فقط، LTR، بخلفية Command Center، شريط عنوان مخصص، وسبعة مداخل تنقل كلاسيكية من V4 مع وصف واضح لوظيفة كل مدخل.
- Overview يعرض حالة السيرفر واللعبة ويوفر وصولاً مباشراً إلى Server Control.
- Mod Library لفحص المودات المسجلة واكتشاف مجلدات @ غير المسجلة وتحليل الاعتماديات والترتيب.
- Workshop لمقارنة المجلدات محلياً عبر SHA-256 ومحاكاة فروقات مود محدد دون تنزيل أو تطبيق.
- AI Advisor للتحليل المحلي فقط؛ السحابة لا تعمل قبل إعداد مزود ومفتاح وموافقة صريحة.
- Operations Studio يحتوي 15 أداة محلية: Digital Twin، Smart Simulator، Performance & Sessions، Configuration Studio، Automation Center، Knowledge Center، Deep Investigation، Mod Conflict Map، Smart Update Control، Health Predictor، Server Health & Readiness، Daily Maintenance، Mod Intelligence Database، One-Click Support Package، Mod Loadout Profiles.
- Recovery Vault يحتفظ بنسخة إعدادات سابقة واحدة فقط؛ لا توجد نسخ متعددة أو نسخة كاملة لسيرفر DayZ.
- Settings لمسارات السيرفر واللعبة وWorkshop وRCon والحماية.

## السحب والتصميم
- يمكن بدء سحب النافذة من شريط العنوان، رأس القائمة الجانبية، خلفية القائمة الجانبية الفارغة، أو رأس مساحة العمل.
- النقر على الأزرار وحقول النص والجداول وعناصر الإدخال لا يبدأ السحب.
- السحب من وضع Maximized يستعيد النافذة أسفل المؤشر مع مراعاة DPI ثم يستخدم حركة عنوان Windows الأصلية.
- الواجهة تستخدم بطاقات وأزرار مرتفعة، تدرجات وحواف bevel وظلالاً، ورفعاً خفيفاً عند المرور. هذا 3D بصري WPF خفيف وليس محرك 3D هندسياً.

## وظائف V4 التي لم يكتمل نقلها بعد
- تسجيل المودات الدائم (Permanent Mod Registration) مع خطوات الاعتماد والتسجيل المؤكدة.
- Launcher Synchronization.
- اكتشاف اشتراكات Steam الحية وربطها بالتسجيلات الموجودة.
- تثبيت وتحديث Workshop الفعلي عبر Steam.
- AI سحابي، تنبيهات مستمرة، ومصدر خارجي لقاعدة ذكاء المودات.

هذه الوظائف محفوظة في مصدر V4 المرجعي لكنها لم تُعلن كميزات عاملة في V5 حتى تكتمل إعادة كتابتها واختبارها في C#.

## ما تم فحصه وما لم يتم
- `Tests/verify_source.py`: 166/166 فحصاً ساكناً ناجحاً.
- ملفات XAML اجتازت تحليل XML، وأرشيفات V4 المرجعية اجتازت CRC/ZIP integrity.
- لم يُنفذ `dotnet publish` أو تشغيل WPF فعلياً في بيئة إعداد الحزمة لعدم توفر Windows/.NET SDK.
- لم يتم اختبار Steam أو DayZ أو BattlEye/RCon مع سيرفر حي.
- لا تستخدم هذا البناء على سيرفر الإنتاج قبل نجاح البناء والتشغيل واختبارات التكامل على Windows 11.

## التشغيل
- فك الضغط بالكامل.
- افتح المجلد الداخلي `DayZ Ultimate Manager V5`.
- انقر نقراً مزدوجاً على `RUN_V5.bat` لأول بناء أو بعد كل تحديث مصدر.
- بعد نجاح النشر، استخدم `OPEN_V5.bat` للتشغيل اليومي.
- يحتاج بناء المصدر إلى .NET 10 SDK على Windows. ملف EXE المنشور self-contained single-file.


BUILD 15 navigation stability update: menu selection uses stable observable items and key-based commands; page construction errors are contained in a safe error view with a local diagnostic log; the sidebar no longer captures window-drag events over buttons; hover states avoid transforms/effects on text-bearing surfaces to keep labels crisp.


BUILD 14 — NAVIGATION FIX
- Replaced immutable record replacement in the grouped navigation view with stable observable NavigationItem instances. Selection updates IsSelected in place.
- Navigation commands pass stable string keys. Page view-model creation is caught before selection/content is changed.
- WPF page-template/layout failures are logged to %LOCALAPPDATA%\DayZUltimateManagerV5\Logs and displayed in a safe fallback screen instead of silently closing the manager.
- The full sidebar no longer receives window-drag mouse events; drag is limited to designated title/header regions.
- Removed scale/skew/translation transforms and effects from text-bearing menu surfaces. Hover now changes surface colors and border only; separate shadow/bevel layers retain the 3D selected state.
- Static verification: 175/175 checks passed; XML/XAML and embedded V4 ZIP integrity passed. A Windows WPF publish/runtime test remains required.


## BUILD 15 — تنظيف الحواف وإزالة التغبيش
- إزالة مؤثرات DropShadow/Blur من واجهة WPF واستبدالها بعمق صلب وحواف واضحة.
- إزالة إطار التحديد السماوي واللمعان الجانبي والـbevel من قائمة التنقل.
- إخفاء شريط التمرير الافتراضي الأبيض في القائمة الجانبية مع استمرار التمرير بعجلة الماوس.
- رفع وضوح الخلفية وتقليل طبقة التعتيم وزيادة عتامة مساحة المحتوى لتقليل تداخل الخلفية.
- لم يتم إجراء بناء Windows فعلي في بيئة إعداد الحزمة.

## BUILD 16 HOTFIX 01 — مراجعة الاعتمادية بعد اختبار المستخدم

تمت معالجة الملاحظات التالية في المصدر:
- إزالة إخفاء خاصية `IsBusy` في `ServerControlPageViewModel` و`ModCenterPageViewModel` عبر خاصية واحدة موروثة من `FeaturePageViewModel` وخطاف `OnIsBusyChanged` لتحديث `CanExecuteChanged` في كل صفحة مشتقة.
- ترحيل قيم RCon القديمة إلى `127.0.0.1` عند تحميل الإعدادات أو نسخها/استيرادها، وجعل صفحة Settings تعرض القيمة الموجودة فعلياً، مع فرض loopback مرة أخرى داخل مسار الإيقاف كدفاع إضافي.
- تصفير حاجز حفظ الإعدادات بعد نجاح قراءة `settings.json` الحالي في `LoadAsync`.
- التعامل مع `NotSupportedException` عند كون `settings.json.previous` من مخطط أحدث: يبقى الملف كما هو، تظهر رسالة توضيحية، ويظل الحفظ محظوراً حتى لا تستبدل الإعدادات الافتراضية النسخة الوحيدة الأحدث.
- التفريق بين إلغاء المستخدم ومهلة RCon الداخلية ذات الأربع ثواني؛ المهلة أصبحت نتيجة فشل واضحة ولا تسمح بقتل العملية.

الاختبارات/التحقق:
- `python Tests\verify_source.py`: **218/218 PASS**.
- أضيف Harness مستقل `Tests\ConfigurationServiceAtomicHarness` لاختبار فشل قراءة I/O ثم نجاح إعادة التحميل، وكذلك الحفاظ على ملف `.previous` ذي SchemaVersion أحدث. لم يتم تشغيل الـHarness في بيئة التحضير.
- تمت إضافة سيناريوهات الاختبار اليدوي في `Tests\HOTFIX_01_MANUAL_TESTS_AR.md`.
- لم يتم تشغيل `dotnet build` أو `Scripts\Check-Source.ps1` هنا؛ لا يتوفر `dotnet` أو PowerShell في بيئة التحضير. لذلك لا نعلن شرط 0 Warning / 0 Error ناجحاً بعد، ويجب تأكيده على Windows.
- لا يوجد اختبار WPF أو DayZ/Steam/BattlEye RCon فعلي ضمن هذه الدفعة.

الحالة: **تحديث مصدر تجريبي؛ لا تبدأ المميزات التالية قبل تشغيل اختبارات Windows الموضحة في ملف الاختبارات.**



## BUILD 17 HOTFIX 01 — parser/build correction
- Added the missing Localization namespace import in Server Control.
- Fixed bare 32-hex GUID parsing for BattlEye ban rows, keeping complete duration/reason details.
- Player-list empty detection now requires explicit empty evidence; unknown non-empty rows retain the last known list and show raw response diagnostics.
- Keep-alive no-ACK behavior now uses the 45-second valid-packet silence limit instead of disconnecting immediately at the four-second probe timeout.
- Added `Tests/BattlEyeRconParserHarness` with executable player and ban fixtures; invoked automatically when .NET SDK is available.
