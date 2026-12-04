using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using Forms = System.Windows.Forms;

namespace MediaPill.Helpers;

/// <summary>
/// Windows 11 style tray menu: flat light/dark surface, rounded hover highlight,
/// Fluent icon glyphs and checkbox images.
/// </summary>
internal sealed class TrayMenuRenderer : Forms.ToolStripRenderer
{
    /// <summary>Tag for items that are labels (header, now playing): never highlighted.</summary>
    public const string LabelTag = "label";

    private static readonly string IconFontName = FontFamily.Families.Any(f => f.Name == "Segoe Fluent Icons")
        ? "Segoe Fluent Icons"
        : "Segoe MDL2 Assets";

    public bool IsLight { get; set; }
    public float Scale { get; set; } = 1f;

    public Color Back => IsLight ? Color.FromArgb(249, 249, 249) : Color.FromArgb(44, 44, 44);
    public Color Hover => IsLight ? Color.FromArgb(234, 234, 234) : Color.FromArgb(61, 61, 61);
    public Color Border => IsLight ? Color.FromArgb(220, 220, 220) : Color.FromArgb(70, 70, 70);
    public Color Text => IsLight ? Color.FromArgb(26, 26, 26) : Color.FromArgb(255, 255, 255);
    public Color Muted => IsLight ? Color.FromArgb(120, 120, 120) : Color.FromArgb(160, 160, 160);
    public Color Separator => IsLight ? Color.FromArgb(225, 225, 225) : Color.FromArgb(64, 64, 64);

    protected override void OnRenderToolStripBackground(Forms.ToolStripRenderEventArgs e)
    {
        using var brush = new SolidBrush(Back);
        e.Graphics.FillRectangle(brush, e.AffectedBounds);
    }

    protected override void OnRenderToolStripBorder(Forms.ToolStripRenderEventArgs e)
    {
        using var pen = new Pen(Border);
        var r = e.AffectedBounds;
        e.Graphics.DrawRectangle(pen, r.X, r.Y, r.Width - 1, r.Height - 1);
    }

    protected override void OnRenderImageMargin(Forms.ToolStripRenderEventArgs e)
    {
        // Same surface as the rest of the menu (no classic gray gutter)
    }

    protected override void OnRenderMenuItemBackground(Forms.ToolStripItemRenderEventArgs e)
    {
        if (!e.Item.Selected || !e.Item.Enabled || Equals(e.Item.Tag, LabelTag)) return;

        int inset = (int)(4 * Scale);
        var rect = new Rectangle(inset, 1, e.Item.Width - inset * 2, e.Item.Height - 2);
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var path = RoundedRect(rect, 4 * Scale);
        using var brush = new SolidBrush(Hover);
        e.Graphics.FillPath(brush, path);
    }

    protected override void OnRenderItemText(Forms.ToolStripItemTextRenderEventArgs e)
    {
        e.TextColor = e.Item.Enabled ? Text : Muted;
        // Segoe UI's ascent leaves text sitting high next to centered icons: nudge it down
        var r = e.TextRectangle;
        r.Offset(0, (int)Math.Round(2 * Scale));
        e.TextRectangle = r;
        base.OnRenderItemText(e);
    }

    protected override void OnRenderSeparator(Forms.ToolStripSeparatorRenderEventArgs e)
    {
        int inset = (int)(4 * Scale);
        int y = e.Item.Height / 2;
        using var pen = new Pen(Separator);
        e.Graphics.DrawLine(pen, inset, y, e.Item.Width - inset, y);
    }

    protected override void OnRenderItemCheck(Forms.ToolStripItemImageRenderEventArgs e)
    {
        // Items with an image show their state through it (checkbox images);
        // plain checked items (language choices) get a simple check glyph.
        if (e.Item.Image is not null) return;
        DrawGlyph(e.Graphics, '\uE73E', Text, e.ImageRectangle);
    }

    protected override void OnRenderArrow(Forms.ToolStripArrowRenderEventArgs e)
    {
        e.ArrowColor = Text;
        base.OnRenderArrow(e);
    }

    /// <summary>A Fluent icon glyph rendered to a bitmap of <paramref name="size"/> pixels.</summary>
    public Bitmap Icon(char glyph, int size, Color? color = null)
    {
        var bmp = new Bitmap(size, size);
        using var g = Graphics.FromImage(bmp);
        DrawGlyph(g, glyph, color ?? Text, new Rectangle(0, 0, size, size));
        return bmp;
    }

    /// <summary>Checkbox image like Windows 11's: accent-free outlined box, filled with a check when on.</summary>
    public Bitmap Checkbox(bool isChecked, int size)
    {
        var bmp = new Bitmap(size, size);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;

        float stroke = Math.Max(1f, Scale);
        var box = new RectangleF(stroke, stroke, size - stroke * 2 - 1, size - stroke * 2 - 1);
        using var path = RoundedRect(Rectangle.Round(box), 3 * Scale);
        using (var pen = new Pen(Muted, stroke))
        {
            g.DrawPath(pen, path);
        }

        if (isChecked)
        {
            int pad = (int)(size * 0.2);
            DrawGlyph(g, '\uE73E', Text, new Rectangle(pad, pad, size - pad * 2, size - pad * 2), bold: true);
        }

        return bmp;
    }

    /// <summary>Draws a glyph centered on its actual ink bounds (font metrics would leave it sitting low).</summary>
    private static void DrawGlyph(Graphics g, char glyph, Color color, Rectangle bounds, bool bold = false)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var family = new FontFamily(IconFontName);
        using var path = new GraphicsPath();
        path.AddString(glyph.ToString(), family, (int)FontStyle.Regular, bounds.Height * 0.85f, PointF.Empty, StringFormat.GenericTypographic);

        var ink = path.GetBounds();
        if (ink.Width <= 0 || ink.Height <= 0) return;

        using var matrix = new Matrix();
        matrix.Translate(
            bounds.X + (bounds.Width - ink.Width) / 2f - ink.X,
            bounds.Y + (bounds.Height - ink.Height) / 2f - ink.Y);
        path.Transform(matrix);

        using var brush = new SolidBrush(color);
        g.FillPath(brush, path);
        if (bold)
        {
            using var pen = new Pen(color, Math.Max(1f, bounds.Height / 8f)) { LineJoin = LineJoin.Round };
            g.DrawPath(pen, path);
        }
    }

    private static GraphicsPath RoundedRect(Rectangle r, float radius)
    {
        float d = radius * 2;
        var path = new GraphicsPath();
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }
}
