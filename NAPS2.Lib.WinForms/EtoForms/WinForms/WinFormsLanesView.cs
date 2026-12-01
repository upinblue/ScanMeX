using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Eto.WinForms;
using Eto.WinForms.Forms.Menu;
using NAPS2.EtoForms.Widgets;
using NAPS2.WinForms;
using ContextMenu = Eto.Forms.ContextMenu;
using Lane = NAPS2.EtoForms.Widgets.LaneLayout.Lane;

namespace NAPS2.EtoForms.WinForms;

/// <summary>
/// The page canvas as lanes: every section is one row of pages that scrolls sideways on its
/// own, and the rows are stacked. The counterpart to <see cref="WinFormsListView{T}"/>, which wraps the
/// pages of a section into a grid.
/// </summary>
/// <remarks>
/// A canvas of its own rather than a mode of the list view, because a grouped comctl32 list view never
/// scrolls horizontally: <c>Alignment = Left</c> only changes the fill order inside a group, and items
/// past the right edge are cut off. Everything the native control gave for free is therefore done by
/// hand, in three places: <see cref="LaneLayout"/> says where everything is and what a point means,
/// <see cref="LanesAutomation"/> is what a screen reader sees, and this class draws and takes the
/// input. How a page and a heading look is <see cref="PageCanvasPainter"/>'s, shared with the grid.
/// </remarks>
public class WinFormsLanesView<T> : IListView<T>, ILanesAutomationHost where T : notnull
{
    private readonly PageCanvasPainter _painter;
    private readonly Canvas _canvas;
    private readonly VScrollBar _vbar;
    private readonly Eto.Forms.Control _etoControl;
    private readonly ListViewBehavior<T> _behavior;
    private readonly LanesAutomation _automation;
    private readonly System.Windows.Forms.Timer _dragScrollTimer = new() { Interval = 30 };

    private readonly List<T> _items = [];
    private readonly List<Image> _images = [];
    private readonly Dictionary<T, int> _indexOfItem = new();
    private Size[] _pageSizes = [];
    private IReadOnlyList<ListViewSection> _sections = [];
    private LaneLayout _layout;

    private ListSelection<T> _selection = ListSelection.Empty<T>();
    private int _focusIndex = -1;
    private int _anchorIndex = -1;
    private bool _focusCues;

    private ContextMenu? _contextMenu;
    private Eto.Drawing.Size _imageSize = new(48, 48);
    private float _dpiScale = 1f;
    private Func<Guid, (float ArriveBar, float Confirmation)>? _sectionMotion;

    // Measures that the drawing shares with the layout, in device pixels.
    private int _cellPad;
    private int _imageBoxW;
    private int _imageBoxH;
    private int _labelHeight;
    private bool _layoutPageNumbers;
    private bool _wasWrapped;

    // Pointer state.
    private Point _mouseDown;
    private int _mouseDownItem = -1;
    private bool _collapseSelectionOnMouseUp;
    private Point? _bandStart; // x in client coordinates, y in content coordinates
    private Point _bandEnd;
    private ListSelection<T>? _bandBase;
    private Lane? _thumbDragLane;
    private int _thumbDragStartX;
    private int _thumbDragStartScroll;

    // Drop state.
    private int _dropIndex = -1;
    private bool _dropAfterItem;
    private Point _lastDragPoint;

    public WinFormsLanesView(ListViewBehavior<T> behavior)
    {
        _behavior = behavior;
        _painter = new PageCanvasPainter(behavior.ColorScheme);
        _layout = LaneLayout.Build([], 0, _ => 1, new LaneLayout.Metrics(0, 1, 0, 0, 0));
        _automation = new LanesAutomation(this);
        _canvas = new Canvas(this) { AllowDrop = behavior.AllowDragDrop, TabStop = true };
        _vbar = new VScrollBar { Dock = System.Windows.Forms.DockStyle.Right, Visible = false, TabStop = false };
        _vbar.ValueChanged += (_, _) =>
        {
            if (_layout.SetScrollY(_vbar.Value))
            {
                _canvas.Invalidate();
            }
        };
        _canvas.Controls.Add(_vbar);
        _dragScrollTimer.Tick += (_, _) => DragScrollTick();
        _etoControl = Eto.Forms.WinFormsHelpers.ToEto(_canvas);
        EtoPlatform.Current.AttachDpiDependency(_etoControl, scale =>
        {
            _dpiScale = scale;
            _painter.DpiScale = scale;
            Relayout();
        });
    }

    // ---------- IListView ----------

    public Eto.Forms.Control Control => _etoControl;

    public Control NativeControl => _canvas;

    public event EventHandler? SelectionChanged;
    public event EventHandler? ItemClicked;
    public event EventHandler<DropEventArgs>? Drop;
    public event EventHandler<int>? SectionClicked;
    public event EventHandler<int>? SectionToggled;

    public ContextMenu? ContextMenu
    {
        get => _contextMenu;
        set
        {
            _contextMenu = value;
            _canvas.ContextMenuStrip = (_contextMenu?.Handler as ContextMenuHandler)?.Control;
        }
    }

    public Eto.Drawing.Size ImageSize
    {
        get => _imageSize;
        set
        {
            _imageSize = value;
            Relayout();
        }
    }

    public ListSelection<T> Selection
    {
        get => _selection;
        set
        {
            if (_selection == value)
            {
                return;
            }
            _selection = value ?? throw new ArgumentNullException(nameof(value));
            _canvas.Invalidate();
            SelectionChanged?.Invoke(this, EventArgs.Empty);
            _automation.SelectionChanged();
        }
    }

    public void SetSectionMotion(Func<Guid, (float ArriveBar, float Confirmation)>? motion) =>
        _sectionMotion = motion;

    public void InvalidateSections()
    {
        foreach (var lane in _layout.VisibleLanes())
        {
            if (lane.Section != null)
            {
                _canvas.Invalidate(Dev(_layout.HeaderRect(lane)));
            }
        }
    }

    public void SetItems(IEnumerable<T> items)
    {
        ClearImages();
        _items.Clear();
        foreach (var item in items)
        {
            _items.Add(item);
            _images.Add(_behavior.GetImage(this, item).ToSD());
        }
        Relayout();
    }

    public void SetSections(IReadOnlyList<ListViewSection> sections)
    {
        if (_sections.SequenceEqual(sections))
        {
            return;
        }
        _sections = sections.ToList();
        Relayout();
    }

