using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace ProjetInfo
{
    // Vignettes des objets. Par défaut : pastille colorée avec l'initiale de l'objet.
    // De vraies icônes se déposent en PNG dans ItemIcons\<mod>\<objet>.png à côté de l'exécutable (ex. ItemIcons\minecraft\diamond_pickaxe.png).
    internal static class ItemIcons
    {
        internal const int Size = 32;
        private const int MaxIconBytes = 512 * 1024;
        private static readonly Dictionary<string, Image> Cache = new Dictionary<string, Image>();
        private static readonly Regex SafePart = new Regex(@"\A[a-z0-9_.\-]{1,64}\z");

        internal static string Source(string id)
        {
            int colon = id == null ? -1 : id.IndexOf(':');
            return colon > 0 ? id.Substring(0, colon) : "minecraft";
        }

        internal static string Path(string id)
        {
            int colon = id == null ? -1 : id.IndexOf(':');
            return (colon >= 0 ? id.Substring(colon + 1) : id) ?? string.Empty;
        }

        internal static Image Get(string id)
        {
            string key = id ?? string.Empty;
            Image image;
            if (Cache.TryGetValue(key, out image)) return image;
            image = FromFile(key) ?? Placeholder(key);
            Cache[key] = image;
            return image;
        }

        // Dossier des icônes récupérées automatiquement ; ItemIcons\ à côté de l'exécutable reste utilisable pour des PNG déposés à la main.
        internal static string CacheRoot
        {
            get { return System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ServerHomeMinecraft", "ItemIcons"); }
        }

        private static IEnumerable<string> FileCandidates(string id)
        {
            string source = Source(id), name = Path(id).Replace('/', '_');
            if (!SafePart.IsMatch(source) || !SafePart.IsMatch(name) || name.StartsWith(".", StringComparison.Ordinal)) yield break;
            yield return System.IO.Path.Combine(CacheRoot, source, name + ".png");
            yield return System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "ItemIcons", source, name + ".png");
        }

        internal static string CacheFile(string id)
        {
            return FileCandidates(id).First();
        }

        internal static bool HasFile(string id)
        {
            return FileCandidates(id).Any(File.Exists);
        }

        // Après une récupération d'icônes : les pastilles déjà créées sont oubliées.
        // Pas de Dispose : une ImageList garde ces images tant que son handle n'est pas créé.
        internal static void Reset()
        {
            Cache.Clear();
        }

        private static Image FromFile(string id)
        {
            string file = FileCandidates(id).FirstOrDefault(File.Exists);
            if (file == null) return null;
            try
            {
                var info = new FileInfo(file);
                if (!info.Exists || info.Length > MaxIconBytes) return null;
                using (var stream = new MemoryStream(File.ReadAllBytes(file)))
                using (var original = Image.FromStream(stream))
                {
                    var icon = new Bitmap(Size, Size);
                    using (var g = Graphics.FromImage(icon))
                    using (var attributes = new ImageAttributes())
                    {
                        // Petites textures (16 px) agrandies nettes ; grandes textures (HD) réduites avec lissage, sinon des pixels sont sautés.
                        bool shrinking = original.Width > Size || original.Height > Size;
                        g.InterpolationMode = shrinking ? InterpolationMode.HighQualityBicubic : InterpolationMode.NearestNeighbor;
                        g.PixelOffsetMode = PixelOffsetMode.Half;
                        g.CompositingQuality = CompositingQuality.HighQuality;
                        attributes.SetWrapMode(WrapMode.TileFlipXY);
                        double scale = (double)Size / Math.Max(original.Width, original.Height);
                        int width = Math.Max(1, (int)Math.Round(original.Width * scale)), height = Math.Max(1, (int)Math.Round(original.Height * scale));
                        var target = new Rectangle((Size - width) / 2, (Size - height) / 2, width, height);
                        g.DrawImage(original, target, 0, 0, original.Width, original.Height, GraphicsUnit.Pixel, attributes);
                    }
                    return icon;
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is OutOfMemoryException)
            { return null; }
        }

        private static Image Placeholder(string id)
        {
            uint hash = 2166136261;
            foreach (char c in Path(id)) hash = unchecked((hash ^ c) * 16777619);
            double hue = hash % 360;
            string letterSource = Path(id);
            int slash = letterSource.LastIndexOf('/');
            if (slash >= 0) letterSource = letterSource.Substring(slash + 1);
            string letter = "?";
            foreach (char c in letterSource) if (char.IsLetterOrDigit(c)) { letter = char.ToUpperInvariant(c).ToString(); break; }
            var bitmap = new Bitmap(Size, Size);
            using (var g = Graphics.FromImage(bitmap))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                var area = new Rectangle(1, 1, Size - 3, Size - 3);
                using (var path = RoundedRectangle(area, 7))
                using (var fill = new LinearGradientBrush(area, FromHsv(hue, 0.50, 0.95), FromHsv(hue, 0.70, 0.68), 90f))
                using (var border = new Pen(FromHsv(hue, 0.75, 0.45), 1.2f))
                {
                    g.FillPath(fill, path);
                    g.DrawPath(border, path);
                }
                using (var font = new Font("Segoe UI", 12.5F, FontStyle.Bold, GraphicsUnit.Point))
                using (var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                    g.DrawString(letter, font, Brushes.White, new RectangleF(0, 0, Size, Size + 1), format);
            }
            return bitmap;
        }

        private static GraphicsPath RoundedRectangle(Rectangle r, int radius)
        {
            int d = radius * 2;
            var path = new GraphicsPath();
            path.AddArc(r.X, r.Y, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        private static Color FromHsv(double hue, double saturation, double value)
        {
            double h = hue / 60.0;
            int sector = (int)Math.Floor(h) % 6;
            double f = h - Math.Floor(h);
            int v = (int)(value * 255), p = (int)(value * (1 - saturation) * 255),
                q = (int)(value * (1 - f * saturation) * 255), t = (int)(value * (1 - (1 - f) * saturation) * 255);
            switch (sector)
            {
                case 0: return Color.FromArgb(v, t, p);
                case 1: return Color.FromArgb(q, v, p);
                case 2: return Color.FromArgb(p, v, t);
                case 3: return Color.FromArgb(p, q, v);
                case 4: return Color.FromArgb(t, p, v);
                default: return Color.FromArgb(v, p, q);
            }
        }
    }

    // Inventaire d'un joueur : groupes (barre rapide, armure...), vignettes, mod d'origine et quantité.
    internal sealed class InventoryListView : ListView
    {
        private static readonly Color RowEven = Color.FromArgb(250, 251, 253), RowOdd = Color.FromArgb(238, 242, 248);
        private readonly ImageList images = new ImageList { ImageSize = new Size(ItemIcons.Size, ItemIcons.Size), ColorDepth = ColorDepth.Depth32Bit };
        internal event Action<PlayerInventoryItem> ItemSelected;

        internal InventoryListView()
        {
            Dock = DockStyle.Fill;
            View = View.Details;
            FullRowSelect = true;
            MultiSelect = false;
            HideSelection = false;
            HeaderStyle = ColumnHeaderStyle.Nonclickable;
            BorderStyle = BorderStyle.FixedSingle;
            BackColor = RowEven;
            ForeColor = Color.FromArgb(23, 29, 40);
            Font = new Font("Segoe UI", 10F, FontStyle.Regular);
            DoubleBuffered = true;
            SmallImageList = images;
            Columns.Add(AppLanguage.Text("Item", "Objet"), 260);
            Columns.Add(AppLanguage.Text("Location", "Emplacement"), 140);
            Columns.Add(AppLanguage.Text("Source", "Source"), 110);
            Columns.Add(AppLanguage.Text("Qty", "Qté"), 70, HorizontalAlignment.Right);
            Resize += (sender, e) => FitFirstColumn();
            SelectedIndexChanged += (sender, e) =>
            {
                var handler = ItemSelected;
                if (handler != null) handler(SelectedItems.Count == 0 ? null : SelectedItems[0].Tag as PlayerInventoryItem);
            };
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) images.Dispose();
            base.Dispose(disposing);
        }

        private void FitFirstColumn()
        {
            int others = Columns[1].Width + Columns[2].Width + Columns[3].Width;
            Columns[0].Width = Math.Max(180, ClientSize.Width - others - 4);
        }

        internal void ClearItems()
        {
            Items.Clear();
            Groups.Clear();
        }

        // Message simple (erreur, inventaire vide) sans en-tête de groupe.
        internal void ShowMessage(string message)
        {
            BeginUpdate();
            try
            {
                ClearItems();
                ShowGroups = false;
                Items.Add(new ListViewItem(message));
            }
            finally { EndUpdate(); }
        }

        internal void Fill(IEnumerable<PlayerInventoryItem> source, IEnumerable<string> notes, Func<string, string> displayName)
        {
            BeginUpdate();
            try
            {
                ClearItems();
                images.Images.Clear();
                ShowGroups = true;
                var groups = new Dictionary<string, ListViewGroup>();
                var counts = new Dictionary<string, int>();
                var position = new Dictionary<string, int>();
                var rows = new List<Tuple<string, ListViewItem>>();
                foreach (var item in source)
                {
                    string key = item.Group ?? string.Empty;
                    int count;
                    counts.TryGetValue(key, out count);
                    counts[key] = count + 1;
                    string id = item.Id ?? string.Empty;
                    if (!images.Images.ContainsKey(id)) images.Images.Add(id, ItemIcons.Get(id));
                    string origin = ItemIcons.Source(id);
                    origin = char.ToUpperInvariant(origin[0]) + origin.Substring(1);
                    var row = new ListViewItem(new[] { displayName(id), item.Slot, origin, "× " + item.Quantity }) { ImageKey = id, Tag = item };
                    rows.Add(Tuple.Create(key, row));
                }
                foreach (var entry in rows)
                {
                    ListViewGroup group;
                    if (!groups.TryGetValue(entry.Item1, out group))
                    {
                        group = new ListViewGroup(entry.Item1 + " (" + counts[entry.Item1] + ")", HorizontalAlignment.Left);
                        groups[entry.Item1] = group;
                        Groups.Add(group);
                    }
                    int index;
                    position.TryGetValue(entry.Item1, out index);
                    position[entry.Item1] = index + 1;
                    entry.Item2.Group = group;
                    entry.Item2.BackColor = index % 2 == 0 ? RowEven : RowOdd;
                    Items.Add(entry.Item2);
                }
                ListViewGroup noteGroup = null;
                foreach (string note in notes)
                {
                    if (noteGroup == null)
                    {
                        noteGroup = new ListViewGroup(AppLanguage.Text("Notes", "Remarques"), HorizontalAlignment.Left);
                        Groups.Add(noteGroup);
                    }
                    Items.Add(new ListViewItem(note) { Group = noteGroup, ForeColor = Color.FromArgb(110, 118, 130) });
                }
                if (Items.Count == 0) ShowMessage(AppLanguage.Text("No items saved.", "Aucun objet enregistré."));
                else FitFirstColumn();
            }
            finally { EndUpdate(); }
        }
    }
}
