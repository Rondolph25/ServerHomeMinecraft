using System;
using System.Collections.Generic;

namespace ProjetInfo
{
    internal static class AsianScheduleTranslations
    {
        private static readonly string[] Codes = { "ar", "hi", "ja", "zh" };
        private static readonly Dictionary<string, string[]> Entries = new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            ["Enable automatic restart"] = new[] { "تفعيل إعادة التشغيل التلقائي", "स्वचालित पुनः आरंभ सक्षम करें", "自動再起動を有効にする", "启用自动重启" },
            ["Save schedule"] = new[] { "حفظ الجدول", "शेड्यूल सहेजें", "スケジュールを保存", "保存计划" },
            ["Automatic restart for this Ubuntu server"] = new[] { "إعادة التشغيل التلقائي لخادم Ubuntu هذا", "इस Ubuntu सर्वर का स्वचालित पुनः आरंभ", "この Ubuntu サーバーの自動再起動", "此 Ubuntu 服务器的自动重启" },
            ["Restart every"] = new[] { "إعادة التشغيل كل", "पुनः आरंभ अंतराल", "再起動間隔", "重启间隔" },
            ["Minutes"] = new[] { "دقائق", "मिनट", "分", "分钟" },
            ["Hours"] = new[] { "ساعات", "घंटे", "時間", "小时" },
            ["Days"] = new[] { "أيام", "दिन", "日", "天" },
            ["The interval starts when you save. Runs on Ubuntu even when ServerHome is closed. Only a running ServerHome-managed session is restarted; stopped or external servers are skipped. The server is never force-stopped."] = new[] { "تبدأ الفترة عند الحفظ. يعمل الجدول على Ubuntu حتى عند إغلاق ServerHome. تُعاد فقط الجلسة النشطة التي يديرها ServerHome؛ وتُتخطى الخوادم المتوقفة أو الخارجية. لا يُوقف الخادم قسراً أبداً.", "अंतराल सहेजते ही शुरू होता है। ServerHome बंद होने पर भी यह Ubuntu पर चलता है। केवल चल रहे ServerHome-प्रबंधित सत्र को पुनः आरंभ किया जाता है; बंद या बाहरी सर्वर छोड़ दिए जाते हैं। सर्वर को कभी बलपूर्वक बंद नहीं किया जाता।", "保存時に間隔の計測が始まります。ServerHome を閉じても Ubuntu 上で動作します。実行中の ServerHome 管理セッションのみ再起動し、停止中または外部のサーバーは対象外です。サーバーを強制停止することはありません。", "保存时开始计算间隔。即使关闭 ServerHome，计划仍在 Ubuntu 上运行。仅重启正在运行且由 ServerHome 管理的会话；已停止或外部服务器会被跳过。绝不会强制停止服务器。" },
            ["Loading schedule..."] = new[] { "جارٍ تحميل الجدول...", "शेड्यूल लोड हो रहा है...", "スケジュールを読み込み中...", "正在加载计划..." },
            ["Schedule unavailable. Close and reopen this window after fixing the error."] = new[] { "الجدول غير متاح. أصلح الخطأ ثم أغلق هذه النافذة وافتحها مجدداً.", "शेड्यूल उपलब्ध नहीं है। त्रुटि ठीक करने के बाद यह विंडो बंद करके फिर खोलें।", "スケジュールを利用できません。エラーを修正してからこの画面を開き直してください。", "计划不可用。请修复错误后关闭并重新打开此窗口。" },
            ["Could not read the schedule: "] = new[] { "تعذرت قراءة الجدول: ", "शेड्यूल पढ़ा नहीं जा सका: ", "スケジュールを読み取れませんでした: ", "无法读取计划： " },
            ["Choose an interval between 1 minute and 365 days."] = new[] { "اختر فترة بين دقيقة واحدة و365 يوماً.", "1 मिनट से 365 दिन के बीच अंतराल चुनें।", "1 分から 365 日の間隔を選択してください。", "请选择 1 分钟到 365 天之间的间隔。" },
            ["Saved schedule could not be verified."] = new[] { "تعذر التحقق من الجدول المحفوظ.", "सहेजे गए शेड्यूल की पुष्टि नहीं हो सकी।", "保存したスケジュールを検証できませんでした。", "无法验证已保存的计划。" },
            ["Automatic restart enabled."] = new[] { "فُعّلت إعادة التشغيل التلقائي.", "स्वचालित पुनः आरंभ सक्षम है।", "自動再起動を有効にしました。", "已启用自动重启。" },
            ["Automatic restart disabled."] = new[] { "عُطّلت إعادة التشغيل التلقائي.", "स्वचालित पुनः आरंभ अक्षम है।", "自動再起動を無効にしました。", "已禁用自动重启。" },
            ["Schedule could not be confirmed; reopen this window to check its current state."] = new[] { "تعذر تأكيد الجدول؛ أعد فتح هذه النافذة للتحقق من حالته الحالية.", "शेड्यूल की पुष्टि नहीं हो सकी; वर्तमान स्थिति जाँचने के लिए यह विंडो फिर खोलें।", "スケジュールを確認できませんでした。現在の状態を確認するには画面を開き直してください。", "无法确认计划；请重新打开此窗口以检查当前状态。" },
            ["Could not save the schedule: "] = new[] { "تعذر حفظ الجدول: ", "शेड्यूल सहेजा नहीं जा सका: ", "スケジュールを保存できませんでした: ", "无法保存计划： " },
            ["The scheduler script is missing from the application."] = new[] { "نص الجدولة البرمجي غير موجود في التطبيق.", "एप्लिकेशन में शेड्यूलर स्क्रिप्ट मौजूद नहीं है।", "アプリケーションにスケジューラーのスクリプトがありません。", "应用程序中缺少计划任务脚本。" },
            ["Unexpected scheduler template parameter."] = new[] { "معامل غير متوقع في قالب الجدولة.", "शेड्यूलर टेम्पलेट में अप्रत्याशित पैरामीटर।", "スケジューラーテンプレートに予期しないパラメーターがあります。", "计划任务模板包含意外参数。" },
            ["Remote scheduler failed (exit "] = new[] { "فشل مجدول المهام البعيد (رمز الخروج ", "दूरस्थ शेड्यूलर विफल (निकास कोड ", "リモートスケジューラーが失敗しました (終了コード ", "远程计划任务失败 (退出代码 " },
            ["Invalid schedule response."] = new[] { "استجابة الجدول غير صالحة.", "शेड्यूल का उत्तर अमान्य है।", "スケジュールの応答が無効です。", "计划响应无效。" },
            ["The saved schedule is invalid."] = new[] { "الجدول المحفوظ غير صالح.", "सहेजा गया शेड्यूल अमान्य है।", "保存されたスケジュールが無効です。", "保存的计划无效。" },
            ["The cron entry and saved schedule do not agree; no automatic change was made."] = new[] { "إدخال cron والجدول المحفوظ غير متطابقين؛ لم يُجرَ أي تغيير تلقائي.", "cron प्रविष्टि और सहेजा शेड्यूल मेल नहीं खाते; कोई स्वचालित बदलाव नहीं किया गया।", "cron のエントリと保存されたスケジュールが一致しません。自動変更は行われていません。", "cron 条目与保存的计划不一致；未进行自动更改。" },
            ["Invalid cron service status."] = new[] { "حالة خدمة cron غير صالحة.", "cron सेवा की स्थिति अमान्य है।", "cron サービスの状態が無効です。", "cron 服务状态无效。" },
            ["Enabled: every "] = new[] { "مفعّل: كل ", "सक्षम: हर ", "有効: 間隔 ", "已启用：每隔 " },
            [" min. Next check after "] = new[] { " دقيقة. التحقق التالي بعد ", " मिनट। अगली जाँच इसके बाद: ", " 分。次回の確認は次の日時以降: ", " 分钟。下次检查时间不早于 " },
            [" (this PC's time zone)."] = new[] { " (المنطقة الزمنية لهذا الحاسوب).", " (इस पीसी का समय क्षेत्र)।", " （この PC のタイムゾーン）。", " （此电脑的时区）。" },
            ["\nWarning: Ubuntu cron service is not active."] = new[] { "\nتحذير: خدمة cron في Ubuntu غير نشطة.", "\nचेतावनी: Ubuntu cron सेवा सक्रिय नहीं है।", "\n警告: Ubuntu の cron サービスは稼働していません。", "\n警告：Ubuntu cron 服务未运行。" },
            ["\nRecent activity:\n"] = new[] { "\nالنشاط الأخير:\n", "\nहाल की गतिविधि:\n", "\n最近のアクティビティ:\n", "\n最近的活动：\n" }
        };

        internal static bool TryGet(string code, string english, out string translated)
        {
            int index = Array.IndexOf(Codes, code);
            if (index >= 0 && Entries.TryGetValue(english, out string[] values))
            {
                if (values.Length != Codes.Length || string.IsNullOrEmpty(values[index]))
                    throw new InvalidOperationException("Invalid translation entry: " + english);
                translated = values[index];
                return true;
            }
            translated = null;
            return false;
        }
    }
}
