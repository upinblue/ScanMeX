using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using Eto.WinForms;
using NAPS2.EtoForms.Widgets;
using NAPS2.WinForms;

namespace NAPS2.EtoForms.WinForms;

/// <summary>
/// What the page canvas draws, whichever of its two views is showing it: a page with its shadow, its
/// selection and its page number, a document's heading, the drop bar and the empty state.
/// </summary>
/// <remarks>
/// <see cref="WinFormsListView{T}"/> (the wrapping grid) and <see cref="WinFormsLanesView{T}"/> (one row
/// per document) used to carry a copy each, and the copies were already drifting: the grid anchored a
/// selection backplate to the left edge of its page where the lanes centred it. Everything about how the
/// canvas *looks* is here and nothing about where things *are* -- the geometry belongs to the control
/// that lays the pages out (the native list view, or <see cref="LaneLayout"/>), which hands the
/// rectangles in.
///
/// The grid draws through this unchanged, pixel for pixel; changing a measure here changes both views.
/// </remarks>
internal sealed class PageCanvasPainter : IDisposable
{
    private const int PageNumberTextPadding = 6;
    private const int PageNumberSelectionPadding = 3;

    /// <summary>How far the drop shadow reaches past the page, before DPI scaling.</summary>
    private const int PageShadowDepth = 3;

    private static readonly StringFormat PageNumberLabelFormat = new()
        { Alignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter };

    private readonly ColorScheme _scheme;
    private readonly Dictionary<(string name, Eto.Drawing.Color color, float scale), Image?> _sectionIcons = new();

    // Held as the Eto bitmap, not the System.Drawing one: ToSD() hands back the *underlying* image
    // rather than a copy, so disposing the Eto wrapper would invalidate anything kept from it.
    private Eto.Drawing.Bitmap? _emptyStateGlyph;
    private float _emptyStateGlyphScale;

    public PageCanvasPainter(ColorScheme scheme)
    {
        _scheme = scheme;
    }

    /// <summary>The scale of the screen the canvas is on, set by the view when it learns it.</summary>
    public float DpiScale { get; set; } = 1f;

    /// <summary>Device pixels for a length in effective pixels.</summary>
    public int Px(float epx) => (int) Math.Round(epx * DpiScale);

    // ---------- pages ----------

    /// <summary>
    /// The space under a page that its number takes: the label's height and the gap above it. Zero when
    /// no numbers are shown.
    /// </summary>
    public int LabelOffset(Font font, bool showPageNumbers) =>
        showPageNumbers ? TextRenderer.MeasureText("0 / 0", font).Height + Px(PageNumberTextPadding) : 0;

    /// <summary>The size a page is drawn at; see <see cref="PageCanvasGeometry.MeasurePage"/>.</summary>
    public static Size MeasurePage(int imageWidth, int imageHeight, int boxWidth, int boxHeight, int labelOffset)
    {
        var (width, height) = PageCanvasGeometry.MeasurePage(imageWidth, imageHeight, boxWidth, boxHeight,
            labelOffset);
        return new Size(width, height);
    }

    /// <summary>What a page's number says; see <see cref="PageCanvasGeometry.PageLabel"/>.</summary>
    public static string PageLabel(ListViewSection? section, int index, int itemCount) =>
        PageCanvasGeometry.PageLabel(section, index, itemCount);