    public void ApplyDiffs(ListViewDiffs<T> diffs)
    {
        var before = _items.ToList();
        if (!diffs.AppendOperations.Any() && !diffs.ReplaceOperations.Any() &&
            diffs.TrimOperations.Any(x => x.Count == _items.Count))
        {
            ClearImages();
            _items.Clear();
        }
        else
        {
            foreach (var append in diffs.AppendOperations)
            {
                _items.Add(append.Item);
                _images.Add(_behavior.GetImage(this, append.Item).ToSD());
            }
            foreach (var replace in diffs.ReplaceOperations)
            {
                _items[replace.Index] = replace.Item;
                _images[replace.Index].Dispose();
                _images[replace.Index] = _behavior.GetImage(this, replace.Item).ToSD();
            }
            foreach (var trim in diffs.TrimOperations)
            {
                for (int i = 0; i < trim.Count; i++)
                {
                    _images[^1].Dispose();
                    _images.RemoveAt(_images.Count - 1);
                    _items.RemoveAt(_items.Count - 1);
                }
            }
        }
        Relayout();
        // Same pages in a different order: a move. The grid brings the selection back into view then,
        // and so does this.
        if (before.Count == _items.Count && !before.SequenceEqual(_items) &&
            new HashSet<T>(before).SetEquals(_items))
        {
            ScrollToSelection();
        }
    }

    public void RegenerateImages()
    {
        var images = _items.Select(x => _behavior.GetImage(this, x).ToSD()).ToList();
        ClearImages();
        _images.AddRange(images);
        Relayout();
    }

    public void ScrollTo(int index) => EnsureVisible(index);

    public (int First, int Last) GetVisibleRange()
    {
        int first = -1, last = -1;
        foreach (var lane in _layout.VisibleLanes())
        {
            var (from, end) = _layout.VisibleCells(lane);
            if (end <= from)
            {
                continue;
            }
            if (first < 0)
            {
                first = lane.Start + from;
            }
            last = lane.Start + end - 1;
        }
        return (first, last);
    }

    private void ScrollToSelection()
    {
        int first = FirstSelectedIndex();
        if (first >= 0)
        {
            EnsureVisible(first);
        }
    }

    /// <summary>
    /// Each visible page at exactly the size it is drawn, premultiplied: GDI+ then copies it instead of
    /// resampling it on every repaint, which is most of what a frame of scrolling costs. Emptied by
    /// every relayout and capped, so it never holds more than a few screens of pages.
    /// </summary>
    private readonly Dictionary<int, Bitmap> _drawCache = new();
    private const int DrawCacheLimit = 300;

