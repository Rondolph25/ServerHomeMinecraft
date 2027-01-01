using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace ProjetInfo
{
    // Logo d'un serveur : Minecraft n'affiche dans la liste multijoueur que « server-icon.png » à la racine du serveur,
    // au format PNG de 64 x 64 pixels. Toute image est donc convertie avant l'envoi, puis remplacée de façon atomique.
    internal static class ServerIcon
    {
        internal const int IconSize = 64;
        internal const string FileName = "server-icon.png";
        internal const long MaxSourceBytes = 30L * 1024 * 1024;
        internal const int MaxSourceSide = 16000;
        internal const string FileDialogFilter = "Images (*.png;*.jpg;*.jpeg;*.jfif;*.gif;*.bmp;*.ico;*.tif;*.tiff)|*.png;*.jpg;*.jpeg;*.jfif;*.gif;*.bmp;*.ico;*.tif;*.tiff";
        private const int MaxCurrentBytes = 1024 * 1024;
        private const string TemporarySuffix = ".serverhome-tmp";
        private static readonly byte[] PngSignature = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };

        // Lit l'image, la réduit pour qu'elle tienne dans 64 x 64 sans être rognée ni déformée (marges transparentes si besoin).
        internal static byte[] ConvertFile(string path, out int sourceWidth, out int sourceHeight)
        {
            var info = new FileInfo(path ?? "");
            if (!info.Exists)
                throw new FileNotFoundException(AppLanguage.Text("The image no longer exists.", "L’image n’existe plus."));
            if (info.Length == 0 || info.Length > MaxSourceBytes)
                throw new InvalidDataException(AppLanguage.Text("The image must be smaller than 30 MB.", "L’image doit faire moins de 30 Mo."));
            return Convert(File.ReadAllBytes(info.FullName), out sourceWidth, out sourceHeight);
        }

        internal static byte[] Convert(byte[] data, out int sourceWidth, out int sourceHeight)
        {
            Image image;
            var stream = new MemoryStream(data, false);
            try
            {
                image = Image.FromStream(stream, false, true);
            }
            catch (Exception ex) when (ex is ArgumentException || ex is OutOfMemoryException || ex is ExternalException)
            {
                stream.Dispose();
                throw new InvalidDataException(AppLanguage.Text("This file is not a supported image (use PNG, JPG, GIF, BMP, ICO or TIFF).", "Ce fichier n’est pas une image prise en charge (utilisez PNG, JPG, GIF, BMP, ICO ou TIFF)."));
            }

            using (stream)
            using (image)
            {
                sourceWidth = image.Width;
                sourceHeight = image.Height;
                if (sourceWidth < 1 || sourceHeight < 1 || sourceWidth > MaxSourceSide || sourceHeight > MaxSourceSide)
                    throw new InvalidDataException(AppLanguage.Text("The image dimensions are not supported.", "Les dimensions de l’image ne sont pas prises en charge."));

                using (var bitmap = new Bitmap(IconSize, IconSize, PixelFormat.Format32bppArgb))
                {
                    bitmap.SetResolution(96f, 96f);
                    using (var graphics = Graphics.FromImage(bitmap))
                    using (var attributes = new ImageAttributes())
                    {
                        graphics.Clear(Color.Transparent);
                        graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        graphics.SmoothingMode = SmoothingMode.HighQuality;
                        graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
                        graphics.CompositingQuality = CompositingQuality.HighQuality;
                        attributes.SetWrapMode(WrapMode.TileFlipXY);
                        double scale = Math.Min((double)IconSize / sourceWidth, (double)IconSize / sourceHeight);
                        int width = Math.Min(IconSize, Math.Max(1, (int)Math.Round(sourceWidth * scale)));
                        int height = Math.Min(IconSize, Math.Max(1, (int)Math.Round(sourceHeight * scale)));
                        var target = new Rectangle((IconSize - width) / 2, (IconSize - height) / 2, width, height);
                        graphics.DrawImage(image, target, 0, 0, sourceWidth, sourceHeight, GraphicsUnit.Pixel, attributes);
                    }
                    using (var output = new MemoryStream())
                    {
                        bitmap.Save(output, ImageFormat.Png);
                        return output.ToArray();
                    }
                }
            }
        }

        // Vrai seulement pour un PNG de 64 x 64 : c'est ce que Minecraft accepte, sinon il ignore l'icône.
        internal static bool IsValidIcon(byte[] png)
        {
            if (png == null || png.Length < 33 || png.Length > MaxCurrentBytes)
                return false;
            for (int i = 0; i < PngSignature.Length; i++)
                if (png[i] != PngSignature[i]) return false;
            // En-tête IHDR : largeur et hauteur en entiers 32 bits « big-endian ».
            int width = (png[16] << 24) | (png[17] << 16) | (png[18] << 8) | png[19];
            int height = (png[20] << 24) | (png[21] << 16) | (png[22] << 8) | png[23];
            return png[12] == 'I' && png[13] == 'H' && png[14] == 'D' && png[15] == 'R' && width == IconSize && height == IconSize;
        }

        internal static string ServerDirectory(string serverName)
        {
            if (string.IsNullOrWhiteSpace(serverName) || serverName == "." || serverName == ".." || serverName.IndexOfAny(new[] { '/', '\\' }) >= 0)
                throw new ArgumentException(AppLanguage.Text("Invalid server name.", "Nom de serveur invalide."), nameof(serverName));
            return "/home/" + Form_connection.Nom_serveur + "/VosServeurs/" + serverName;
        }

        internal static byte[] Read(string serverName)
        {
            string path = ServerDirectory(serverName) + "/" + FileName;
            using (var lease = SshHub.Sftp(30))
            {
                var sftp = lease.Client;
                if (!sftp.Exists(path)) return null;
                var file = sftp.Get(path);
                if (!file.IsRegularFile || file.Length > MaxCurrentBytes) return null;
                using (var stream = sftp.OpenRead(path))
                using (var memory = new MemoryStream())
                {
                    stream.CopyTo(memory);
                    return memory.ToArray();
                }
            }
        }

        internal static void Save(string serverName, byte[] png)
        {
            if (!IsValidIcon(png))
                throw new InvalidDataException(AppLanguage.Text("The icon must be a 64 x 64 PNG.", "Le logo doit être un PNG de 64 x 64."));
            string directory = ServerDirectory(serverName);
            string path = directory + "/" + FileName;
            string temporary = path + TemporarySuffix;
            using (var lease = SshHub.Sftp(30))
            {
                var sftp = lease.Client;
                if (!sftp.Exists(directory))
                    throw new DirectoryNotFoundException(AppLanguage.Text("The server folder was not found on the host.", "Le dossier du serveur est introuvable sur l’hôte."));
                try
                {
                    using (var input = new MemoryStream(png, false)) sftp.UploadFile(input, temporary, true);
                    sftp.RenameFile(temporary, path, true);
                }
                catch
                {
                    try { if (sftp.Exists(temporary)) sftp.DeleteFile(temporary); } catch { }
                    throw;
                }
            }
        }

        internal static bool Remove(string serverName)
        {
            string path = ServerDirectory(serverName) + "/" + FileName;
            using (var lease = SshHub.Sftp(30))
            {
                var sftp = lease.Client;
                if (!sftp.Exists(path)) return false;
                sftp.DeleteFile(path);
                return true;
            }
        }

        // Aperçu agrandi (x2, sans lissage) sur un damier pour que la transparence reste visible.
        internal static Bitmap RenderPreview(byte[] png)
        {
            const int preview = IconSize * 2;
            var result = new Bitmap(preview, preview, PixelFormat.Format32bppArgb);
            using (var graphics = Graphics.FromImage(result))
            {
                using (var light = new SolidBrush(Color.FromArgb(64, 76, 98)))
                using (var dark = new SolidBrush(Color.FromArgb(48, 58, 76)))
                    for (int y = 0; y < preview; y += 16)
                        for (int x = 0; x < preview; x += 16)
                            graphics.FillRectangle(((x + y) / 16) % 2 == 0 ? light : dark, x, y, 16, 16);
                if (png != null)
                {
                    using (var stream = new MemoryStream(png, false))
                    using (var icon = Image.FromStream(stream))
                    {
                        graphics.InterpolationMode = InterpolationMode.NearestNeighbor;
                        graphics.PixelOffsetMode = PixelOffsetMode.Half;
                        graphics.DrawImage(icon, new Rectangle(0, 0, preview, preview), 0, 0, icon.Width, icon.Height, GraphicsUnit.Pixel);
                    }
                }
            }
            return result;
        }
    }

    internal sealed class ServerIconDialog : Form
    {
        private readonly string serverName;
        private readonly string initialFile;
        private readonly Panel dropZone = new Panel { AllowDrop = true, Dock = DockStyle.Fill, BorderStyle = BorderStyle.FixedSingle, MinimumSize = new Size(0, 200) };
        private readonly PictureBox preview = new PictureBox { Size = new Size(ServerIcon.IconSize * 2, ServerIcon.IconSize * 2), SizeMode = PictureBoxSizeMode.Normal, AllowDrop = true };
        private readonly Label hint = new Label { Dock = DockStyle.Bottom, Height = 56, TextAlign = ContentAlignment.MiddleCenter, AllowDrop = true };
        private readonly Label status = new Label { AutoSize = true, MaximumSize = new Size(470, 0), Margin = new Padding(0, 8, 0, 8) };
        private readonly Button browse = new Button { AutoSize = true, Text = AppLanguage.Text("Browse...", "Parcourir...") };
        private readonly Button save = new Button { AutoSize = true, Text = AppLanguage.Text("Save to the server", "Enregistrer sur le serveur"), Enabled = false };
        private readonly Button remove = new Button { AutoSize = true, Text = AppLanguage.Text("Remove the icon", "Retirer le logo"), Enabled = false, Name = "btn_delete" };
        private readonly Button close = new Button { AutoSize = true, Text = AppLanguage.Text("Close", "Fermer"), DialogResult = DialogResult.Cancel };
        private byte[] pending;
        private bool busy;
        private bool serverHasIcon;

        internal ServerIconDialog(string serverName, string initialFile)
        {
            this.serverName = serverName;
            this.initialFile = initialFile;
            Text = AppLanguage.Text("Server icon", "Logo du serveur") + " - " + serverName;
            ClientSize = new Size(510, 520);
            CancelButton = close;

            var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Padding = new Padding(16) };
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.Controls.Add(new Label
            {
                AutoSize = true,
                MaximumSize = new Size(470, 0),
                Margin = new Padding(0, 0, 0, 10),
                Text = string.Format(AppLanguage.Text(
                    "Server: {0}\r\nDrag an image into the frame below. It is converted to a 64 x 64 PNG (the format Minecraft requires) and saved as server-icon.png. Restart the server to see the icon in the multiplayer list.",
                    "Serveur : {0}\r\nGlissez une image dans le cadre ci-dessous. Elle est convertie en PNG de 64 x 64 (le format exigé par Minecraft) et enregistrée sous le nom server-icon.png. Redémarrez le serveur pour voir le logo dans la liste multijoueur."), serverName)
            }, 0, 0);

            dropZone.Controls.Add(preview);
            dropZone.Controls.Add(hint);
            root.Controls.Add(dropZone, 0, 1);
            root.Controls.Add(status, 0, 2);
            var buttons = new FlowLayoutPanel { AutoSize = true, WrapContents = true, Dock = DockStyle.Fill, FlowDirection = FlowDirection.LeftToRight };
            buttons.Controls.AddRange(new Control[] { browse, save, remove, close });
            root.Controls.Add(buttons, 0, 3);
            Controls.Add(root);

            foreach (Control target in new Control[] { dropZone, preview, hint })
            {
                target.DragEnter += OnDragEnter;
                target.DragOver += OnDragEnter;
                target.DragLeave += (sender, e) => Highlight(false);
                target.DragDrop += OnDragDrop;
            }
            dropZone.Resize += (sender, e) => CenterPreview();
            browse.Click += (sender, e) => Browse();
            save.Click += async (sender, e) => await SaveAsync();
            remove.Click += async (sender, e) => await RemoveAsync();
            Shown += async (sender, e) => await LoadInitialAsync();
            FormClosing += (sender, e) => { if (busy) e.Cancel = true; };
            UiTheme.Apply(this);
            StyleDropZone();
            SetPreview(null);
            CenterPreview();
        }

        private void StyleDropZone()
        {
            Highlight(false);
            hint.ForeColor = Color.FromArgb(150, 162, 182);
            hint.BackColor = Color.Transparent;
            preview.BackColor = Color.Transparent;
            hint.Text = AppLanguage.Text("Drop an image here\r\n(PNG, JPG, GIF, BMP, ICO, TIFF)", "Déposez une image ici\r\n(PNG, JPG, GIF, BMP, ICO, TIFF)");
        }

        private void Highlight(bool on)
        {
            dropZone.BackColor = on ? Color.FromArgb(44, 62, 92) : Color.FromArgb(34, 43, 58);
        }

        private void CenterPreview()
        {
            int availableHeight = Math.Max(0, dropZone.ClientSize.Height - hint.Height);
            preview.Location = new Point(Math.Max(0, (dropZone.ClientSize.Width - preview.Width) / 2), Math.Max(8, (availableHeight - preview.Height) / 2));
        }

        private void OnDragEnter(object sender, DragEventArgs e)
        {
            bool accept = !busy && e.Data.GetDataPresent(DataFormats.FileDrop);
            e.Effect = accept ? DragDropEffects.Copy : DragDropEffects.None;
            Highlight(accept);
        }

        private void OnDragDrop(object sender, DragEventArgs e)
        {
            Highlight(false);
            if (busy) return;
            var files = e.Data.GetData(DataFormats.FileDrop) as string[];
            if (files == null || files.Length == 0) return;
            if (files.Length > 1)
                SetStatus(AppLanguage.Text("Only the first image was used.", "Seule la première image a été utilisée."), false);
            LoadFile(files[0], files.Length > 1);
        }

        private void Browse()
        {
            using (var dialog = new OpenFileDialog())
            {
                dialog.Title = AppLanguage.Text("Choose the server icon", "Choisissez le logo du serveur");
                dialog.Filter = ServerIcon.FileDialogFilter + "|" + AppLanguage.Text("All files (*.*)", "Tous les fichiers (*.*)") + "|*.*";
                if (dialog.ShowDialog(this) == DialogResult.OK)
                    LoadFile(dialog.FileName, false);
            }
        }

        private void LoadFile(string path, bool keepStatus)
        {
            try
            {
                int width, height;
                byte[] png = ServerIcon.ConvertFile(path, out width, out height);
                pending = png;
                SetPreview(png);
                save.Enabled = !busy;
                if (!keepStatus)
                    SetStatus(string.Format(AppLanguage.Text("Ready: {0} ({1} x {2}) converted to a 64 x 64 PNG. Click “Save to the server”.", "Prêt : {0} ({1} x {2}) converti en PNG de 64 x 64. Cliquez sur « Enregistrer sur le serveur »."), Path.GetFileName(path), width, height), false);
            }
            catch (Exception ex) when (ex is IOException || ex is InvalidDataException || ex is UnauthorizedAccessException || ex is ArgumentException)
            {
                SetStatus(ex.Message, true);
            }
        }

        private async Task LoadInitialAsync()
        {
            bool hasInitialFile = !string.IsNullOrEmpty(initialFile);
            SetBusy(true);
            try
            {
                byte[] current = await Task.Run(() => ServerIcon.Read(serverName));
                if (IsDisposed) return;
                serverHasIcon = current != null;
                if (hasInitialFile) return;
                if (current != null)
                {
                    SetPreview(current);
                    SetStatus(AppLanguage.Text("Current icon of this server. Drop a new image to replace it.", "Logo actuel de ce serveur. Déposez une nouvelle image pour le remplacer."), false);
                }
                else
                    SetStatus(AppLanguage.Text("This server has no icon yet.", "Ce serveur n’a pas encore de logo."), false);
            }
            catch (Exception ex)
            {
                if (IsDisposed) return;
                if (!hasInitialFile)
                    SetStatus(AppLanguage.Text("Could not read the current icon: ", "Impossible de lire le logo actuel : ") + ex.Message, true);
            }
            finally
            {
                if (!IsDisposed)
                {
                    SetBusy(false);
                    if (hasInitialFile) LoadFile(initialFile, false);
                }
            }
        }

        private async Task SaveAsync()
        {
            byte[] png = pending;
            if (png == null) return;
            SetBusy(true);
            try
            {
                await Task.Run(() => ServerIcon.Save(serverName, png));
                if (IsDisposed) return;
                serverHasIcon = true;
                pending = null;
                SetStatus(AppLanguage.Text("Icon saved as server-icon.png. Restart the server to see it in the multiplayer list.", "Logo enregistré sous server-icon.png. Redémarrez le serveur pour le voir dans la liste multijoueur."), false);
            }
            catch (Exception ex)
            {
                if (IsDisposed) return;
                SetStatus(AppLanguage.Text("The icon could not be saved: ", "Impossible d’enregistrer le logo : ") + ex.Message, true);
            }
            finally
            {
                if (!IsDisposed) SetBusy(false);
            }
        }

        private async Task RemoveAsync()
        {
            if (MessageBox.Show(this, AppLanguage.Text("Remove the icon of this server?", "Retirer le logo de ce serveur ?"), Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                return;
            SetBusy(true);
            try
            {
                await Task.Run(() => ServerIcon.Remove(serverName));
                if (IsDisposed) return;
                serverHasIcon = false;
                pending = null;
                SetPreview(null);
                SetStatus(AppLanguage.Text("Icon removed. Restart the server to apply it.", "Logo retiré. Redémarrez le serveur pour l’appliquer."), false);
            }
            catch (Exception ex)
            {
                if (IsDisposed) return;
                SetStatus(AppLanguage.Text("The icon could not be removed: ", "Impossible de retirer le logo : ") + ex.Message, true);
            }
            finally
            {
                if (!IsDisposed) SetBusy(false);
            }
        }

        private void SetBusy(bool value)
        {
            busy = value;
            browse.Enabled = !value;
            save.Enabled = !value && pending != null;
            remove.Enabled = !value && serverHasIcon;
            UseWaitCursor = value;
        }

        private void SetPreview(byte[] png)
        {
            Image old = preview.Image;
            preview.Image = ServerIcon.RenderPreview(png);
            if (old != null) old.Dispose();
        }

        private void SetStatus(string text, bool error)
        {
            status.Text = text;
            status.ForeColor = error ? Color.FromArgb(240, 120, 128) : Color.FromArgb(150, 162, 182);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && preview.Image != null)
            {
                preview.Image.Dispose();
                preview.Image = null;
            }
            base.Dispose(disposing);
        }
    }
}