    /// <summary>
    /// A page in its cell: selection backplate, the stack behind a collapsed document, the shadow, the
    /// page itself, its hairline and its number. Returns where the page went and the rectangle a selection
    /// draws around it, which is also what a focus cue goes round.
    /// </summary>
    /// <param name="cell">The rectangle the page is centred in.</param>
    /// <param name="page">The size the page is drawn at, from <see cref="MeasurePage"/>.</param>
    /// <param name="label">The page number, or null when numbers are off.</param>
    /// <param name="drawImage">Draws the page's picture into the rectangle it is given.</param>
    public (Rectangle Page, Rectangle Backplate) DrawPage(Graphics g, Rectangle cell, Size page, string? label,
        Font font, bool selected,
        bool stacked, Action<Graphics, Rectangle> drawImage)
    {
        int sp = Px(PageNumberSelectionPadding);
        if (label == null)
        {
            var plain = new Rectangle(cell.Left + (cell.Width - page.Width) / 2,
                cell.Top + (cell.Height - page.Height) / 2, page.Width, page.Height);
            var backplate = plain;
            backplate.Inflate(sp, sp);
            if (selected)
            {
                DrawSelectionBackplate(g, backplate);
            }
            DrawPageBody(g, plain, stacked, drawImage);
            return (plain, backplate);
        }

        // With numbers the page is offset up to leave room for the label, and the selection backplate
        // takes a different shape to hold the label too.
        int tp = Px(PageNumberTextPadding);
        Size textSize = TextRenderer.MeasureText(label, font);
        int textOffset = textSize.Height + tp;
        int x = cell.Left + (cell.Width - page.Width) / 2;
        int y = cell.Top + (cell.Height - page.Height - textOffset) / 2;
        var selection = new Rectangle(x, y, Math.Max(page.Width, textSize.Width),
            page.Height + tp + textSize.Height);
        selection.Inflate(sp, sp);
        if (selected)
        {
            DrawSelectionBackplate(g, selection);
        }
        var pageRect = new Rectangle(x, y, page.Width, page.Height);
        DrawPageBody(g, pageRect, stacked, drawImage);

        using var brush = new SolidBrush(_scheme.ForegroundColor.ToSD());
        var labelRect = new RectangleF(x + page.Width / 2f, y + page.Height + tp, 0, textSize.Height);
        float maxLabelWidth = Math.Min(textSize.Width, cell.Width - 2 * tp);
        labelRect.Inflate(maxLabelWidth / 2, 0);
        labelRect.Width += 2;
        g.DrawString(label, font, brush, labelRect, PageNumberLabelFormat);
        return (pageRect, selection);
    }

    private void DrawPageBody(Graphics g, Rectangle page, bool stacked, Action<Graphics, Rectangle> drawImage)
    {
        if (stacked)
        {
            DrawStack(g, page);
        }
        DrawPageShadow(g, page);
        drawImage(g, page);
        // The page keeps its hairline whether or not it is selected: it is the edge of the sheet, not a
        // selection cue.
        using var borderPen = BorderPen();
        g.DrawRectangle(borderPen, page.X, page.Y, page.Width - 1, page.Height - 1);
    }

    private Pen BorderPen() => new(_scheme.PageBorderColor.ToSD(), 1);

    /// <summary>
    /// The accent-tinted backplate behind a selected page. Rounded, because it is a container -- the page
    /// image itself keeps square corners, since paper has square corners and rounding it would clip
    /// scanned content at the edges.
    /// </summary>
    public void DrawSelectionBackplate(Graphics g, Rectangle rect)
    {
        var oldSmoothing = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float radius = FluentShapes.CONTROL_CORNER_RADIUS * DpiScale;
        using (var path = FluentShapes.RoundedRect(rect, radius))
        using (var brush = new SolidBrush(_scheme.HighlightBackgroundColor.ToSD()))
        {
            g.FillPath(brush, path);
        }
        using (var path = FluentShapes.RoundedRect(rect, radius))
        using (var pen = new Pen(_scheme.HighlightBorderColor.ToSD(), Math.Max(1f, DpiScale)))
        {
            g.DrawPath(pen, path);
        }
        g.SmoothingMode = oldSmoothing;
    }

