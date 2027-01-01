using System;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace ProjetInfo
{
    public partial class Form_choix_versions
    {
        private Button btn_serverIcon;

        // Bouton « Logo du serveur » en haut à droite : un clic ouvre la fenêtre, et une image déposée dessus y est chargée directement.
        private void InitializeServerIconButton()
        {
            btn_serverIcon = new Button
            {
                Name = "btn_serverIcon",
                Size = new Size(160, 36),
                Location = new Point(604, 14),
                UseVisualStyleBackColor = true,
                AllowDrop = true,
                Text = ProjetInfo.AppLanguage.Text("Server icon", "Logo du serveur")
            };
            btn_serverIcon.Click += (sender, e) => OpenServerIconDialog(null);
            btn_serverIcon.DragEnter += (sender, e) => e.Effect = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
            btn_serverIcon.DragDrop += (sender, e) =>
            {
                var files = e.Data.GetData(DataFormats.FileDrop) as string[];
                if (files != null && files.Length > 0)
                    OpenServerIconDialog(files[0]);
            };
            Controls.Add(btn_serverIcon);
            ProfileSession.Restrict(btn_serverIcon, ProfilePermission.ServerSettings);
        }

        private void OpenServerIconDialog(string initialFile)
        {
            try
            {
                using (var dialog = new ServerIconDialog(Nom, initialFile))
                    dialog.ShowDialog(this);
            }
            catch (Exception ex) when (ex is ArgumentException || ex is IOException)
            {
                MessageBox.Show(this, ex.Message, ProjetInfo.AppLanguage.Text("Server icon", "Logo du serveur"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }
    }
}
