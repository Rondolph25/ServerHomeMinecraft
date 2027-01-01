using System;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Forms;

namespace ProjetInfo
{
    internal static class AdminStorage
    {
        internal const decimal DefaultLimitGiB = 10m;

        internal static string ServerKey(string directory)
        {
            string identity = "ubuntu|" + Form_connection.IP + "|" + Form_connection.Nom_serveur + "|" + directory;
            using (var hash = SHA256.Create())
                return BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(identity))).Replace("-", "").ToLowerInvariant();
        }

        internal static string LimitPath(string directory)
        {
            return Path.Combine(AppDataPaths.Settings, "player-history-" + ServerKey(directory) + ".limit");
        }

        internal static decimal ReadLimit(string directory)
        {
            string path = LimitPath(directory);
            if (!File.Exists(path)) return DefaultLimitGiB;
            string value = File.ReadAllText(path, Encoding.UTF8).Trim();
            if (!decimal.TryParse(value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out decimal limit) || limit < 0.1m || limit > 1000m)
                throw new InvalidDataException(AppLanguage.Text("Invalid player history storage limit.", "Limite de stockage de l’historique des joueurs invalide."));
            return limit;
        }

        internal static void SaveLimit(string directory, decimal limit)
        {
            if (limit < 0.1m || limit > 1000m) throw new ArgumentOutOfRangeException(nameof(limit));
            Directory.CreateDirectory(AppDataPaths.Settings);
            string path = LimitPath(directory);
            string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temporary, limit.ToString(CultureInfo.InvariantCulture), new UTF8Encoding(false));
                if (File.Exists(path)) File.Replace(temporary, path, null);
                else File.Move(temporary, path);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }
    }

    internal sealed class AdminStorageDialog : Form
    {
        internal AdminStorageDialog(string directory)
        {
            Text = AppLanguage.Text("History storage", "Stockage de l’historique");
            ClientSize = new System.Drawing.Size(490, 250);
            var label = new Label { Left = 18, Top = 18, Width = 450, Height = 50, Text = AppLanguage.Text("Maximum local player history per server (GiB):", "Limite de l’historique local des joueurs par serveur (Gio) :") };
            var limit = new NumericUpDown { Left = 18, Top = 70, Width = 130, Minimum = 0.1m, Maximum = 1000m, DecimalPlaces = 1, Increment = 0.5m, Value = AdminStorage.ReadLimit(directory) };
            var note = new Label { Left = 18, Top = 105, Width = 450, Height = 90, Text = AppLanguage.Text("Applied during the next collection while the server is running. Only ServerHome player history on this PC is cleaned; server logs are never deleted. Automatic collection requires the server page to remain open.", "Appliquée à la prochaine collecte lorsque le serveur fonctionne. Seul l’historique joueurs de ServerHome sur ce PC est nettoyé ; les journaux du serveur ne sont jamais supprimés. La collecte automatique nécessite que la page serveur reste ouverte.") };
            var save = new Button { Left = 290, Top = 200, Width = 175, Height = 35, Text = AppLanguage.Text("Save", "Enregistrer") };
            save.Click += (sender, e) =>
            {
                try { AdminStorage.SaveLimit(directory, limit.Value); DialogResult = DialogResult.OK; }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException)
                {
                    MessageBox.Show(this, AppLanguage.Text("Could not save the limit: ", "Impossible d’enregistrer la limite : ") + ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            };
            Controls.Add(label); Controls.Add(limit); Controls.Add(note); Controls.Add(save);
            UiTheme.Apply(this);
            StartPosition = FormStartPosition.CenterParent;
        }
    }
}