    /// <summary>
    /// A soft shadow under a page, so it reads as lying on the canvas rather than being cut out of it.
    /// GDI+ has no blur, so the softness comes from stacking a few outlines that each reach one pixel
    /// further out at a lower alpha.
    /// </summary>
    public void DrawPageShadow(Graphics g, Rectangle page)
    {
        var color = _scheme.PageShadowColor.ToSD();
        int depth = Math.Max(1, Px(PageShadowDepth));
        for (int i = 1; i <= depth; i++)
        {
            using var pen = new Pen(Color.FromArgb(Math.Max(1, color.A / i), color));
            g.DrawRectangle(pen, page.X - i, page.Y - i + 1, page.Width + 2 * i - 1, page.Height + 2 * i - 1);
        }
    }

    /// <summary>
    /// Two sheets showing behind a page that stands for a collapsed document, so the one tile reads as a
    /// stack rather than as a document that happens to have one page.
    /// </summary>
    public void DrawStack(Graphics g, Rectangle page)
    {
        int step = Math.Max(2, Px(3));
        using var fill = new SolidBrush(_scheme.BackgroundColor.ToSD());
        using var pen = BorderPen();
        for (int i = 2; i >= 1; i--)
        {
            var sheet = new Rectangle(page.X + i * step, page.Y + i * step, page.Width - 1, page.Height - 1);
            g.FillRectangle(fill, sheet);
            g.DrawRectangle(pen, sheet);
        }
    }

