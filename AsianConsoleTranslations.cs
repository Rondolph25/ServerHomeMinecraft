using System;
using System.Collections.Generic;

namespace ProjetInfo
{
    internal static class AsianConsoleTranslations
    {
        private static readonly string[] Codes = { "ar", "hi", "ja", "zh" };
        private static readonly Dictionary<string, string[]> Entries = new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            ["Disconnect from the SSH session and return to the connection screen? The Minecraft server will keep running."] = new[] { "هل تريد قطع جلسة SSH والعودة إلى شاشة الاتصال؟ سيستمر خادم Minecraft في العمل.", "SSH सत्र डिस्कनेक्ट करके कनेक्शन स्क्रीन पर लौटें? Minecraft सर्वर चलता रहेगा।", "SSH セッションを切断して接続画面に戻りますか？Minecraft サーバーは稼働し続けます。", "断开 SSH 会话并返回连接界面？Minecraft 服务器将继续运行。" },
            ["Disconnect SSH"] = new[] { "قطع اتصال SSH", "SSH डिस्कनेक्ट करें", "SSH を切断", "断开 SSH" },
            ["SSH disconnect"] = new[] { "قطع اتصال SSH", "SSH डिस्कनेक्शन", "SSH 切断", "SSH 断开连接" },
            ["The SSH session could not be closed. The connection screen remains unavailable until the session is disconnected."] = new[] { "تعذر إغلاق جلسة SSH. تبقى شاشة الاتصال غير متاحة حتى قطع الجلسة.", "SSH सत्र बंद नहीं किया जा सका। सत्र डिस्कनेक्ट होने तक कनेक्शन स्क्रीन उपलब्ध नहीं होगी।", "SSH セッションを閉じられませんでした。セッションが切断されるまで接続画面は利用できません。", "无法关闭 SSH 会话。会话断开前，连接界面仍不可用。" },
            ["The remote directory does not exist."] = new[] { "المجلد البعيد غير موجود.", "दूरस्थ डायरेक्टरी मौजूद नहीं है।", "リモートディレクトリが存在しません。", "远程目录不存在。" },
            ["Error: "] = new[] { "خطأ: ", "त्रुटि: ", "エラー: ", "错误： " },
            ["Transfer failed: "] = new[] { "فشل النقل: ", "स्थानांतरण विफल: ", "転送に失敗しました: ", "传输失败： " },
            ["SFTP Error"] = new[] { "خطأ SFTP", "SFTP त्रुटि", "SFTP エラー", "SFTP 错误" },
            ["Ubuntu update"] = new[] { "تحديث Ubuntu", "Ubuntu अपडेट", "Ubuntu の更新", "Ubuntu 更新" },
            ["Checking persistent session..."] = new[] { "جارٍ التحقق من الجلسة المستمرة...", "स्थायी सत्र की जाँच हो रही है...", "永続セッションを確認中...", "正在检查持久会话..." },
            ["Server console - "] = new[] { "وحدة تحكم الخادم - ", "सर्वर कंसोल - ", "サーバーコンソール - ", "服务器控制台 - " },
            ["The persistent session ended or changed. Checking server status..."] = new[] { "انتهت الجلسة المستمرة أو تغيرت. جارٍ التحقق من حالة الخادم...", "स्थायी सत्र समाप्त हुआ या बदल गया। सर्वर की स्थिति जाँची जा रही है...", "永続セッションが終了または変更されました。サーバー状態を確認中...", "持久会话已结束或发生变化。正在检查服务器状态..." },
            ["Persistent session connected. Type a Minecraft command below and press Enter."] = new[] { "الجلسة المستمرة متصلة. أدخل أمراً لـ Minecraft أدناه واضغط Enter.", "स्थायी सत्र जुड़ा है। नीचे Minecraft कमांड लिखें और Enter दबाएँ।", "永続セッションに接続しました。下に Minecraft コマンドを入力し、Enter を押してください。", "持久会话已连接。在下方输入 Minecraft 命令并按 Enter。" },
            ["External server: commands require RCON configured for this server. Responses only; live console output is unavailable."] = new[] { "خادم خارجي: تتطلب الأوامر إعداد RCON لهذا الخادم. تظهر الردود فقط؛ خرج وحدة التحكم المباشر غير متاح.", "बाहरी सर्वर: कमांड के लिए इस सर्वर पर RCON कॉन्फ़िगर होना आवश्यक है। केवल उत्तर दिखेंगे; लाइव कंसोल आउटपुट उपलब्ध नहीं है।", "外部サーバー: コマンドにはこのサーバーの RCON 設定が必要です。応答のみ表示され、コンソールのライブ出力は利用できません。", "外部服务器：命令需要为此服务器配置 RCON。仅显示响应；无法显示实时控制台输出。" },
            ["tmux is required. Accept the installation prompt or click Start to try again."] = new[] { "يلزم tmux. اقبل طلب التثبيت أو اضغط بدء للمحاولة مجدداً.", "tmux आवश्यक है। इंस्टॉलेशन स्वीकार करें या फिर प्रयास करने के लिए शुरू दबाएँ।", "tmux が必要です。インストールを承認するか、開始を押して再試行してください。", "需要 tmux。请接受安装提示，或点击启动重试。" },
            ["Server stopped. Use Start to create a persistent session."] = new[] { "الخادم متوقف. اضغط بدء لإنشاء جلسة مستمرة.", "सर्वर बंद है। स्थायी सत्र बनाने के लिए शुरू दबाएँ।", "サーバーは停止中です。開始を押して永続セッションを作成してください。", "服务器已停止。请点击启动以创建持久会话。" },
            ["Console unavailable: "] = new[] { "وحدة التحكم غير متاحة: ", "कंसोल उपलब्ध नहीं है: ", "コンソールを利用できません: ", "控制台不可用： " },
            ["Enter one Minecraft console command without a leading slash or control characters."] = new[] { "أدخل أمر وحدة تحكم Minecraft واحداً دون شرطة مائلة في البداية أو محارف تحكم.", "बिना शुरुआती स्लैश या नियंत्रण वर्णों के एक Minecraft कंसोल कमांड दर्ज करें।", "先頭のスラッシュや制御文字を含まない Minecraft コンソールコマンドを一つ入力してください。", "请输入一条 Minecraft 控制台命令，不要以斜杠开头或包含控制字符。" },
            ["RCON is not enabled or has no password in this server's properties. Configure RCON in Advanced options, then restart Minecraft to apply it. Alternatively, stop the old server in its original console and start it here for a persistent console."] = new[] { "RCON غير مفعّل أو ليس له كلمة مرور في خصائص هذا الخادم. اضبط RCON في الخيارات المتقدمة ثم أعد تشغيل Minecraft لتطبيق الإعداد. أو أوقف الخادم القديم من وحدة التحكم الأصلية وشغّله هنا للحصول على وحدة تحكم مستمرة.", "इस सर्वर की सेटिंग में RCON सक्षम नहीं है या उसका पासवर्ड नहीं है। उन्नत विकल्पों में RCON कॉन्फ़िगर करें और लागू करने के लिए Minecraft पुनः आरंभ करें। या पुराने सर्वर को उसके मूल कंसोल से रोकें और स्थायी कंसोल के लिए यहाँ शुरू करें।", "このサーバーの設定で RCON が無効か、パスワードが設定されていません。詳細オプションで RCON を設定し、Minecraft を再起動して適用してください。または、古いサーバーを元のコンソールで停止し、ここから起動すると永続コンソールを利用できます。", "此服务器的属性中未启用 RCON 或未设置密码。请在高级选项中配置 RCON，然后重启 Minecraft 以应用设置。或者通过原控制台停止旧服务器，再从这里启动以使用持久控制台。" },
            ["RCON unavailable"] = new[] { "RCON غير متاح", "RCON उपलब्ध नहीं है", "RCON を利用できません", "RCON 不可用" },
            ["The server state changed. No command was sent. Check the console and try again."] = new[] { "تغيرت حالة الخادم. لم يُرسل أي أمر. تحقق من وحدة التحكم وحاول مجدداً.", "सर्वर की स्थिति बदल गई। कोई कमांड नहीं भेजी गई। कंसोल जाँचें और फिर प्रयास करें।", "サーバーの状態が変わりました。コマンドは送信されていません。コンソールを確認して再試行してください。", "服务器状态已改变。未发送命令。请检查控制台后重试。" },
            ["(No response; check the server log.)"] = new[] { "(لا يوجد رد؛ تحقق من سجل الخادم.)", "(कोई उत्तर नहीं; सर्वर लॉग देखें।)", "（応答がありません。サーバーログを確認してください。）", "（无响应；请检查服务器日志。）" },
            ["Command sent. Check the console for its result."] = new[] { "أُرسل الأمر. تحقق من النتيجة في وحدة التحكم.", "कमांड भेज दी गई। परिणाम के लिए कंसोल देखें।", "コマンドを送信しました。結果はコンソールで確認してください。", "命令已发送。请在控制台查看结果。" },
            ["tmux is not installed. Click Start on the server page to install it."] = new[] { "tmux غير مثبت. اضغط بدء في صفحة الخادم لتثبيته.", "tmux इंस्टॉल नहीं है। इसे इंस्टॉल करने के लिए सर्वर पृष्ठ पर शुरू दबाएँ।", "tmux がインストールされていません。サーバーページの開始を押してインストールしてください。", "未安装 tmux。请在服务器页面点击启动进行安装。" },
            ["There is no managed session. Stop any older server through its original console, then start it from ServerHome."] = new[] { "لا توجد جلسة مُدارة. أوقف أي خادم قديم من وحدة التحكم الأصلية ثم شغّله من ServerHome.", "कोई प्रबंधित सत्र नहीं है। पुराने सर्वर को उसके मूल कंसोल से रोकें, फिर ServerHome से शुरू करें।", "管理対象のセッションがありません。以前のサーバーを元のコンソールから停止し、ServerHome から起動してください。", "没有受管理的会话。请通过原控制台停止旧服务器，然后从 ServerHome 启动。" },
            ["The server is not ready to receive commands. Check its status before trying again."] = new[] { "الخادم غير جاهز لاستقبال الأوامر. تحقق من حالته قبل إعادة المحاولة.", "सर्वर कमांड प्राप्त करने के लिए तैयार नहीं है। दोबारा प्रयास करने से पहले उसकी स्थिति जाँचें।", "サーバーはコマンドを受け付ける準備ができていません。状態を確認してから再試行してください。", "服务器尚未准备好接收命令。请检查状态后重试。" },
            ["Command could not be confirmed: "] = new[] { "تعذر تأكيد الأمر: ", "कमांड की पुष्टि नहीं हो सकी: ", "コマンドを確認できませんでした: ", "无法确认命令： " },
            ["\nCheck the server console before retrying."] = new[] { "\nتحقق من وحدة تحكم الخادم قبل إعادة المحاولة.", "\nदोबारा प्रयास करने से पहले सर्वर कंसोल जाँचें।", "\n再試行する前にサーバーコンソールを確認してください。", "\n重试前请检查服务器控制台。" }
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
