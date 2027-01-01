using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace ProjetInfo
{
    internal static class AppLanguage
    {
        internal sealed class Language
        {
            internal string Code { get; }
            private readonly string label;
            internal Language(string code, string label) { Code = code; this.label = label; }
            public override string ToString() { return label; }
        }

        internal static readonly Language[] Languages =
        {
            new Language("en", "English"), new Language("fr", "Fran\u00e7ais"),
            new Language("de", "Deutsch (partial)"), new Language("es", "Espa\u00f1ol (partial)"),
            new Language("it", "Italiano (partial)"), new Language("pt", "Portugu\u00eas (partial)"),
            new Language("ar", "\u0627\u0644\u0639\u0631\u0628\u064a\u0629 (partial)"), new Language("hi", "\u0939\u093f\u0928\u094d\u0926\u0940 (partial)"),
            new Language("ja", "\u65e5\u672c\u8a9e (partial)"), new Language("zh", "\u4e2d\u6587\uff08\u7b80\u4f53\uff09 (partial)"),
            new Language("nl", "Nederlands (partial)"), new Language("pl", "Polski (partial)"),
            new Language("ru", "\u0420\u0443\u0441\u0441\u043a\u0438\u0439 (partial)"), new Language("uk", "\u0423\u043a\u0440\u0430\u0457\u043d\u0441\u044c\u043a\u0430 (partial)"),
            new Language("tr", "T\u00fcrk\u00e7e (partial)"), new Language("ko", "\ud55c\uad6d\uc5b4 (partial)"),
            new Language("el", "\u0395\u03bb\u03bb\u03b7\u03bd\u03b9\u03ba\u03ac (partial)"), new Language("cs", "\u010ce\u0161tina (partial)"),
            new Language("sv", "Svenska (partial)"), new Language("ro", "Rom\u00e2n\u0103 (partial)"),
            new Language("da", "Dansk (partial)"), new Language("no", "Norsk bokm\u00e5l (partial)"),
            new Language("fi", "Suomi (partial)"), new Language("hu", "Magyar (partial)"),
            new Language("sk", "Sloven\u010dina (partial)"), new Language("bg", "\u0411\u044a\u043b\u0433\u0430\u0440\u0441\u043a\u0438 (partial)"),
            new Language("hr", "Hrvatski (partial)"), new Language("sl", "Sloven\u0161\u010dina (partial)")
        };
        private static readonly string[] ConnectionTexts =
        {
            "Language", "Connect to your Minecraft server", "Continue", "Server address", "Username", "Password",
            "Connect", "Enable SSH key", "Remove authorized SSH keys", "Update Ubuntu", "Server Connection", "Password verification failed"
        };
        private static readonly Dictionary<string, string[]> Translations = new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            ["de"] = new[] { "Sprache", "Mit deinem Minecraft-Server verbinden", "Weiter", "Serveradresse", "Benutzername", "Passwort", "Verbinden", "SSH-Schl\u00fcssel aktivieren", "Autorisierte SSH-Schl\u00fcssel entfernen", "Ubuntu aktualisieren", "Serververbindung", "Passwort\u00fcberpr\u00fcfung fehlgeschlagen" },
            ["es"] = new[] { "Idioma", "Con\u00e9ctate a tu servidor de Minecraft", "Continuar", "Direcci\u00f3n del servidor", "Usuario", "Contrase\u00f1a", "Conectar", "Activar clave SSH", "Eliminar claves SSH autorizadas", "Actualizar Ubuntu", "Conexi\u00f3n al servidor", "Fall\u00f3 la verificaci\u00f3n de la contrase\u00f1a" },
            ["it"] = new[] { "Lingua", "Connettiti al tuo server Minecraft", "Continua", "Indirizzo del server", "Nome utente", "Password", "Connetti", "Attiva chiave SSH", "Rimuovi chiavi SSH autorizzate", "Aggiorna Ubuntu", "Connessione al server", "Verifica della password non riuscita" },
            ["pt"] = new[] { "Idioma", "Conecte-se ao seu servidor Minecraft", "Continuar", "Endere\u00e7o do servidor", "Nome de utilizador", "Palavra-passe", "Conectar", "Ativar chave SSH", "Remover chaves SSH autorizadas", "Atualizar Ubuntu", "Liga\u00e7\u00e3o ao servidor", "Falha na verifica\u00e7\u00e3o da palavra-passe" },
            ["ar"] = new[] { "\u0627\u0644\u0644\u063a\u0629", "\u0627\u0644\u0627\u062a\u0635\u0627\u0644 \u0628\u062e\u0627\u062f\u0645 Minecraft \u0627\u0644\u062e\u0627\u0635 \u0628\u0643", "\u0645\u062a\u0627\u0628\u0639\u0629", "\u0639\u0646\u0648\u0627\u0646 \u0627\u0644\u062e\u0627\u062f\u0645", "\u0627\u0633\u0645 \u0627\u0644\u0645\u0633\u062a\u062e\u062f\u0645", "\u0643\u0644\u0645\u0629 \u0627\u0644\u0645\u0631\u0648\u0631", "\u0627\u062a\u0635\u0627\u0644", "\u062a\u0641\u0639\u064a\u0644 \u0645\u0641\u062a\u0627\u062d SSH", "\u0625\u0632\u0627\u0644\u0629 \u0645\u0641\u0627\u062a\u064a\u062d SSH \u0627\u0644\u0645\u0635\u0631\u062d \u0628\u0647\u0627", "\u062a\u062d\u062f\u064a\u062b Ubuntu", "\u0627\u0644\u0627\u062a\u0635\u0627\u0644 \u0628\u0627\u0644\u062e\u0627\u062f\u0645", "\u0641\u0634\u0644 \u0627\u0644\u062a\u062d\u0642\u0642 \u0645\u0646 \u0643\u0644\u0645\u0629 \u0627\u0644\u0645\u0631\u0648\u0631" },
            ["hi"] = new[] { "\u092d\u093e\u0937\u093e", "\u0905\u092a\u0928\u0947 Minecraft \u0938\u0930\u094d\u0935\u0930 \u0938\u0947 \u091c\u0941\u0921\u093c\u0947\u0902", "\u091c\u093e\u0930\u0940 \u0930\u0916\u0947\u0902", "\u0938\u0930\u094d\u0935\u0930 \u0915\u093e \u092a\u0924\u093e", "\u0909\u092a\u092f\u094b\u0917\u0915\u0930\u094d\u0924\u093e \u0928\u093e\u092e", "\u092a\u093e\u0938\u0935\u0930\u094d\u0921", "\u0915\u0928\u0947\u0915\u094d\u091f \u0915\u0930\u0947\u0902", "SSH \u0915\u0941\u0902\u091c\u0940 \u0938\u0915\u094d\u0930\u093f\u092f \u0915\u0930\u0947\u0902", "\u0905\u0927\u093f\u0915\u0943\u0924 SSH \u0915\u0941\u0902\u091c\u093f\u092f\u093e\u0901 \u0939\u091f\u093e\u090f\u0901", "Ubuntu \u0905\u092a\u0921\u0947\u091f \u0915\u0930\u0947\u0902", "\u0938\u0930\u094d\u0935\u0930 \u0915\u0928\u0947\u0915\u094d\u0936\u0928", "\u092a\u093e\u0938\u0935\u0930\u094d\u0921 \u0938\u0924\u094d\u092f\u093e\u092a\u0928 \u0935\u093f\u092b\u0932" },
            ["ja"] = new[] { "\u8a00\u8a9e", "Minecraft\u30b5\u30fc\u30d0\u30fc\u306b\u63a5\u7d9a", "\u7d9a\u884c", "\u30b5\u30fc\u30d0\u30fc\u30a2\u30c9\u30ec\u30b9", "\u30e6\u30fc\u30b6\u30fc\u540d", "\u30d1\u30b9\u30ef\u30fc\u30c9", "\u63a5\u7d9a", "SSH\u30ad\u30fc\u3092\u6709\u52b9\u5316", "\u8a8d\u8a3c\u6e08\u307fSSH\u30ad\u30fc\u3092\u524a\u9664", "Ubuntu\u3092\u66f4\u65b0", "\u30b5\u30fc\u30d0\u30fc\u63a5\u7d9a", "\u30d1\u30b9\u30ef\u30fc\u30c9\u306e\u78ba\u8a8d\u306b\u5931\u6557\u3057\u307e\u3057\u305f" },
            ["zh"] = new[] { "\u8bed\u8a00", "\u8fde\u63a5\u5230\u60a8\u7684 Minecraft \u670d\u52a1\u5668", "\u7ee7\u7eed", "\u670d\u52a1\u5668\u5730\u5740", "\u7528\u6237\u540d", "\u5bc6\u7801", "\u8fde\u63a5", "\u542f\u7528 SSH \u5bc6\u94a5", "\u5220\u9664\u5df2\u6388\u6743\u7684 SSH \u5bc6\u94a5", "\u66f4\u65b0 Ubuntu", "\u670d\u52a1\u5668\u8fde\u63a5", "\u5bc6\u7801\u9a8c\u8bc1\u5931\u8d25" }
        };
        private static readonly string SettingsPath = Path.Combine(AppDataPaths.Settings, "language.txt");
        internal static string CurrentCode { get; private set; } = "en";
        internal static bool IsFrench => CurrentCode == "fr";

        internal static void Load()
        {
            string value;
            try
            {
                value = File.ReadAllText(SettingsPath, Encoding.UTF8).Trim();
            }
            catch (FileNotFoundException)
            {
                CurrentCode = "en";
                return;
            }
            catch (DirectoryNotFoundException)
            {
                CurrentCode = "en";
                return;
            }
            if (Array.FindIndex(Languages, language => language.Code == value) < 0)
                throw new InvalidDataException("Unsupported language setting: " + value);
            CurrentCode = value;
        }

        internal static string Text(string english, string french)
        {
            string text = TextCore(english, french);
            return HostMode.IsLocal ? LocalWording(text) : text;
        }

        // En hébergement local, les textes qui parlent d'Ubuntu ou de cron décrivent Windows et la planification intégrée à ServerHome.
        private static string LocalWording(string text)
        {
            if (string.IsNullOrEmpty(text) || (text.IndexOf("Ubuntu", StringComparison.Ordinal) < 0 && text.IndexOf("tunnel", StringComparison.OrdinalIgnoreCase) < 0 && text.IndexOf("cron", StringComparison.Ordinal) < 0)) return text;
            string[][] phrases =
            {
                new[] { "runs on Ubuntu even when ServerHome is closed", "runs on this PC while ServerHome is open" },
                new[] { "Runs on Ubuntu even when ServerHome is closed", "Runs on this PC while ServerHome is open" },
                new[] { "fonctionne sur Ubuntu même lorsque ServerHome est fermé", "fonctionne sur ce PC tant que ServerHome est ouvert" },
                new[] { "Fonctionne sur Ubuntu même lorsque ServerHome est fermé", "Fonctionne sur ce PC tant que ServerHome est ouvert" },
                new[] { "Commands are sent through an SSH tunnel to RCON", "Commands are sent directly to RCON" },
                new[] { "Les commandes passent par un tunnel SSH vers RCON", "Les commandes passent directement vers RCON" },
                new[] { "Ubuntu cron service", "ServerHome scheduler" },
                new[] { "service cron Ubuntu", "planificateur de ServerHome" },
                new[] { "sur Ubuntu", "sur ce PC" },
                new[] { "on Ubuntu", "on this PC" },
                new[] { "Ubuntu", "Windows" }
            };
            foreach (string[] phrase in phrases) text = text.Replace(phrase[0], phrase[1]);
            return text;
        }

        private static string TextCore(string english, string french)
        {
            if (IsFrench) return french;
            if (CurrentCode == "es" && SpanishTranslations.Internal.TryGetValue(english, out string spanish)) return spanish;
            if (CurrentCode == "de" && GermanTranslations.Entries.TryGetValue(english, out string german)) return german;
            if (Translations.TryGetValue(CurrentCode, out string[] values))
            {
                int index = Array.IndexOf(ConnectionTexts, english);
                if (index >= 0) return values[index];
            }
            if (CommonTranslations.TryGet(CurrentCode, english, out string translated)) return translated;
            if (AdditionalTranslations.TryGet(CurrentCode, english, out translated)) return translated;
            if (EuropeanTranslations.TryGet(CurrentCode, english, out translated)) return translated;
            if (RomanceTranslations.TryGet(CurrentCode, english, out translated)) return translated;
            if (AsianPlayerTranslations.TryGet(CurrentCode, english, out translated)) return translated;
            if (AsianConsoleTranslations.TryGet(CurrentCode, english, out translated)) return translated;
            if (AsianScheduleTranslations.TryGet(CurrentCode, english, out translated)) return translated;
            return english;
        }

        // Traduit l'affichage sans modifier les valeurs écrites dans server.properties.
        internal static void FormatDifficulty(object sender, System.Windows.Forms.ListControlConvertEventArgs e)
        {
            switch (e.ListItem as string)
            {
                case "peaceful": e.Value = Text("peaceful", "paisible"); break;
                case "easy": e.Value = Text("easy", "facile"); break;
                case "normal": e.Value = Text("normal", "normal"); break;
                case "hard": e.Value = Text("hard", "difficile"); break;
            }
        }

        internal static void SetLanguage(string code)
        {
            if (Array.FindIndex(Languages, language => language.Code == code) < 0)
                throw new ArgumentException("Unsupported language.", nameof(code));
            Directory.CreateDirectory(AppDataPaths.Settings);
            string temporary = SettingsPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                // Remplace la préférence seulement après l'écriture complète du fichier temporaire.
                File.WriteAllText(temporary, code, new UTF8Encoding(false));
                if (File.Exists(SettingsPath))
                    File.Replace(temporary, SettingsPath, null);
                else
                    File.Move(temporary, SettingsPath);
                CurrentCode = code;
            }
            finally
            {
                if (File.Exists(temporary))
                    File.Delete(temporary);
            }
        }
    }
}