    private Bitmap DrawnImage(int index, Size size)
    {
        if (_drawCache.TryGetValue(index, out var cached) && cached.Size == size)
        {
            return cached;
        }
        if (_drawCache.Count >= DrawCacheLimit)
        {
            ClearDrawCache();
        }
        var bitmap = new Bitmap(size.Width, size.Height, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
        using (var g = Graphics.FromImage(bitmap))
        {
            g.DrawImage(_images[index], new Rectangle(Point.Empty, size));
        }
        _drawCache[index] = bitmap;
        return bitmap;
    }

    private void ClearDrawCache()
    {
        foreach (var bitmap in _drawCache.Values)
        {
            bitmap.Dispose();
        }
        _drawCache.Clear();
    }

    private void ClearImages()
    {
        ClearDrawCache();
        foreach (var image in _images)
        {
            image.Dispose();
        }
        _images.Clear();
    }

    // ---------- layout ----------

    private int Px(float epx) => _painter.Px(epx);

    private string LabelFor(int index) => PageCanvasPainter.PageLabel(
        index < _layout.ItemCount ? _layout.LaneOf(index).Section : null, index, _items.Count);

    /// <summary>The size a page is drawn at -- the grid's rules, which are the painter's.</summary>
    private Size MeasurePage(Image image) =>
        PageCanvasPainter.MeasurePage(image.Width, image.Height, _imageBoxW, _imageBoxH, _labelHeight);

    /// <summary>
    /// Works out every lane's place. Runs after any change to the items, the sections, the page size or
    /// the scale; resizing the window only changes how far the lanes can scroll.
    /// </summary>
    private void Relayout()
    {
        var font = _canvas.Font;
        ClearDrawCache();
        _labelSizes.Clear();
        _layoutPageNumbers = _behavior.ShowPageNumbers;
        _imageBoxW = Px(_imageSize.Width);
        _imageBoxH = Px(_imageSize.Height);
        _labelHeight = _painter.LabelOffset(font, _layoutPageNumbers);
        _cellPad = Px(LeonardoTokens.Space.S);
        var metrics = new LaneLayout.Metrics(
            HeaderHeight: Math.Max(Px(LeonardoTokens.Size.Icon), font.Height) + 2 * Px(LeonardoTokens.Space.S),
            CellHeight: _imageBoxH + 2 * _cellPad,
            // The scroll bar's whole hit area; what is drawn in it is a few pixels.
            StripHeight: Px(LeonardoTokens.Space.M),
            LaneGap: Px(LeonardoTokens.Space.S),
            Margin: Px(LeonardoTokens.Space.S),
            // Room to scroll the last lane clear of the buttons laid over the bottom of the canvas.
            BottomMargin: Px(LeonardoTokens.Space.XL));

        _pageSizes = _images.Select(MeasurePage).ToArray();
        _indexOfItem.Clear();
        for (int i = 0; i < _items.Count; i++)
        {
            _indexOfItem.TryAdd(_items[i], i);
        }
        // A page number must fit under the narrowest page.
        int minCell = _layoutPageNumbers ? _labelHeight * 3 : 0;
        _layout = LaneLayout.Build(_sections, _items.Count,
            i => Math.Max(_pageSizes[i].Width, minCell) + 2 * _cellPad, metrics, _layout);
        if (_layout.IsWrapped != _wasWrapped)
        {
            _wasWrapped = _layout.IsWrapped;
            ScanConsole.App(_wasWrapped
                ? $"The canvas holds {_items.Count} page(s) that belong to no document, so there is no row for them to be: they wrap into rows that fit the window."
                : "The canvas has documents to show again; each is one row.");
        }
        foreach (var section in _layout.Truncated)
        {
            // The same guard, and the same sentence, as the grid's.
            ScanConsole.App(
                $"The canvas holds {_items.Count} page(s) but was asked to head " +
                $"{section.StartIndex + section.Count} of them as '{section.Title}'.");
        }
        _focusIndex = Math.Min(_focusIndex, _items.Count - 1);
        _anchorIndex = Math.Min(_anchorIndex, _items.Count - 1);
        UpdateViewport();
        _canvas.Invalidate();
        _automation.StructureChanged();
    }

    /// <summary>Tells the layout how much room there is, which decides whether the scroll bar shows.</summary>
    private void UpdateViewport()
    {
        var client = _canvas.ClientSize;
        _vbar.Dock = IsRtl ? System.Windows.Forms.DockStyle.Left : System.Windows.Forms.DockStyle.Right;
        bool reflowed = false;
        // Whether the bar shows decides the width, which decides how wrapped rows break, which decides
        // whether the bar shows: settled in a pass or two, and three is the most it has ever taken.
        for (int pass = 0; pass < 3; pass++)
        {
            bool needBar = _layout.ContentHeight > client.Height;
            if (_vbar.Visible != needBar)
            {
                _vbar.Visible = needBar;
            }
            reflowed |= _layout.SetViewport(client.Width - (needBar ? _vbar.Width : 0), client.Height);
            if ((_layout.ContentHeight > client.Height) == needBar)
            {
                break;
            }
        }
        SyncScrollBar();
        if (reflowed)
        {
            _canvas.Invalidate();
            _automation.StructureChanged();
        }
    }

    private void SyncScrollBar()
    {
        if (!_vbar.Visible)
        {
            return;
        }
        _vbar.Minimum = 0;
        _vbar.Maximum = Math.Max(0, _layout.ContentHeight - 1);
        _vbar.LargeChange = _layout.ViewHeight;
        _vbar.SmallChange = Math.Max(1, _layout.ViewHeight / 12);
        if (_vbar.Value != _layout.ScrollY)
        {
            _vbar.Value = _layout.ScrollY;
        }
    }

    private void ScrollYTo(int value)
    {
        if (_layout.SetScrollY(value))
        {
            SyncScrollBar();
            _canvas.Invalidate();
        }
    }

    private void ScrollXTo(Lane lane, int value)
    {
        if (_layout.SetScrollX(lane, value))
        {
            var rect = Dev(_layout.LaneRect(lane));
            _canvas.Invalidate(new Rectangle(0, rect.Top, _canvas.ClientSize.Width, rect.Height));
        }
    }

    private void EnsureVisible(int index)
    {
        if (_layout.EnsureVisible(index))
        {
            SyncScrollBar();
            _canvas.Invalidate();
        }
    }

    // ---------- the scroll bar of a lane ----------
    //
    // A lane's scroll bar is drawn, not a window per lane. It is the pattern of the Windows 11 list views
    // -- a hairline at rest that thickens, with its track, when the pointer is over it -- and the cost of
    // a native HScrollBar per visible lane is too high for what it gives: a classic comctl32 bar that
    // matches nothing else on the canvas (the same reason FluentProgressBar is drawn), a child window
    // that has to be moved on every vertical scroll step and lags behind the painting, and a second
    // UI Automation element for what the lane's own Scroll pattern already says. The strip it lives in is
    // the whole hit area, so the thumb is easy to take hold of although only a few pixels are drawn.

    private const int ThumbRest = 3;
    private const int ThumbActive = 6;

    private string? _hoverKey;

    private bool ThumbIsActive(Lane lane) => _thumbDragLane == lane || _hoverKey == lane.Key;

    /// <summary>The lane's thumb in logical coordinates, as thick as it is drawn right now.</summary>
    private Eto.Drawing.Rectangle? ThumbRect(Lane lane) =>
        _layout.Thumb(lane, Math.Max(2, Px(ThumbIsActive(lane) ? ThumbActive : ThumbRest)), Px(32));

    private void SetHover(Lane? lane)
    {
        var key = lane?.Key;
        if (key == _hoverKey)
        {
            return;
        }
        var old = _hoverKey == null ? null : _layout.Lanes.FirstOrDefault(x => x.Key == _hoverKey);
        _hoverKey = key;
        foreach (var changed in new[] { old, lane })
        {
            if (changed != null)
            {
                _canvas.Invalidate(Dev(_layout.StripRect(changed)));
            }
        }
    }

    /// <summary>The lane whose scroll strip the point is in, if that lane scrolls at all.</summary>
    private Lane? ScrollStripAt(Point logical)
    {
        var lane = _layout.LaneAt(logical.Y, false);
        return lane != null && _layout.StripRect(lane).Contains(logical.X, logical.Y) &&
               _layout.MaxScrollX(lane) > 0
            ? lane
            : null;
    }

    private void DrawScrollBar(Graphics g, Lane lane)
    {
        if (ThumbRect(lane) is not { } logical)
        {
            return;
        }
        var scheme = _behavior.ColorScheme;
        var thumb = Dev(logical);
        var old = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        bool dragging = _thumbDragLane == lane;
        if (ThumbIsActive(lane))
        {
            var strip = Dev(_layout.StripRect(lane));
            var track = new Rectangle(strip.Left + _cellPad, thumb.Top, Math.Max(1, strip.Width - 2 * _cellPad),
                thumb.Height);
            using var trackPath = FluentShapes.RoundedRect(track, track.Height / 2f);
            using var trackBrush = new SolidBrush(scheme.SubtleHoverColor.ToSD());
            g.FillPath(trackBrush, trackPath);
        }
        using var path = FluentShapes.RoundedRect(thumb, thumb.Height / 2f);
        using var brush = new SolidBrush((dragging ? scheme.ForegroundColor
            : ThumbIsActive(lane) ? scheme.SecondaryTextColor
            : scheme.TertiaryTextColor).ToSD());
        g.FillPath(brush, path);
        g.SmoothingMode = old;
    }

    /// <summary>
    /// Says that a lane goes on past the edge of the view: the pages fade into the canvas on the side
    /// there is more. Without it a page cut in half by the edge looks like the end of the row, and the
    /// scroll bar a few pixels below is the only hint there is more.
    /// </summary>
    private void DrawEdgeFades(Graphics g, Lane lane)
    {
        int max = _layout.MaxScrollX(lane);
        if (max <= 0)
        {
            return;
        }
        var row = _layout.RowRect(lane);
        int width = Math.Min(Px(LeonardoTokens.Space.L), row.Width / 4);
        var canvas = (_behavior.UseCanvasBackground ? _behavior.ColorScheme.CanvasColor
            : _behavior.ColorScheme.BackgroundColor).ToSD();
        if (lane.ScrollX > 0)
        {
            DrawFade(g, Dev(new Eto.Drawing.Rectangle(row.Left, row.Top, width, row.Height)), canvas, IsRtl);
        }
        if (lane.ScrollX < max)
        {
            DrawFade(g, Dev(new Eto.Drawing.Rectangle(row.Right - width, row.Top, width, row.Height)), canvas, !IsRtl);
        }
    }

    private static void DrawFade(Graphics g, Rectangle rect, Color canvas, bool opaqueOnTheRight)
    {
        if (rect.Width <= 0 || rect.Height <= 0)
        {
            return;
        }
        // leonardo-check: ignore LEO001 the canvas colour from ColorScheme at two opacities, not a colour of its own
        var solid = Color.FromArgb(235, canvas);
        // leonardo-check: ignore LEO001 the same canvas colour, fully transparent
        var clear = Color.FromArgb(0, canvas);
        using var brush = new LinearGradientBrush(rect, opaqueOnTheRight ? clear : solid,
            opaqueOnTheRight ? solid : clear, LinearGradientMode.Horizontal);
        g.FillRectangle(brush, rect);
    }

    // ---------- right to left ----------
    //
    // The layout works in logical coordinates, from the start of a lane to its end, and knows nothing of
    // the direction of the language. Everything that crosses between it and the screen goes through here:
    // what is drawn and what is reported to assistive technology is mirrored, and what the pointer says is
    // mirrored back before it is asked about. The form is right to left when the culture is, as for the grid.

    private bool IsRtl => _canvas.RightToLeft == RightToLeft.Yes;

    private Point Logical(Point device) =>
        new(IsRtl ? LaneLayout.MirrorX(device.X, _canvas.ClientSize.Width) : device.X, device.Y);

    private Rectangle Dev(Eto.Drawing.Rectangle logical) =>
        (IsRtl ? LaneLayout.Mirror(logical, _canvas.ClientSize.Width) : logical).ToSD();

    // ---------- drawing ----------

    private int _lastPaintedItems;
    private readonly Dictionary<string, Size> _labelSizes = new();

    private void Paint(PaintEventArgs e)
    {
        if (_behavior.ShowPageNumbers != _layoutPageNumbers)
        {
            // The setting is read at paint time by the grid; here it changes the layout.
            Relayout();
        }
        var g = e.Graphics;
        var scheme = _behavior.ColorScheme;
        g.Clear(_behavior.UseCanvasBackground ? scheme.CanvasColor.ToSD() : scheme.BackgroundColor.ToSD());
        _lastPaintedItems = 0;
        if (_items.Count == 0)
        {
            DrawEmptyState(g);
            return;
        }
        using var titleFont = new Font(_canvas.Font, FontStyle.Bold);
        foreach (var lane in _layout.VisibleLanes())
        {
            if (lane.Section != null && e.ClipRectangle.IntersectsWith(Dev(_layout.HeaderRect(lane))))
            {
                DrawHeader(g, lane, titleFont);
            }
            var row = Dev(_layout.RowRect(lane));
            if (e.ClipRectangle.IntersectsWith(row))
            {
                var state = g.Save();
                g.SetClip(row, CombineMode.Intersect);
                var (first, end) = _layout.VisibleCells(lane);
                for (int k = first; k < end; k++)
                {
                    int index = lane.Start + k;
                    DrawItem(g, lane, index, Dev(_layout.CellRect(index)));
                    _lastPaintedItems++;
                }
                DrawEdgeFades(g, lane);
                g.Restore(state);
            }
            if (e.ClipRectangle.IntersectsWith(Dev(_layout.StripRect(lane))))
            {
                DrawScrollBar(g, lane);
            }
        }
        DrawDropIndicator(g);
        DrawBand(g);
    }

    private void DrawItem(Graphics g, Lane lane, int index, Rectangle cell)
    {
        string? label = _layoutPageNumbers ? LabelFor(index) : null;
        var (_, backplate) = _painter.DrawPage(g, cell, _pageSizes[index], label, _canvas.Font,
            _selection.Contains(_items[index]), lane.Section is { Collapsed: true }, (surface, rect) =>
            {
                var drawn = DrawnImage(index, rect.Size);
                // The overload without a size scales by the bitmap's resolution against the surface's.
                drawn.SetResolution(surface.DpiX, surface.DpiY);
                surface.DrawImageUnscaled(drawn, rect.X, rect.Y);
            });
        if (index == _focusIndex && _focusCues && _canvas.Focused)
        {
            // Drawn by the system so it follows the contrast theme; the grid gets this from comctl32.
            var focus = backplate;
            focus.Inflate(2, 2);
            ControlPaint.DrawFocusRectangle(g, focus, _behavior.ColorScheme.ForegroundColor.ToSD(),
                _behavior.ColorScheme.CanvasColor.ToSD());
        }
    }

    private void DrawHeader(Graphics g, Lane lane, Font titleFont)
    {
        var section = lane.Section!;
        var motion = section.DocumentId is { } id && _sectionMotion != null ? _sectionMotion(id) : (0f, 0f);
        _painter.DrawHeading(g, Dev(_layout.HeaderRect(lane)), section, titleFont, _canvas.Font, motion, IsRtl);
    }

    private Rectangle CollapseMarkFor(Rectangle band) => _painter.CollapseMarkFor(band);

    private void DrawDropIndicator(Graphics g)
    {
        if (_dropIndex < 0 || _dropIndex >= _layout.ItemCount)
        {
            return;
        }
        // "After" is the far side of the page in reading order, which is the left of it when the language reads right to left.
        _painter.DrawDropBar(g, Dev(_layout.CellRect(_dropIndex)), _dropAfterItem != IsRtl);
    }

    private Rectangle? BandRect()
    {
        if (_bandStart is not { } start)
        {
            return null;
        }
        int y1 = start.Y - _layout.ScrollY, y2 = _bandEnd.Y - _layout.ScrollY;
        return Rectangle.FromLTRB(Math.Min(start.X, _bandEnd.X), Math.Min(y1, y2), Math.Max(start.X, _bandEnd.X),
            Math.Max(y1, y2));
    }

    private void DrawBand(Graphics g)
    {
        if (BandRect() is not { Width: > 1, Height: > 1 } band)
        {
            return;
        }
        // An outline only: a translucent fill would be a colour of this view's own making, and what
        // the band has caught already shows as selected.
        using var pen = new Pen(_behavior.ColorScheme.HighlightBorderColor.ToSD());
        band = Dev(band.ToEto());
        g.DrawRectangle(pen, band.X, band.Y, band.Width - 1, band.Height - 1);
    }

    private void DrawEmptyState(Graphics g)
    {
        if (_behavior.EmptyState is { } info)
        {
            _painter.DrawEmptyState(g, _canvas.ClientRectangle, info.IconName, info.Title, info.Hint, _canvas.Font);
        }
    }

    // ---------- selection ----------

    private bool IsSelected(int index) => _selection.Contains(_items[index]);

    private void SelectIndices(IEnumerable<int> indices) =>
        Selection = ListSelection.From(indices.Select(i => _items[i]));

    private void SelectRange(int from, int to)
    {
        int lo = Math.Min(from, to), hi = Math.Max(from, to);
        SelectIndices(Enumerable.Range(lo, hi - lo + 1));
    }

    private void ToggleSelected(int index) =>
        SelectIndices(Enumerable.Range(0, _items.Count).Where(i => IsSelected(i) != (i == index)).ToList());

    private void SetFocusIndex(int index)
    {
        if (_focusIndex == index)
        {
            return;
        }
        _focusIndex = index;
        _canvas.Invalidate();
        _automation.FocusChanged(index);
    }

    private int FirstSelectedIndex()
    {
        for (int i = 0; i < _items.Count; i++)
        {
            if (IsSelected(i))
            {
                return i;
            }
        }
        return -1;
    }

    private void MouseDown(MouseEventArgs e)
    {
        _canvas.Focus();
        _focusCues = false;
        var device = e.Location;
        var p = Logical(device);
        if (e.Button == MouseButtons.Left && ScrollStripAt(p) is { } strip && ThumbRect(strip) is { } thumb)
        {
            if (p.X >= thumb.Left && p.X <= thumb.Right)
            {
                _thumbDragLane = strip;
                _thumbDragStartX = p.X;
                _thumbDragStartScroll = strip.ScrollX;
                _canvas.Invalidate(Dev(_layout.StripRect(strip)));
            }
            else
            {
                // A click in the track pages the lane, as a native scroll bar does.
                ScrollXTo(strip, strip.ScrollX + (p.X < thumb.Left ? -1 : 1) * _layout.ViewWidth * 3 / 4);
            }
            return;
        }
        if (_layout.HeaderAt(p.X, p.Y) is { } heading)
        {
            var mark = CollapseMarkFor(Dev(_layout.HeaderRect(heading)));
            if (heading.Section!.CanCollapse && (IsRtl ? device.X >= mark.Left - Px(LeonardoTokens.Space.XS) : device.X <= mark.Right + Px(LeonardoTokens.Space.XS)))
            {
                SectionToggled?.Invoke(this, heading.SectionIndex);
            }
            else
            {
                SectionClicked?.Invoke(this, heading.SectionIndex);
            }
            return;
        }
        int item = _layout.ItemAt(p.X, p.Y);
        bool ctrl = (System.Windows.Forms.Control.ModifierKeys & Keys.Control) != 0 && _behavior.MultiSelect;
        bool shift = (System.Windows.Forms.Control.ModifierKeys & Keys.Shift) != 0 && _behavior.MultiSelect;
        if (e.Button == MouseButtons.Right)
        {
            if (item == -1)
            {
                SelectIndices([]);
            }
            else if (!IsSelected(item))
            {
                SelectIndices([item]);
                _anchorIndex = item;
            }
            if (item != -1)
            {
                SetFocusIndex(item);
            }
            return;
        }
        if (e.Button != MouseButtons.Left)
        {
            return;
        }
        _mouseDown = p;
        if (item == -1)
        {
            if (_behavior.MultiSelect)
            {
                _bandBase = ctrl ? _selection : ListSelection.Empty<T>();
                _bandStart = new Point(p.X, p.Y + _layout.ScrollY);
                _bandEnd = _bandStart.Value;
            }
            if (!ctrl)
            {
                SelectIndices([]);
            }
            return;
        }
        _mouseDownItem = item;
        if (ctrl)
        {
            ToggleSelected(item);
            _anchorIndex = item;
        }
        else if (shift)
        {
            SelectRange(_anchorIndex < 0 ? item : _anchorIndex, item);
        }
        else if (IsSelected(item))
        {
            // Might be the start of a drag of everything selected; settled on mouse up.
            _collapseSelectionOnMouseUp = true;
            _anchorIndex = item;
        }
        else
        {
            SelectIndices([item]);
            _anchorIndex = item;
        }
        SetFocusIndex(item);
    }

    private void MouseMove(MouseEventArgs e)
    {
        var p = Logical(e.Location);
        if (_thumbDragLane is { } dragLane)
        {
            ScrollXTo(dragLane, _layout.ScrollForThumbDrag(dragLane, _thumbDragStartScroll, p.X - _thumbDragStartX,
                Px(32)));
            return;
        }
        if (_bandStart != null)
        {
            _bandEnd = new Point(p.X, p.Y + _layout.ScrollY);
            var band = BandRect()!.Value;
            var hit = new List<T>();
            foreach (var lane in _layout.VisibleLanes())
            {
                if (!_layout.RowRect(lane).ToSD().IntersectsWith(band))
                {
                    continue;
                }
                var (first, end) = _layout.VisibleCells(lane);
                for (int k = first; k < end; k++)
                {
                    var cell = _layout.CellRect(lane.Start + k).ToSD();
                    cell.Inflate(-_cellPad, -_cellPad);
                    if (cell.IntersectsWith(band))
                    {
                        hit.Add(_items[lane.Start + k]);
                    }
                }
            }
            Selection = ListSelection.From(_bandBase!.Where(x => !hit.Contains(x)).Concat(hit));
            _canvas.Invalidate();
            return;
        }
        if (_mouseDownItem != -1 && e.Button == MouseButtons.Left && _behavior.AllowDragDrop)
        {
            // The system's drag size is four pixels whatever the scale, which on a 200 % screen is a
            // twitch of the hand: a click that moves two device pixels would move the selected pages.
            int slack = Math.Max(SystemInformation.DragSize.Width / 2, Px(4));
            if (Math.Abs(p.X - _mouseDown.X) > slack || Math.Abs(p.Y - _mouseDown.Y) > slack)
            {
                _mouseDownItem = -1;
                _collapseSelectionOnMouseUp = false;
                if (_selection.Count > 0)
                {
                    var data = new DataObject();
                    data.SetData(_behavior.CustomDragDataType, _behavior.SerializeCustomDragData(_selection.ToArray()));
                    _canvas.DoDragDrop(data, DragDropEffects.Move | DragDropEffects.Copy);
                    StopDrag();
                }
            }
            return;
        }
        SetHover(ScrollStripAt(p));
        if (_behavior.UseHandCursor)
        {
            _canvas.Cursor = _layout.ItemAt(p.X, p.Y) == -1 ? Cursors.Default : Cursors.Hand;
        }
    }

    private void MouseUp(MouseEventArgs e)
    {
        if (_collapseSelectionOnMouseUp && _mouseDownItem != -1 && _mouseDownItem < _items.Count)
        {
            SelectIndices([_mouseDownItem]);
        }
        _collapseSelectionOnMouseUp = false;
        _mouseDownItem = -1;
        if (_thumbDragLane is { } dragged)
        {
            _thumbDragLane = null;
            _canvas.Invalidate(Dev(_layout.StripRect(dragged)));
            SetHover(ScrollStripAt(Logical(e.Location)));
        }
        if (_bandStart != null)
        {
            _bandStart = null;
            _bandBase = null;
            _canvas.Invalidate();
        }
    }

    private void MouseDoubleClick(MouseEventArgs e)
    {
        var p = Logical(e.Location);
        if (e.Button == MouseButtons.Left && _layout.ItemAt(p.X, p.Y) != -1)
        {
            ItemClicked?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>
    /// The wheel: vertically the canvas, and sideways -- with Shift, or a horizontal wheel or the sideways
    /// part of a touchpad pan -- the lane under the pointer. A precision touchpad reports many small
    /// deltas rather than 120 to a notch, so nothing here assumes whole notches.
    /// </summary>
    private void MouseWheel(MouseEventArgs e, bool horizontal)
    {
        if (e is HandledMouseEventArgs { Handled: true })
        {
            return; // Ctrl+wheel is the window's zoom.
        }
        int step = Math.Max(1, _layout.ViewHeight / 8);
        if (horizontal || (System.Windows.Forms.Control.ModifierKeys & Keys.Shift) != 0)
        {
            if (_layout.LaneAt(e.Y, true) is { } lane)
            {
                // A horizontal wheel reports right as positive, and right is towards the start of a lane
                // in a right-to-left language; Shift+wheel reports down as negative, whichever way it reads.
                int delta = horizontal ? (IsRtl ? -e.Delta : e.Delta) : -e.Delta;
                ScrollXTo(lane, lane.ScrollX + delta * step / 120);
            }
        }
        else
        {
            ScrollYTo(_layout.ScrollY - e.Delta * step / 120);
        }
    }

    // ---------- touch ----------
    //
    // Windows pans a window by touch only up and down unless it is asked otherwise, and a sideways swipe
    // is handed on as a mouse drag -- which on this canvas picks up the page under the finger and drops
    // it somewhere else, possibly in another document. The canvas therefore asks for single-finger pans
    // in both directions and follows them itself. A tap and press-and-hold still arrive as a click and a
    // right click, which the gesture engine makes of them as before.

    private LaneLayout.Pan? _pan;
    private Point _panStart;

    private void GesturePan(Point screen, bool begin)
    {
        var device = _canvas.PointToClient(screen);
        if (begin || _pan == null)
        {
            _pan = _layout.BeginPan(device.Y);
            _panStart = device;
            return;
        }
        // Towards the end of a lane is to the left when the language reads right to left.
        int dx = (device.X - _panStart.X) * (IsRtl ? -1 : 1);
        if (_layout.MovePan(_pan, dx, device.Y - _panStart.Y, Px(8)))
        {
            SyncScrollBar();
            _canvas.Invalidate();
        }
    }

    private void EndPan() => _pan = null;

    private void KeyDown(KeyEventArgs e)
    {
        if (e.Handled || _items.Count == 0)
        {
            return;
        }
        int focus = _focusIndex >= 0 ? _focusIndex : FirstSelectedIndex();
        int target;
        switch (e.KeyCode)
        {
            case Keys.Left:
            case Keys.Right:
                // Towards the start of the lane is to the right in a right-to-left language.
                int step = (e.KeyCode == Keys.Right) != IsRtl ? 1 : -1;
                target = focus < 0 ? 0 : Math.Clamp(focus + step, 0, _items.Count - 1);
                break;
            case Keys.Up:
                target = focus < 0 ? 0 : _layout.Neighbour(focus, -1);
                break;
            case Keys.Down:
                target = focus < 0 ? 0 : _layout.Neighbour(focus, 1);
                break;
            case Keys.PageUp:
                target = focus < 0 ? 0 : _layout.Neighbour(focus, -_layout.LanesPerPage);
                break;
            case Keys.PageDown:
                target = focus < 0 ? 0 : _layout.Neighbour(focus, _layout.LanesPerPage);
                break;
            case Keys.Home:
                target = 0;
                break;
            case Keys.End:
                target = _items.Count - 1;
                break;
            case Keys.Space when e.Control && focus >= 0:
                ToggleSelected(focus);
                e.Handled = true;
                return;
            case Keys.Enter when _selection.Count > 0:
                ItemClicked?.Invoke(this, EventArgs.Empty);
                e.Handled = true;
                return;
            default:
                return;
        }
        e.Handled = true;
        _focusCues = true;
        if (e.Shift && _behavior.MultiSelect)
        {
            SelectRange(_anchorIndex < 0 ? target : _anchorIndex, target);
            if (_anchorIndex < 0)
            {
                _anchorIndex = target;
            }
        }
        else if (!e.Control)
        {
            SelectIndices([target]);
            _anchorIndex = target;
        }
        SetFocusIndex(target);
        EnsureVisible(target);
        _canvas.Invalidate();
    }

    // ---------- drag and drop ----------

    private void DragEnter(DragEventArgs e)
    {
        var data = e.Data.ToEto();
        try
        {
            if (data.Contains(_behavior.CustomDragDataType) && _behavior.AllowDragDrop)
            {
                e.Effect = _behavior.GetCustomDragEffect(data.GetData(_behavior.CustomDragDataType)).ToSwf();
                return;
            }
        }
        catch (COMException)
        {
        }
        if (data.Contains("FileDrop") && _behavior.AllowFileDrop)
        {
            e.Effect = DragDropEffects.Copy;
        }
    }

    private void DragOver(DragEventArgs e)
    {
        _lastDragPoint = Logical(_canvas.PointToClient(new Point(e.X, e.Y)));
        if (_behavior.ScrollOnDrag)
        {
            _dragScrollTimer.Enabled = true;
        }
        if (e.Effect == DragDropEffects.Move && _items.Count > 0)
        {
            var (_, anchor, after) = _layout.DropPosition(_lastDragPoint.X, _lastDragPoint.Y);
            SetDropIndicator(anchor, after);
        }
    }

    private void DragDrop(DragEventArgs e)
    {
        var p = Logical(_canvas.PointToClient(new Point(e.X, e.Y)));
        var (index, anchor, _) = _layout.DropPosition(p.X, p.Y);
        StopDrag();
        if (index == -1)
        {
            return;
        }
        var data = e.Data.ToEto();
        try
        {
            if (data.Contains(_behavior.CustomDragDataType))
            {
                Drop?.Invoke(this, new DropEventArgs(index, data.GetData(_behavior.CustomDragDataType), anchor));
            }
        }
        catch (COMException)
        {
        }
        try
        {
            if (data.Contains("FileDrop"))
            {
                var filePaths = (string[]) e.Data!.GetData(DataFormats.FileDrop)!;
                Drop?.Invoke(this, new DropEventArgs(index, filePaths, anchor));
            }
        }
        catch (COMException)
        {
        }
    }

    private void StopDrag()
    {
        _dragScrollTimer.Enabled = false;
        SetDropIndicator(-1, false);
    }

    private void SetDropIndicator(int index, bool after)
    {
        if (_dropIndex == index && _dropAfterItem == after)
        {
            return;
        }
        _dropIndex = index;
        _dropAfterItem = after;
        _canvas.Invalidate();
    }

    /// <summary>
    /// Scrolls while a drag rests near an edge: up and down at the top and bottom of the canvas, and the
    /// lane under the pointer sideways at its left and right ends.
    /// </summary>
    private void DragScrollTick()
    {
        if ((System.Windows.Forms.Control.MouseButtons & MouseButtons.Left) == 0)
        {
            StopDrag();
            return;
        }
        int edge = Px(40);
        int speed = Px(18);
        var p = _lastDragPoint;
        if (p.Y < edge)
        {
            ScrollYTo(_layout.ScrollY - speed);
        }
        else if (p.Y > _layout.ViewHeight - edge)
        {
            ScrollYTo(_layout.ScrollY + speed);
        }
        if (_layout.LaneAt(p.Y, false) is { } lane)
        {
            if (p.X < edge)
            {
                ScrollXTo(lane, lane.ScrollX - speed);
            }
            else if (p.X > _layout.ViewWidth - edge)
            {
                ScrollXTo(lane, lane.ScrollX + speed);
            }
        }
        if (_dropIndex != -1)
        {
            var (_, anchor, after) = _layout.DropPosition(p.X, p.Y);
            SetDropIndicator(anchor, after);
        }
    }

    // ---------- what a screen reader is told ----------

    bool ILanesAutomationHost.HasWindow => _canvas is { IsHandleCreated: true, IsDisposed: false };

    IntPtr ILanesAutomationHost.WindowHandle => _canvas.Handle;

    string ILanesAutomationHost.CanvasName => UiStrings.LanesCanvasName;

    bool ILanesAutomationHost.HasKeyboardFocus => _canvas.Focused;

    bool ILanesAutomationHost.MultiSelect => _behavior.MultiSelect;

    Rectangle ILanesAutomationHost.ScreenBounds => _canvas.RectangleToScreen(_canvas.ClientRectangle);

    int ILanesAutomationHost.LaneCount => _layout.Lanes.Count;

    object ILanesAutomationHost.LaneKey(int lane) => _layout.Lanes[lane].Key;

    int ILanesAutomationHost.LaneOfKey(object key)
    {
        foreach (var lane in _layout.Lanes)
        {
            if (lane.Key.Equals(key))
            {
                return lane.Index;
            }
        }
        return -1;
    }

    string ILanesAutomationHost.LaneName(int lane)
    {
        var section = _layout.Lanes[lane].Section;
        if (_layout.IsWrapped)
        {
            return string.Format(UiStrings.LanesRowName, lane + 1, _layout.Lanes.Count);
        }
        return section == null
            ? UiStrings.LanesUnassignedPages
            : string.IsNullOrEmpty(section.Meta) ? section.Title : $"{section.Title}, {section.Meta}";
    }

    Rectangle ILanesAutomationHost.LaneScreenBounds(int lane) =>
        _canvas.RectangleToScreen(Dev(_layout.LaneRect(_layout.Lanes[lane])));

    bool ILanesAutomationHost.LaneHasHeading(int lane) => _layout.Lanes[lane].Section != null;

    bool ILanesAutomationHost.LaneCanCollapse(int lane) => _layout.Lanes[lane].Section is { CanCollapse: true };

    bool ILanesAutomationHost.LaneCollapsed(int lane) => _layout.Lanes[lane].Section is { Collapsed: true };

    int ILanesAutomationHost.LaneStart(int lane) => _layout.Lanes[lane].Start;

    int ILanesAutomationHost.LaneItemCount(int lane) => _layout.Lanes[lane].Count;

    double ILanesAutomationHost.LaneScrollPercent(int lane)
    {
        int max = _layout.MaxScrollX(_layout.Lanes[lane]);
        return max <= 0 ? -1 : 100.0 * _layout.Lanes[lane].ScrollX / max;
    }

    double ILanesAutomationHost.LaneViewPercent(int lane) =>
        100.0 * _layout.ViewWidth / (_layout.ViewWidth + _layout.MaxScrollX(_layout.Lanes[lane]));

    void ILanesAutomationHost.SetLaneScrollPercent(int lane, double percent) =>
        ScrollXTo(_layout.Lanes[lane], (int) Math.Round(_layout.MaxScrollX(_layout.Lanes[lane]) * percent / 100));

    void ILanesAutomationHost.ToggleLane(int lane)
    {
        if (_layout.Lanes[lane].Section is { CanCollapse: true })
        {
            SectionToggled?.Invoke(this, _layout.Lanes[lane].SectionIndex);
        }
    }

    void ILanesAutomationHost.SelectLane(int lane)
    {
        if (_layout.Lanes[lane].Section != null)
        {
            SectionClicked?.Invoke(this, _layout.Lanes[lane].SectionIndex);
        }
    }

    double ILanesAutomationHost.ScrollPercent =>
        _layout.MaxScrollY <= 0 ? -1 : 100.0 * _layout.ScrollY / _layout.MaxScrollY;

    double ILanesAutomationHost.ViewPercent => 100.0 * _layout.ViewHeight / (_layout.ViewHeight + _layout.MaxScrollY);

    void ILanesAutomationHost.SetScrollPercent(double percent) =>
        ScrollYTo((int) Math.Round(_layout.MaxScrollY * percent / 100));

    int ILanesAutomationHost.ItemCount => _layout.ItemCount;

    object ILanesAutomationHost.ItemKey(int item) => _items[item];

    int ILanesAutomationHost.ItemOfKey(object key) =>
        key is T item && _indexOfItem.TryGetValue(item, out int index) && index < _layout.ItemCount ? index : -1;

    int ILanesAutomationHost.LaneOfItem(int item) => _layout.LaneOf(item).Index;

    /// <summary>
    /// Which page of which document. The grid's items have no name at all -- their label is empty -- so
    /// this is more than the native control says.
    /// </summary>
    string ILanesAutomationHost.ItemName(int item)
    {
        var section = _layout.LaneOf(item).Section;
        if (section is { Collapsed: true })
        {
            return string.Format(UiStrings.LanesCollapsedDocument, section.Title, section.CollapsedLabel);
        }
        var (position, size) = ((ILanesAutomationHost) this).ItemPosition(item);
        return section == null
            ? string.Format(UiStrings.LanesPageName, position, size)
            : string.Format(UiStrings.LanesPageInDocument, position, size, section.Title);
    }

    (int Position, int Size) ILanesAutomationHost.ItemPosition(int item)
    {
        var section = _layout.LaneOf(item).Section;
        return section == null
            ? (item + 1, _items.Count)
            : (item - section.StartIndex + 1, section.Count);
    }

    Rectangle ILanesAutomationHost.ItemScreenBounds(int item) =>
        _canvas.RectangleToScreen(Dev(_layout.CellRect(item)));

    bool ILanesAutomationHost.ItemOnScreen(int item) => _layout.IsOnScreen(item);

    bool ILanesAutomationHost.ItemSelected(int item) => IsSelected(item);

    int ILanesAutomationHost.FocusedItem => _focusIndex;

    IReadOnlyList<int> ILanesAutomationHost.SelectedItems =>
        Enumerable.Range(0, _layout.ItemCount).Where(IsSelected).ToList();

    void ILanesAutomationHost.SelectOnly(int item)
    {
        SelectIndices([item]);
        _anchorIndex = item;
    }

    void ILanesAutomationHost.AddToSelection(int item)
    {
        if (!IsSelected(item))
        {
            ToggleSelected(item);
        }
    }

    void ILanesAutomationHost.RemoveFromSelection(int item)
    {
        if (IsSelected(item))
        {
            ToggleSelected(item);
        }
    }

    void ILanesAutomationHost.FocusItem(int item)
    {
        _canvas.Focus();
        _focusCues = true;
        SetFocusIndex(item);
        EnsureVisible(item);
    }

    void ILanesAutomationHost.ScrollToItem(int item) => EnsureVisible(item);

    void ILanesAutomationHost.OpenItem(int item)
    {
        SelectIndices([item]);
        ItemClicked?.Invoke(this, EventArgs.Empty);
    }

    (int Lane, int Item) ILanesAutomationHost.HitTest(Point screen)
    {
        var p = Logical(_canvas.PointToClient(screen));
        int item = _layout.ItemAt(p.X, p.Y);
        if (item >= 0)
        {
            return (_layout.LaneOf(item).Index, item);
        }
        return (_layout.LaneAt(p.Y, false)?.Index ?? -1, -1);
    }

    // ---------- the control ----------

    private sealed class Canvas : Control
    {
        private const int WM_GETOBJECT = 0x003D;
        private const int WM_MOUSEHWHEEL = 0x020E;
        private const int WM_GESTURE = 0x0119;
        private const int WM_GESTURENOTIFY = 0x011A;
        private const int GID_PAN = 4;
        private const int GF_BEGIN = 1;
        private const int GF_END = 4;
        private const int UiaRootObjectId = -25;
        private const int ObjIdClient = -4;
        private readonly WinFormsLanesView<T> _owner;

        public Canvas(WinFormsLanesView<T> owner)
        {
            _owner = owner;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw |
                     ControlStyles.Selectable | ControlStyles.StandardClick | ControlStyles.StandardDoubleClick, true);
        }

        protected override void OnPaint(PaintEventArgs e) => _owner.Paint(e);

        protected override void OnPaintBackground(PaintEventArgs e)
        {
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            _owner.UpdateViewport();
        }

        protected override void OnFontChanged(EventArgs e)
        {
            base.OnFontChanged(e);
            _owner.Relayout();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            _owner.MouseDown(e);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            _owner.MouseMove(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            _owner.MouseUp(e);
        }

        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            base.OnMouseDoubleClick(e);
            _owner.MouseDoubleClick(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            _owner.SetHover(null);
            Cursor = Cursors.Default;
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            _owner.MouseWheel(e, false);
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_GETOBJECT)
            {
                // Answered here rather than by WinForms, for assistive technology of both kinds: asked
                // as UI Automation the provider is handed out as it is, asked as MSAA the system wraps
                // it. WinForms would answer with an object that knows the control and none of what is
                // drawn in it.
                int id = unchecked((int) m.LParam.ToInt64());
                if (id is UiaRootObjectId or ObjIdClient)
                {
                    m.Result = _owner._automation.ReturnProvider(m.WParam, m.LParam);
                    return;
                }
            }
            if (m.Msg == WM_GESTURENOTIFY)
            {
                // Pans by one finger in both directions, with inertia, and no rails: the axis is locked
                // by the layout itself, which also knows which lane the finger came down on.
                var config = new TouchGestures.GESTURECONFIG
                {
                    dwID = GID_PAN,
                    dwWant = 0x1 | 0x2 | 0x4 | 0x10, // GC_PAN, single finger vertically and horizontally, inertia
                    dwBlock = 0x8 // GC_PAN_WITH_GUTTER
                };
                TouchGestures.SetGestureConfig(Handle, 0, 1, [config], Marshal.SizeOf<TouchGestures.GESTURECONFIG>());
                base.WndProc(ref m);
                return;
            }
            if (m.Msg == WM_GESTURE)
            {
                var info = new TouchGestures.GESTUREINFO { cbSize = Marshal.SizeOf<TouchGestures.GESTUREINFO>() };
                if (TouchGestures.GetGestureInfo(m.LParam, ref info) && info.dwID == GID_PAN)
                {
                    _owner.GesturePan(new Point(info.x, info.y), (info.dwFlags & GF_BEGIN) != 0);
                    if ((info.dwFlags & GF_END) != 0)
                    {
                        _owner.EndPan();
                    }
                    TouchGestures.CloseGestureInfoHandle(m.LParam);
                    m.Result = IntPtr.Zero;
                    return;
                }
                base.WndProc(ref m);
                return;
            }
            if (m.Msg == WM_MOUSEHWHEEL)
            {
                int delta = (short) ((m.WParam.ToInt64() >> 16) & 0xFFFF);
                var p = PointToClient(new Point((short) (m.LParam.ToInt64() & 0xFFFF),
                    (short) ((m.LParam.ToInt64() >> 16) & 0xFFFF)));
                _owner.MouseWheel(new MouseEventArgs(MouseButtons.None, 0, p.X, p.Y, delta), true);
                m.Result = IntPtr.Zero;
                return;
            }
            base.WndProc(ref m);
        }

        protected override bool IsInputKey(Keys keyData)
        {
            switch (keyData & Keys.KeyCode)
            {
                case Keys.Left:
                case Keys.Right:
                case Keys.Up:
                case Keys.Down:
                case Keys.Home:
                case Keys.End:
                case Keys.PageUp:
                case Keys.PageDown:
                case Keys.Enter:
                    return true;
            }
            return base.IsInputKey(keyData);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            // The window's shortcuts are subscribers of the event and go first.
            base.OnKeyDown(e);
            _owner.KeyDown(e);
        }

        protected override void OnGotFocus(EventArgs e)
        {
            base.OnGotFocus(e);
            Invalidate();
            _owner._automation.FocusChanged(_owner._focusIndex);
        }

        protected override void OnLostFocus(EventArgs e)
        {
            base.OnLostFocus(e);
            Invalidate();
        }

        protected override void OnDragEnter(DragEventArgs e)
        {
            base.OnDragEnter(e);
            _owner.DragEnter(e);
        }

        protected override void OnDragOver(DragEventArgs e)
        {
            base.OnDragOver(e);
            _owner.DragOver(e);
        }

        protected override void OnDragLeave(EventArgs e)
        {
            base.OnDragLeave(e);
            _owner.StopDrag();
        }

        protected override void OnDragDrop(DragEventArgs e)
        {
            base.OnDragDrop(e);
            _owner.DragDrop(e);
        }

        protected override void OnHandleDestroyed(EventArgs e)
        {
            _owner._automation.Disconnect();
            base.OnHandleDestroyed(e);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _owner._dragScrollTimer.Dispose();
                _owner.ClearImages();
                _owner._painter.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}

/// <summary>The Win32 gesture API, for the touch pan of <see cref="WinFormsLanesView{T}"/>.</summary>
internal static class TouchGestures
{
    [StructLayout(LayoutKind.Sequential)]
    public struct GESTURECONFIG
    {
        public int dwID;
        public int dwWant;
        public int dwBlock;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct GESTUREINFO
    {
        public int cbSize;
        public int dwFlags;
        public int dwID;
        public IntPtr hwndTarget;
        public short x;
        public short y;
        public int dwInstanceID;
        public int dwSequenceID;
        public ulong ullArguments;
        public int cbExtraArgs;
    }

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool SetGestureConfig(IntPtr hwnd, int reserved, int cIDs, GESTURECONFIG[] config,
        int cbSize);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool GetGestureInfo(IntPtr hGestureInfo, ref GESTUREINFO info);

    [DllImport("user32.dll")]
    public static extern bool CloseGestureInfoHandle(IntPtr hGestureInfo);
}
