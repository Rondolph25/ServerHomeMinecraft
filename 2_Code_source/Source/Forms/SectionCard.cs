using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace ProjetInfo
{
    // Carte à coins arrondis avec un titre : regroupe des boutons liés (pile verticale, largeur = celle de la carte).
    internal sealed class SectionCard : FlowLayoutPanel
    {
        internal const int ButtonHeight = 34;
        internal const int ButtonGap = 8;
        internal static readonly Color CardColor = Color.FromArgb(34, 43, 58);
        private static readonly Color BorderColor = Color.FromArgb(54, 68, 90);
        private static readonly Color TitleColor = Color.FromArgb(110, 168, 255);
        private static readonly Font TitleFont = new Font("Segoe UI Semibold", 10.5F, FontStyle.Regular);
        private readonly string title;

        internal SectionCard(string title)
        {
            this.title = title ?? string.Empty;
            DoubleBuffered = true;
            ResizeRedraw = true;
            FlowDirection = FlowDirection.TopDown;
            WrapContents = false;
            Padding = new Padding(14, 46, 14, 8);
            BackColor = CardColor;
        }

        internal void AddButton(Button button)
        {
            button.Height = ButtonHeight;
            button.Margin = new Padding(0, 0, 0, ButtonGap);
            button.Width = Math.Max(60, ClientSize.Width - Padding.Horizontal);
            Controls.Add(button);
        }

        // Pour une carte posée à taille fixe (hors tableau) : largeur donnée, hauteur déduite des boutons visibles.
        internal void FitToButtons(int width)
        {
            int buttons = Controls.Cast<Control>().Count(c => c.Visible);
            Size = new Size(width, Padding.Vertical + buttons * (ButtonHeight + ButtonGap));
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            SyncButtonWidths();
        }

        // Après une mise à l'échelle DPI, le padding et les boutons sont mis à l'échelle séparément : on réaligne.
        protected override void OnLayout(LayoutEventArgs levent)
        {
            SyncButtonWidths();
            base.OnLayout(levent);
        }

        private void SyncButtonWidths()
        {
            int width = Math.Max(60, ClientSize.Width - Padding.Horizontal);
            foreach (Control control in Controls)
                if (control.Width != width)
                    control.Width = width;
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            PaintCard(e.Graphics, this, title);
        }

        internal static void PaintCard(Graphics g, Control control, string title)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(control.Parent != null ? control.Parent.BackColor : Color.FromArgb(23, 29, 40));
            int width = control.Width, height = control.Height;
            var bounds = new Rectangle(0, 0, width - 1, height - 1);
            using (GraphicsPath path = Rounded(bounds, 10))
            using (var fill = new SolidBrush(CardColor))
            using (var pen = new Pen(BorderColor))
            {
                g.FillPath(fill, path);
                g.DrawPath(pen, path);
            }
            TextRenderer.DrawText(g, title, TitleFont, new Rectangle(14, 8, Math.Max(1, width - 28), 28), TitleColor,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            using (var pen = new Pen(BorderColor))
                g.DrawLine(pen, 14, 39, width - 15, 39);
        }

        internal static GraphicsPath Rounded(Rectangle bounds, int radius)
        {
            int diameter = Math.Max(1, Math.Min(radius * 2, Math.Min(bounds.Width, bounds.Height)));
            var path = new GraphicsPath();
            path.AddArc(bounds.Left, bounds.Top, diameter, diameter, 180, 90);
            path.AddArc(bounds.Right - diameter, bounds.Top, diameter, diameter, 270, 90);
            path.AddArc(bounds.Right - diameter, bounds.Bottom - diameter, diameter, diameter, 0, 90);
            path.AddArc(bounds.Left, bounds.Bottom - diameter, diameter, diameter, 90, 90);
            path.CloseFigure();
            return path;
        }
    }

    // Carte à contenu libre (tableaux, listes) : même habillage que SectionCard.
    internal sealed class CardPanel : Panel
    {
        private readonly string title;

        internal CardPanel(string title)
        {
            this.title = title ?? string.Empty;
            DoubleBuffered = true;
            ResizeRedraw = true;
            BackColor = SectionCard.CardColor;
            Padding = new Padding(14, 46, 14, 12);
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            SectionCard.PaintCard(e.Graphics, this, title);
        }
    }

    // Barre de progression à coins arrondis ; la couleur suit le niveau (vert, orange, rouge).
    internal sealed class ModernBar : Control
    {
        private int minimum, maximum = 100, value;

        internal ModernBar()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Size = new Size(200, 18);
            TabStop = false;
        }

        public int Minimum { get { return minimum; } set { minimum = value; Invalidate(); } }
        public int Maximum { get { return maximum; } set { maximum = Math.Max(value, minimum + 1); Invalidate(); } }
        public int Value
        {
            get { return value; }
            set { this.value = Math.Max(minimum, Math.Min(maximum, value)); Invalidate(); }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Parent != null ? Parent.BackColor : SectionCard.CardColor);
            var track = new Rectangle(0, 0, Width - 1, Height - 1);
            if (track.Width < 4 || track.Height < 4) return;
            int radius = track.Height / 2;
            using (GraphicsPath path = SectionCard.Rounded(track, radius))
            {
                using (var brush = new SolidBrush(Color.FromArgb(52, 64, 84)))
                    g.FillPath(brush, path);
                double ratio = (value - minimum) / (double)Math.Max(1, maximum - minimum);
                int fillWidth = (int)Math.Round(track.Width * ratio);
                if (fillWidth < 1) return;
                Color color = ratio < 0.6 ? Color.FromArgb(72, 196, 120) : ratio < 0.85 ? Color.FromArgb(236, 170, 60) : Color.FromArgb(225, 86, 96);
                g.SetClip(path);
                using (var brush = new SolidBrush(color))
                    g.FillRectangle(brush, 0, 0, fillWidth, Height);
                g.ResetClip();
            }
        }
    }

    // Titre de page avec sous-titre ; dessiné lui-même pour que le thème général ne change pas sa police.
    internal sealed class PageHeader : Control
    {
        private static readonly Font TitleFont = new Font("Segoe UI Semibold", 15F, FontStyle.Regular);
        private static readonly Font SubtitleFont = new Font("Segoe UI", 9F, FontStyle.Regular);
        private readonly string subtitle;

        internal PageHeader(string title, string subtitle)
        {
            Text = title ?? string.Empty;
            this.subtitle = subtitle ?? string.Empty;
            SetStyle(ControlStyles.SupportsTransparentBackColor | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Color.Transparent;
            Size = new Size(640, 46);
            TabStop = false;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            TextRenderer.DrawText(e.Graphics, Text, TitleFont, new Rectangle(0, 0, Width, 28), Color.FromArgb(236, 241, 249),
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            TextRenderer.DrawText(e.Graphics, subtitle, SubtitleFont, new Rectangle(0, 28, Width, 18), Color.FromArgb(150, 162, 182),
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }
    }
}
