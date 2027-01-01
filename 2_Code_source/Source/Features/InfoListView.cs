using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace ProjetInfo
{
    internal sealed class InfoRow
    {
        internal string Name, Value, Detail, ToolTip, IconId;
        internal bool? Done;
        internal Color? ValueColor;
    }

    internal sealed class InfoGroup
    {
        internal string Title;
        internal bool Expanded;
        internal readonly List<InfoRow> Rows = new List<InfoRow>();
    }

    // Liste groupée (statistiques, progrès) : groupes repliables, colonnes, vignettes d'objets ou pastille d'état.
    internal sealed class InfoListView : ListView
    {
        private const string DoneKey = "__done", TodoKey = "__todo";
        private const int IconSize = 24;
        private static readonly Color RowEven = Color.FromArgb(250, 251, 253), RowOdd = Color.FromArgb(238, 242, 248);
        private readonly ImageList images = new ImageList { ImageSize = new Size(IconSize, IconSize), ColorDepth = ColorDepth.Depth32Bit };
        private readonly List<ListViewGroup> collapsed = new List<ListViewGroup>();

        internal InfoListView(string nameHeader, string valueHeader, string detailHeader)
        {
            Dock = DockStyle.Fill;
            View = View.Details;
            FullRowSelect = true;
            MultiSelect = false;
            HideSelection = false;
            ShowItemToolTips = true;
            HeaderStyle = ColumnHeaderStyle.Nonclickable;
            BorderStyle = BorderStyle.FixedSingle;
            BackColor = RowEven;
            ForeColor = Color.FromArgb(23, 29, 40);
            Font = new Font("Segoe UI", 10F, FontStyle.Regular);
            DoubleBuffered = true;
            SmallImageList = images;
            Columns.Add(nameHeader, 300);
            Columns.Add(valueHeader, 170, HorizontalAlignment.Right);
            Columns.Add(detailHeader, 170);
            Resize += (sender, e) => FitFirstColumn();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) images.Dispose();
            base.Dispose(disposing);
        }

        private void FitFirstColumn()
        {
            Columns[0].Width = Math.Max(180, ClientSize.Width - Columns[1].Width - Columns[2].Width - 4);
        }

        internal void ClearItems()
        {
            Items.Clear();
            Groups.Clear();
            collapsed.Clear();
            images.Images.Clear();
        }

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

        internal void Fill(IEnumerable<InfoGroup> groups, string emptyMessage)
        {
            BeginUpdate();
            try
            {
                ClearItems();
                ShowGroups = true;
                var all = new List<ListViewItem>();
                foreach (var info in groups)
                {
                    if (info.Rows.Count == 0) continue;
                    var group = new ListViewGroup(info.Title, HorizontalAlignment.Left);
                    Groups.Add(group);
                    int index = 0;
                    foreach (var row in info.Rows)
                    {
                        string key = ImageFor(row);
                        var item = new ListViewItem(new[] { row.Name, row.Value ?? string.Empty, row.Detail ?? string.Empty }) { Group = group, ToolTipText = row.ToolTip };
                        if (key != null) item.ImageKey = key;
                        item.BackColor = index++ % 2 == 0 ? RowEven : RowOdd;
                        if (row.ValueColor.HasValue) item.SubItems[1].ForeColor = row.ValueColor.Value;
                        all.Add(item);
                    }
                    // Les longues listes (blocs minés, recettes...) démarrent repliées.
                    if (!info.Expanded) collapsed.Add(group);
                }
                Items.AddRange(all.ToArray());
                if (Items.Count == 0) ShowMessage(emptyMessage);
                else FitFirstColumn();
            }
            finally { EndUpdate(); }
            ApplyCollapsedGroups();
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            BeginInvoke(new Action(ApplyCollapsedGroups));
        }

        // ListViewGroup.CollapsedState n'existe qu'à partir de .NET 4.8 : on passe par LVM_SETGROUPINFO.
        private void ApplyCollapsedGroups()
        {
            if (!IsHandleCreated || !ShowGroups) return;
            try
            {
                var idProperty = typeof(ListViewGroup).GetProperty("ID", BindingFlags.Instance | BindingFlags.NonPublic);
                if (idProperty == null) return;
                foreach (ListViewGroup group in collapsed)
                {
                    var info = new NativeGroup { cbSize = Marshal.SizeOf(typeof(NativeGroup)), mask = 0x4, stateMask = CollapsibleCollapsed, state = CollapsibleCollapsed, iGroupId = (int)idProperty.GetValue(group, null) };
                    SendMessage(Handle, 0x1093, info.iGroupId, ref info);
                }
            }
            catch (Exception) { /* groupes simplement laissés ouverts */ }
        }

        private const int CollapsibleCollapsed = 0x8 | 0x1;

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeGroup
        {
            public int cbSize, mask;
            public IntPtr pszHeader;
            public int cchHeader;
            public IntPtr pszFooter;
            public int cchFooter, iGroupId, stateMask, state, uAlign;
            public IntPtr pszSubtitle;
            public int cchSubtitle;
            public IntPtr pszTask;
            public int cchTask;
            public IntPtr pszDescriptionTop;
            public int cchDescriptionTop;
            public IntPtr pszDescriptionBottom;
            public int cchDescriptionBottom, iTitleImage, iExtendedImage, iFirstItem, cItems;
            public IntPtr pszSubsetTitle;
            public int cchSubsetTitle;
        }

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, int wParam, ref NativeGroup lParam);

        private string ImageFor(InfoRow row)
        {
            string key;
            Image image;
            if (!string.IsNullOrEmpty(row.IconId)) { key = row.IconId; image = null; }
            else if (row.Done.HasValue) { key = row.Done.Value ? DoneKey : TodoKey; image = null; }
            else return null;
            if (images.Images.ContainsKey(key)) return key;
            image = key == DoneKey ? StatusIcon(true) : key == TodoKey ? StatusIcon(false) : ItemIcons.Get(key);
            // L'ImageList garde la référence jusqu'à la création du handle : ne jamais libérer ces images.
            images.Images.Add(key, image);
            return key;
        }

        private static Bitmap doneIcon, todoIcon;

        private static Bitmap StatusIcon(bool done)
        {
            if (done) return doneIcon ?? (doneIcon = DrawStatusIcon(true));
            return todoIcon ?? (todoIcon = DrawStatusIcon(false));
        }

        private static Bitmap DrawStatusIcon(bool done)
        {
            var bitmap = new Bitmap(IconSize, IconSize);
            using (var g = Graphics.FromImage(bitmap))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                var area = new Rectangle(2, 2, IconSize - 5, IconSize - 5);
                if (done)
                {
                    using (var fill = new SolidBrush(Color.FromArgb(46, 160, 90))) g.FillEllipse(fill, area);
                    using (var pen = new Pen(Color.White, 2.4f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                        g.DrawLines(pen, new[] { new PointF(7, 12.5f), new PointF(10.5f, 16), new PointF(17, 8.5f) });
                }
                else
                {
                    using (var pen = new Pen(Color.FromArgb(150, 158, 170), 2f)) g.DrawEllipse(pen, area);
                    using (var dot = new SolidBrush(Color.FromArgb(150, 158, 170))) g.FillEllipse(dot, 9, 9, 5, 5);
                }
            }
            return bitmap;
        }
    }
}