    /// <summary>
    /// Where a drop would put the pages: a bar on the side of the cell it lands on. Drawn by us rather
    /// than with a native insertion mark, which stops appearing as soon as the items are grouped.
    /// </summary>
    public void DrawDropBar(Graphics g, Rectangle cell, bool afterItem)
    {
        int width = Math.Max(2, Px(3));
        int inset = Px(8);
        var bar = new Rectangle(afterItem ? cell.Right - width : cell.Left, cell.Top + inset, width,
            Math.Max(1, cell.Height - 2 * inset));
        var oldSmoothing = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var path = FluentShapes.RoundedRect(bar, width / 2f))
        using (var brush = new SolidBrush(_scheme.AccentColor.ToSD()))
        {
            g.FillPath(brush, path);
        }
        g.SmoothingMode = oldSmoothing;
    }

    // ---------- headings ----------

    /// <summary>Where a heading's collapse mark goes: a square at the start of the band.</summary>
    public Rectangle CollapseMarkFor(Rectangle band)
    {
        int pad = Px(LeonardoTokens.Space.S);
        int size = Px(LeonardoTokens.Size.Icon);
        return new Rectangle(band.Left + pad, band.Top + (band.Height - size) / 2, size, size);
    }

    /// <summary>
    /// A heading: the collapse mark, the status as a shape (check, cross, exclamation mark) the way the
    /// document list shows it rather than a coloured dot -- a dot says nothing without colour vision or
    /// in a contrast theme -- the document's name, and a quieter line saying how many pages it has and
    /// where it stands. No rule under it: the band and the white space are the hierarchy, and a line per
    /// document drew a ledger across the canvas. The band's own background is the caller's.
    /// </summary>
    /// <param name="motion">The arrive marker's opacity and how much of the success colour the icon has.</param>
    /// <param name="rtl">Lays the heading out from the right edge, for a right-to-left language. The grid never
    /// asks for it: its native control draws left to right whatever the language.</param>
    public void DrawHeading(Graphics g, Rectangle band, ListViewSection section, Font titleFont, Font metaFont,
        (float ArriveBar, float Confirmation) motion, bool rtl = false)
    {
        Rectangle Flip(Rectangle r) => rtl ? new Rectangle(band.Left + band.Right - r.Right, r.Top, r.Width, r.Height) : r;
        var oldSmoothing = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        int pad = Px(LeonardoTokens.Space.S);
        int iconSize = Px(LeonardoTokens.Size.Icon);
        var mark = Flip(CollapseMarkFor(band));
        if (section.CanCollapse)
        {
            DrawCollapseMark(g, mark, section.Collapsed, rtl);
        }
        // The column is kept for a section that cannot collapse, so the icons and titles line up.
        var icon = Flip(new Rectangle(CollapseMarkFor(band).Right + pad / 2, band.Top + (band.Height - iconSize) / 2,
            iconSize, iconSize));
        var (arrive, confirmation) = motion;
        if (arrive > 0)
        {
            // Leonardo's arrive marker: a short accent bar at the start of the heading, in the gap before
            // the icon, fading out after the hold.
            int barWidth = Math.Max(2, Px(3));
            var bar = rtl
                ? new Rectangle(mark.Right + pad / 2, icon.Top, barWidth, iconSize)
                : new Rectangle(Math.Max(0, mark.Left - pad / 2 - barWidth), icon.Top, barWidth, iconSize);
            using var path = FluentShapes.RoundedRect(bar, barWidth / 2f);
            using var brush = new SolidBrush(Color.FromArgb((int) (arrive * 255), _scheme.AccentColor.ToSD()));
            g.FillPath(brush, path);
        }
        if (confirmation > 0 && section.IconName != null)
        {
            // Just filed: green for a moment, then the neutral the heading keeps. Not cached -- every
            // frame is a different colour, and the cache would keep all of them.
            var color = ColorScheme.Mix(section.Color,
                _scheme.GetSeverityColor(Notifications.NotificationSeverity.Success), confirmation);
            using var tinted = EtoPlatform.Current.IconProvider.GetIcon(section.IconName, DpiScale)?.Tint(color);
            if (tinted != null)
            {
                using var image = tinted.ToSD();
                g.DrawImage(image, icon);
            }
        }
        else if (GetSectionIcon(section) is { } image)
        {
            g.DrawImage(image, icon);
        }
        var titleSize = TextRenderer.MeasureText(section.Title, titleFont);
        int y = band.Top + (band.Height - titleSize.Height) / 2;
        if (rtl)
        {
            int titleX = icon.Left - pad - titleSize.Width;
            int metaWidth = TextRenderer.MeasureText(section.Meta, metaFont).Width;
            TextRenderer.DrawText(g, section.Title, titleFont, new Point(titleX, y), _scheme.ForegroundColor.ToSD());
            TextRenderer.DrawText(g, section.Meta, metaFont, new Point(titleX - pad - metaWidth, y),
                _scheme.TertiaryTextColor.ToSD());
        }
        else
        {
            int x = icon.Right + pad;
            TextRenderer.DrawText(g, section.Title, titleFont, new Point(x, y), _scheme.ForegroundColor.ToSD());
            TextRenderer.DrawText(g, section.Meta, metaFont, new Point(x + titleSize.Width + pad, y),
                _scheme.TertiaryTextColor.ToSD());
        }
        g.SmoothingMode = oldSmoothing;
    }

    /// <summary>
    /// The chevron that says whether a section is open: pointing down over pages that are shown, pointing
    /// at the heading's text when they are folded away behind the first one -- the way Explorer's own
    /// group headings draw it. Two strokes rather than an icon, because it is drawn at every scroll step
    /// for every heading and its colour follows the theme.
    /// </summary>
    private void DrawCollapseMark(Graphics g, Rectangle mark, bool collapsed, bool rtl)
    {
        float cx = mark.Left + mark.Width / 2f, cy = mark.Top + mark.Height / 2f;
        float arm = mark.Width / 4f, depth = mark.Width / 8f;
        using var pen = new Pen(_scheme.SecondaryTextColor.ToSD(), Math.Max(1f, 1.5f * DpiScale))
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
            LineJoin = LineJoin.Round
        };
        // Folded, it points at the heading's text: to the right, or to the left where the text reads from the right.
        float side = rtl ? -1 : 1;
        var points = collapsed
            ? new[]
            {
                new PointF(cx - side * depth, cy - arm), new PointF(cx + side * depth, cy),
                new PointF(cx - side * depth, cy + arm)
            }
            : new[] { new PointF(cx - arm, cy - depth), new PointF(cx, cy + depth), new PointF(cx + arm, cy - depth) };
        g.DrawLines(pen, points);
    }

    /// <summary>
    /// The tinted status icon for a section heading, cached because headings are painted on every scroll
    /// step and tinting allocates a bitmap.
    /// </summary>
    private Image? GetSectionIcon(ListViewSection section)
    {
        if (section.IconName == null)
        {
            return null;
        }
        var key = (section.IconName, section.Color, DpiScale);
        if (!_sectionIcons.TryGetValue(key, out var image))
        {
            image = EtoPlatform.Current.IconProvider.GetIcon(section.IconName, DpiScale)?.Tint(section.Color).ToSD();
            _sectionIcons[key] = image;
        }
        return image;
    }

    // ---------- the empty canvas ----------

    /// <summary>
    /// The empty state, drawn into the canvas's own background so it costs no window and therefore
    /// doesn't intercept the file drops that land in the middle of it.
    /// </summary>
    public void DrawEmptyState(Graphics g, Rectangle client, string iconName, string title, string hint,
        Font baseFont)
    {
        if (client.Width < 120 * DpiScale || client.Height < 120 * DpiScale)
        {
            // Too cramped to say anything useful; an elided heading is worse than nothing.
            return;
        }

        var oldSmoothing = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;

        int disc = Px(104);
        int icon = Px(48);
        int gap = Px(20);

        using var titleFont = new Font(baseFont.FontFamily, baseFont.Size * 4 / 3, FontStyle.Bold);
        using var hintFont = new Font(baseFont.FontFamily, baseFont.Size);
        var titleSize = g.MeasureString(title, titleFont);
        var hintSize = g.MeasureString(hint, hintFont);

        int blockHeight = disc + gap + (int) Math.Ceiling(titleSize.Height) + Px(6) +
                          (int) Math.Ceiling(hintSize.Height);
        int cx = client.Left + client.Width / 2;
        int top = client.Top + (client.Height - blockHeight) / 2;

        using (var discBrush = new SolidBrush(_scheme.AccentSubtleBackgroundColor.ToSD()))
        {
            g.FillEllipse(discBrush, cx - disc / 2, top, disc, disc);
        }

        if (GetEmptyStateGlyph(iconName) is { } glyph)
        {
            // Explicit size: the DrawImage overload without one scales by the image's embedded dpi.
            g.DrawImage(glyph, cx - icon / 2, top + (disc - icon) / 2, icon, icon);
        }

        int y = top + disc + gap;
        using (var titleBrush = new SolidBrush(_scheme.ForegroundColor.ToSD()))
        {
            g.DrawString(title, titleFont, titleBrush, cx - titleSize.Width / 2, y);
        }
        y += (int) Math.Ceiling(titleSize.Height) + Px(6);
        using (var hintBrush = new SolidBrush(_scheme.SecondaryTextColor.ToSD()))
        {
            g.DrawString(hint, hintFont, hintBrush, cx - hintSize.Width / 2, y);
        }

        g.SmoothingMode = oldSmoothing;
    }

    /// <summary>
    /// The empty state's glyph, tinted for the accent rather than the window foreground the icon provider
    /// applies. Cached because the empty canvas repaints on every resize and scroll, and tinting walks
    /// every pixel.
    /// </summary>
    private Image? GetEmptyStateGlyph(string iconName)
    {
        if (_emptyStateGlyph == null || _emptyStateGlyphScale != DpiScale)
        {
            _emptyStateGlyph?.Dispose();
            _emptyStateGlyph = EtoPlatform.Current.IconProvider.GetIcon(iconName, DpiScale);
            _emptyStateGlyph?.Tint(_scheme.AccentColor);
            _emptyStateGlyphScale = DpiScale;
        }
        return _emptyStateGlyph?.ToSD();
    }

    public void Dispose()
    {
        _emptyStateGlyph?.Dispose();
        _emptyStateGlyph = null;
        _sectionIcons.Clear();
    }
}
