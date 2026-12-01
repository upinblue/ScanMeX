using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Eto.WinForms;
using Eto.WinForms.Forms.Menu;
using NAPS2.EtoForms.Widgets;
using NAPS2.WinForms;
using ContextMenu = Eto.Forms.ContextMenu;

namespace NAPS2.EtoForms.WinForms;

/// <summary>
/// PROTOTYPE. The page canvas as lanes: every section is one row of pages that scrolls sideways on its
/// own, and the rows are stacked. The counterpart to <see cref="WinFormsListView{T}"/>, which wraps the
/// pages of a section into a grid.
/// </summary>
/// <remarks>
/// A canvas of its own rather than a mode of the list view, because a grouped comctl32 list view never
/// scrolls horizontally: <c>Alignment = Left</c> only changes the fill order inside a group, and items
/// past the right edge are cut off. Everything the native control gave for free is therefore done here
/// by hand -- layout, hit testing, selection, keyboard, drag and drop, scrolling and accessibility --
/// and each of those is a place where this view can drift from the grid. The heading and page drawing
/// is a copy of the grid's, not shared with it, so that the grid stayed untouched while this was tried.
/// </remarks>
public class WinFormsLanesView<T> : IListView<T> where T : notnull
{
    private const int PageNumberTextPadding = 6;
    private const int PageNumberSelectionPadding = 3;
    private const int PageShadowDepth = 3;
    private static readonly StringFormat PageNumberLabelFormat = new()
        { Alignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter };

    private readonly Canvas _canvas;
    private readonly VScrollBar _vbar;
    private readonly Eto.Forms.Control _etoControl;
    private readonly ListViewBehavior<T> _behavior;
    private readonly System.Windows.Forms.Timer _dragScrollTimer = new() { Interval = 30 };

    private readonly List<T> _items = [];
    private readonly List<Image> _images = [];
    private IReadOnlyList<ListViewSection> _sections = [];
    private List<Lane> _lanes = [];
    /// <summary>For each item, the lane it is in; rebuilt by <see cref="Relayout"/>.</summary>
    private int[] _laneOfItem = [];

    private ListSelection<T> _selection = ListSelection.Empty<T>();
    private int _focusIndex = -1;
    private int _anchorIndex = -1;
    private bool _focusCues;

    private ContextMenu? _contextMenu;
    private Eto.Drawing.Size _imageSize = new(48, 48);
    private float _dpiScale = 1f;
    private Func<Guid, (float ArriveBar, float Confirmation)>? _sectionMotion;

    // Layout, in device pixels.
    private int _scrollY;
    private int _contentHeight;
    private int _headerHeight;
    private int _cellHeight;
    private int _cellPad;
    private int _stripHeight;
    private int _laneGap;
    private int _marginLeft;
    private int _imageBoxW;
    private int _imageBoxH;
    private int _labelHeight;
    private bool _layoutPageNumbers;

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

    private sealed class Lane
    {
        public ListViewSection? Section;
        public int SectionIndex = -1;
        public int Start;
        public int Count;
        /// <summary>Top of the lane in content coordinates.</summary>
        public int Top;
        /// <summary>Left edge of each cell relative to the lane's first cell; one more entry than cells.</summary>
        public int[] X = [];
        public int ScrollX;
        public int ContentWidth => X[Count];
        public string Key => Section?.DocumentId?.ToString() ?? "#" + Start;
    }

    public WinFormsLanesView(ListViewBehavior<T> behavior)
    {
        _behavior = behavior;
        _canvas = new Canvas(this) { AllowDrop = behavior.AllowDragDrop, TabStop = true };
        _vbar = new VScrollBar { Dock = System.Windows.Forms.DockStyle.Right, Visible = false, TabStop = false };
        _vbar.ValueChanged += (_, _) =>
        {
            if (_scrollY != _vbar.Value)
            {
                _scrollY = _vbar.Value;
                _canvas.Invalidate();
            }
        };
        _canvas.Controls.Add(_vbar);
        _dragScrollTimer.Tick += (_, _) => DragScrollTick();
        _etoControl = Eto.Forms.WinFormsHelpers.ToEto(_canvas);
        EtoPlatform.Current.AttachDpiDependency(_etoControl, scale =>
        {
            _dpiScale = scale;
            ClearIconCache();
            Relayout();
        });
        StartBenchHook();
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
            _canvas.NotifySelection(_focusIndex);
        }
    }

    public void SetSectionMotion(Func<Guid, (float ArriveBar, float Confirmation)>? motion) =>
        _sectionMotion = motion;

    public void InvalidateSections()
    {
        foreach (var lane in VisibleLanes())
        {
            if (lane.Section != null)
            {
                _canvas.Invalidate(HeaderRect(lane));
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

    public void ScrollTo(int index)
    {
        if (index < 0 || index >= _items.Count)
        {
            return;
        }
        EnsureVisible(index);
    }

    private void ScrollToSelection()
    {
        for (int i = 0; i < _items.Count; i++)
        {
            if (_selection.Contains(_items[i]))
            {
                EnsureVisible(i);
                return;
            }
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

    private int Px(float epx) => (int) Math.Round(epx * _dpiScale);

    private int ViewWidth => Math.Max(1, _canvas.ClientSize.Width - (_vbar.Visible ? _vbar.Width : 0));

    private int ViewHeight => Math.Max(1, _canvas.ClientSize.Height);

    private int HeaderHeightOf(Lane lane) => lane.Section != null ? _headerHeight : 0;

    private int LaneHeight(Lane lane) => HeaderHeightOf(lane) + _cellHeight + _stripHeight;

    private int MaxScrollX(Lane lane) => Math.Max(0, _marginLeft * 2 + lane.ContentWidth - ViewWidth);

    private string LabelFor(int index)
    {
        var section = index < _laneOfItem.Length ? _lanes[_laneOfItem[index]].Section : null;
        return section?.CollapsedLabel ?? (section != null
            ? $"{index - section.StartIndex + 1} / {section.Count}"
            : $"{index + 1} / {_items.Count}");
    }

    /// <summary>The size a page is drawn at, by the same rules as the grid.</summary>
    private Size PageSizeOf(int index)
    {
        var image = _images[index];
        if (_layoutPageNumbers)
        {
            float scale = Math.Min((float) _imageBoxW / image.Width,
                (float) (_imageBoxH - _labelHeight) / image.Height);
            return new Size(Math.Max(1, (int) Math.Round(image.Width * scale)),
                Math.Max(1, (int) Math.Round(image.Height * scale)));
        }
        return image.Width > image.Height
            ? new Size(_imageBoxW, Math.Max(1, (int) Math.Round(_imageBoxW * (image.Height / (double) image.Width))))
            : new Size(Math.Max(1, (int) Math.Round(_imageBoxH * (image.Width / (double) image.Height))), _imageBoxH);
    }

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
        _labelHeight = _layoutPageNumbers
            ? TextRenderer.MeasureText("0 / 0", font).Height + Px(PageNumberTextPadding)
            : 0;
        _cellPad = Px(LeonardoTokens.Space.S);
        _cellHeight = _imageBoxH + 2 * _cellPad;
        _headerHeight = Math.Max(Px(LeonardoTokens.Size.Icon), font.Height) + 2 * Px(LeonardoTokens.Space.S);
        _stripHeight = Px(LeonardoTokens.Space.S);
        _laneGap = Px(LeonardoTokens.Space.S);
        _marginLeft = Px(LeonardoTokens.Space.S);

        var oldScroll = new Dictionary<string, int>();
        foreach (var lane in _lanes)
        {
            oldScroll[lane.Key] = lane.ScrollX;
        }

        var lanes = new List<Lane>();
        int next = 0;
        void AddLane(ListViewSection? section, int sectionIndex, int start, int count)
        {
            lanes.Add(new Lane { Section = section, SectionIndex = sectionIndex, Start = start, Count = count });
        }
        foreach (var (section, i) in _sections.Select((s, i) => (s, i)).OrderBy(x => x.s.StartIndex))
        {
            if (section.StartIndex >= _items.Count || section.StartIndex < next)
            {
                continue;
            }
            if (section.StartIndex > next)
            {
                AddLane(null, -1, next, section.StartIndex - next);
            }
            int count = Math.Min(section.Count, _items.Count - section.StartIndex);
            if (count < section.Count)
            {
                // The same guard, and the same sentence, as the grid's.
                ScanConsole.App(
                    $"The canvas holds {_items.Count} page(s) but was asked to head " +
                    $"{section.StartIndex + section.Count} of them as '{section.Title}'.");
            }
            AddLane(section, i, section.StartIndex, count);
            next = section.StartIndex + count;
        }
        if (next < _items.Count)
        {
            AddLane(null, -1, next, _items.Count - next);
        }

        _laneOfItem = new int[_items.Count];
        int minCell = _layoutPageNumbers ? _labelHeight * 3 : 0;
        int y = _laneGap;
        for (int l = 0; l < lanes.Count; l++)
        {
            var lane = lanes[l];
            lane.Top = y;
            lane.X = new int[lane.Count + 1];
            for (int k = 0; k < lane.Count; k++)
            {
                _laneOfItem[lane.Start + k] = l;
                lane.X[k + 1] = lane.X[k] + Math.Max(PageSizeOf(lane.Start + k).Width, minCell) + 2 * _cellPad;
            }
            y += LaneHeight(lane) + _laneGap;
        }
        _lanes = lanes;
        // Room to scroll the last lane clear of the buttons laid over the bottom of the canvas.
        _contentHeight = y + Px(LeonardoTokens.Space.XL);
        foreach (var lane in _lanes)
        {
            lane.ScrollX = oldScroll.GetValueOrDefault(lane.Key);
        }
        _focusIndex = Math.Min(_focusIndex, _items.Count - 1);
        _anchorIndex = Math.Min(_anchorIndex, _items.Count - 1);
        _canvas.ResetAccessibleChildren();
        ClampScroll();
        _canvas.Invalidate();
    }

    private void ClampScroll()
    {
        bool needBar = _contentHeight > ViewHeight;
        if (_vbar.Visible != needBar)
        {
            _vbar.Visible = needBar;
        }
        int maxY = Math.Max(0, _contentHeight - ViewHeight);
        _scrollY = Math.Clamp(_scrollY, 0, maxY);
        if (needBar)
        {
            _vbar.Minimum = 0;
            _vbar.Maximum = Math.Max(0, _contentHeight - 1);
            _vbar.LargeChange = ViewHeight;
            _vbar.SmallChange = Math.Max(1, (_cellHeight + _headerHeight) / 4);
            if (_vbar.Value != _scrollY)
            {
                _vbar.Value = _scrollY;
            }
        }
        foreach (var lane in _lanes)
        {
            lane.ScrollX = Math.Clamp(lane.ScrollX, 0, MaxScrollX(lane));
        }
    }

    private void SetScrollY(int value)
    {
        value = Math.Clamp(value, 0, Math.Max(0, _contentHeight - ViewHeight));
        if (value == _scrollY)
        {
            return;
        }
        _scrollY = value;
        if (_vbar.Visible)
        {
            _vbar.Value = value;
        }
        _canvas.Invalidate();
    }

    private void SetScrollX(Lane lane, int value)
    {
        value = Math.Clamp(value, 0, MaxScrollX(lane));
        if (value == lane.ScrollX)
        {
            return;
        }
        lane.ScrollX = value;
        _canvas.Invalidate(new Rectangle(0, lane.Top - _scrollY, _canvas.ClientSize.Width, LaneHeight(lane)));
    }

    private IEnumerable<Lane> VisibleLanes()
    {
        int height = ViewHeight;
        foreach (var lane in _lanes)
        {
            int top = lane.Top - _scrollY;
            if (top > height)
            {
                yield break;
            }
            if (top + LaneHeight(lane) >= 0)
            {
                yield return lane;
            }
        }
    }

    private Rectangle HeaderRect(Lane lane) =>
        new(0, lane.Top - _scrollY, ViewWidth, HeaderHeightOf(lane));

    private Rectangle RowRect(Lane lane) =>
        new(0, lane.Top - _scrollY + HeaderHeightOf(lane), ViewWidth, _cellHeight);

    private Rectangle StripRect(Lane lane) =>
        new(0, lane.Top - _scrollY + HeaderHeightOf(lane) + _cellHeight, ViewWidth, _stripHeight);

    /// <summary>The cell of an item in client coordinates; it may lie outside the window.</summary>
    private Rectangle CellRect(int index)
    {
        var lane = _lanes[_laneOfItem[index]];
        int k = index - lane.Start;
        return new Rectangle(_marginLeft + lane.X[k] - lane.ScrollX, lane.Top - _scrollY + HeaderHeightOf(lane),
            lane.X[k + 1] - lane.X[k], _cellHeight);
    }

    private Rectangle? ThumbRect(Lane lane)
    {
        int max = MaxScrollX(lane);
        if (max <= 0)
        {
            return null;
        }
        var strip = StripRect(lane);
        int total = max + ViewWidth;
        int width = Math.Max(Px(24), (int) ((long) strip.Width * ViewWidth / total));
        int x = (int) ((long) (strip.Width - width) * lane.ScrollX / max);
        int thickness = Math.Max(2, Px(3));
        return new Rectangle(x, strip.Top + (strip.Height - thickness) / 2, width, thickness);
    }

    private Lane? LaneAtY(int clientY, bool clamp)
    {
        if (_lanes.Count == 0)
        {
            return null;
        }
        int y = clientY + _scrollY;
        for (int i = 0; i < _lanes.Count; i++)
        {
            var lane = _lanes[i];
            int bottom = lane.Top + LaneHeight(lane) + (clamp ? _laneGap : 0);
            if (y < lane.Top)
            {
                return clamp ? lane : null;
            }
            if (y < bottom)
            {
                return lane;
            }
        }
        return clamp ? _lanes[^1] : null;
    }

    /// <summary>The first cell of a lane whose right edge is at or past the given client x, or -1.</summary>
    private static int CellAtOrAfter(Lane lane, int laneX)
    {
        int lo = 0, hi = lane.Count;
        while (lo < hi)
        {
            int mid = (lo + hi) / 2;
            if (lane.X[mid + 1] > laneX)
            {
                hi = mid;
            }
            else
            {
                lo = mid + 1;
            }
        }
        return lo < lane.Count ? lo : -1;
    }

    private int ItemAt(Point p)
    {
        var lane = LaneAtY(p.Y, false);
        if (lane == null || !RowRect(lane).Contains(p))
        {
            return -1;
        }
        int laneX = p.X - _marginLeft + lane.ScrollX;
        if (laneX < 0)
        {
            return -1;
        }
        int k = CellAtOrAfter(lane, laneX);
        return k < 0 ? -1 : lane.Start + k;
    }

    private void EnsureVisible(int index)
    {
        if (index < 0 || index >= _laneOfItem.Length)
        {
            return;
        }
        var lane = _lanes[_laneOfItem[index]];
        int height = LaneHeight(lane);
        if (lane.Top - _laneGap < _scrollY)
        {
            SetScrollY(lane.Top - _laneGap);
        }
        else if (lane.Top + height > _scrollY + ViewHeight)
        {
            SetScrollY(lane.Top + height - ViewHeight);
        }
        int k = index - lane.Start;
        int left = _marginLeft + lane.X[k], right = _marginLeft + lane.X[k + 1];
        if (left - _marginLeft < lane.ScrollX)
        {
            SetScrollX(lane, left - _marginLeft);
        }
        else if (right + _marginLeft > lane.ScrollX + ViewWidth)
        {
            SetScrollX(lane, right + _marginLeft - ViewWidth);
        }
    }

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
        using var borderPen = new Pen(scheme.PageBorderColor.ToSD(), 1);
        using var textBrush = new SolidBrush(scheme.ForegroundColor.ToSD());
        foreach (var lane in VisibleLanes())
        {
            if (lane.Section != null && e.ClipRectangle.IntersectsWith(HeaderRect(lane)))
            {
                DrawHeader(g, lane, titleFont);
            }
            var row = RowRect(lane);
            if (!e.ClipRectangle.IntersectsWith(row))
            {
                continue;
            }
            var state = g.Save();
            g.SetClip(row, CombineMode.Intersect);
            int first = Math.Max(0, CellAtOrAfter(lane, lane.ScrollX - _marginLeft));
            for (int k = first; k < lane.Count; k++)
            {
                var cell = CellRect(lane.Start + k);
                if (cell.Left > row.Right)
                {
                    break;
                }
                DrawItem(g, lane, lane.Start + k, cell, borderPen, textBrush);
                _lastPaintedItems++;
            }
            g.Restore(state);
            if (ThumbRect(lane) is { } thumb)
            {
                using var path = FluentShapes.RoundedRect(thumb, thumb.Height / 2f);
                using var brush = new SolidBrush(scheme.TertiaryTextColor.ToSD());
                var old = g.SmoothingMode;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.FillPath(brush, path);
                g.SmoothingMode = old;
            }
        }
        DrawDropIndicator(g);
        DrawBand(g);
    }

    private void DrawItem(Graphics g, Lane lane, int index, Rectangle cell, Pen borderPen, Brush textBrush)
    {
        var size = PageSizeOf(index);
        bool selected = _selection.Contains(_items[index]);
        int sp = Px(PageNumberSelectionPadding);
        int x = cell.Left + (cell.Width - size.Width) / 2;
        int y = cell.Top + (cell.Height - size.Height - _labelHeight) / 2;
        var pageRect = new Rectangle(x, y, size.Width, size.Height);
        string? label = _layoutPageNumbers ? LabelFor(index) : null;
        Size textSize = Size.Empty;
        if (label != null && !_labelSizes.TryGetValue(label, out textSize))
        {
            textSize = _labelSizes[label] = TextRenderer.MeasureText(label, _canvas.Font);
        }
        var backplate = pageRect;
        if (label != null)
        {
            int width = Math.Max(size.Width, Math.Min(textSize.Width, cell.Width - 2 * sp));
            backplate = new Rectangle(cell.Left + (cell.Width - width) / 2, y, width, size.Height + _labelHeight);
        }
        backplate.Inflate(sp, sp);
        if (selected)
        {
            DrawSelectionBackplate(g, backplate);
        }
        if (lane.Section is { Collapsed: true })
        {
            DrawStack(g, pageRect, borderPen);
        }
        DrawPageShadow(g, pageRect);
        var drawn = DrawnImage(index, size);
        // The overload without a size scales by the bitmap's resolution against the surface's.
        drawn.SetResolution(g.DpiX, g.DpiY);
        g.DrawImageUnscaled(drawn, x, y);
        g.DrawRectangle(borderPen, x, y, size.Width - 1, size.Height - 1);
        if (label != null)
        {
            var labelRect = new RectangleF(cell.Left + sp, y + size.Height + Px(PageNumberTextPadding),
                cell.Width - 2 * sp, textSize.Height);
            g.DrawString(label, _canvas.Font, textBrush, labelRect, PageNumberLabelFormat);
        }
        if (index == _focusIndex && _focusCues && _canvas.Focused)
        {
            // Drawn by the system so it follows the contrast theme; the grid gets this from comctl32.
            var focus = backplate;
            focus.Inflate(2, 2);
            ControlPaint.DrawFocusRectangle(g, focus, _behavior.ColorScheme.ForegroundColor.ToSD(),
                _behavior.ColorScheme.CanvasColor.ToSD());
        }
    }

    private void DrawSelectionBackplate(Graphics g, Rectangle rect)
    {
        var scheme = _behavior.ColorScheme;
        var oldSmoothing = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float radius = FluentShapes.CONTROL_CORNER_RADIUS * _dpiScale;
        using (var path = FluentShapes.RoundedRect(rect, radius))
        using (var brush = new SolidBrush(scheme.HighlightBackgroundColor.ToSD()))
        {
            g.FillPath(brush, path);
        }
        using (var path = FluentShapes.RoundedRect(rect, radius))
        using (var pen = new Pen(scheme.HighlightBorderColor.ToSD(), Math.Max(1f, _dpiScale)))
        {
            g.DrawPath(pen, path);
        }
        g.SmoothingMode = oldSmoothing;
    }

    private void DrawPageShadow(Graphics g, Rectangle page)
    {
        var color = _behavior.ColorScheme.PageShadowColor.ToSD();
        int depth = Math.Max(1, Px(PageShadowDepth));
        for (int i = 1; i <= depth; i++)
        {
            using var pen = new Pen(Color.FromArgb(Math.Max(1, color.A / i), color));
            g.DrawRectangle(pen, page.X - i, page.Y - i + 1, page.Width + 2 * i - 1, page.Height + 2 * i - 1);
        }
    }

    private void DrawStack(Graphics g, Rectangle page, Pen pen)
    {
        int step = Math.Max(2, Px(3));
        using var fill = new SolidBrush(_behavior.ColorScheme.BackgroundColor.ToSD());
        for (int i = 2; i >= 1; i--)
        {
            var sheet = new Rectangle(page.X + i * step, page.Y + i * step, page.Width - 1, page.Height - 1);
            g.FillRectangle(fill, sheet);
            g.DrawRectangle(pen, sheet);
        }
    }

    private Rectangle CollapseMarkFor(Rectangle band)
    {
        int pad = Px(LeonardoTokens.Space.S);
        int size = Px(LeonardoTokens.Size.Icon);
        return new Rectangle(band.Left + pad, band.Top + (band.Height - size) / 2, size, size);
    }

    /// <summary>The heading of a lane: what <c>WinFormsListView.DrawSectionHeaders</c> draws, copied.</summary>
    private void DrawHeader(Graphics g, Lane lane, Font titleFont)
    {
        var scheme = _behavior.ColorScheme;
        var section = lane.Section!;
        var rect = HeaderRect(lane);
        var oldSmoothing = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        int pad = Px(LeonardoTokens.Space.S);
        int iconSize = Px(LeonardoTokens.Size.Icon);
        var mark = CollapseMarkFor(rect);
        if (section.CanCollapse)
        {
            float cx = mark.Left + mark.Width / 2f, cy = mark.Top + mark.Height / 2f;
            float arm = mark.Width / 4f, depth = mark.Width / 8f;
            using var pen = new Pen(scheme.SecondaryTextColor.ToSD(), Math.Max(1f, 1.5f * _dpiScale))
                { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
            var points = section.Collapsed
                ? new[] { new PointF(cx - depth, cy - arm), new PointF(cx + depth, cy), new PointF(cx - depth, cy + arm) }
                : new[] { new PointF(cx - arm, cy - depth), new PointF(cx, cy + depth), new PointF(cx + arm, cy - depth) };
            g.DrawLines(pen, points);
        }
        var icon = new Rectangle(mark.Right + pad / 2, rect.Top + (rect.Height - iconSize) / 2, iconSize, iconSize);
        var (arrive, confirmation) = section.DocumentId is { } id && _sectionMotion != null
            ? _sectionMotion(id)
            : (0f, 0f);
        if (arrive > 0)
        {
            int barWidth = Math.Max(2, Px(3));
            var bar = new Rectangle(Math.Max(0, mark.Left - pad / 2 - barWidth), icon.Top, barWidth, iconSize);
            using var path = FluentShapes.RoundedRect(bar, barWidth / 2f);
            using var brush = new SolidBrush(Color.FromArgb((int) (arrive * 255), scheme.AccentColor.ToSD()));
            g.FillPath(brush, path);
        }
        if (confirmation > 0 && section.IconName != null)
        {
            var color = ColorScheme.Mix(section.Color,
                scheme.GetSeverityColor(Notifications.NotificationSeverity.Success), confirmation);
            using var tinted = EtoPlatform.Current.IconProvider.GetIcon(section.IconName, _dpiScale)?.Tint(color);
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
        int x = icon.Right + pad;
        int y = rect.Top + (rect.Height - titleSize.Height) / 2;
        TextRenderer.DrawText(g, section.Title, titleFont, new Point(x, y), scheme.ForegroundColor.ToSD());
        TextRenderer.DrawText(g, section.Meta, _canvas.Font, new Point(x + titleSize.Width + pad, y),
            scheme.TertiaryTextColor.ToSD());
        g.SmoothingMode = oldSmoothing;
    }

    private readonly Dictionary<(string name, Eto.Drawing.Color color), Image?> _sectionIcons = new();

    private Image? GetSectionIcon(ListViewSection section)
    {
        if (section.IconName == null)
        {
            return null;
        }
        var key = (section.IconName, section.Color);
        if (!_sectionIcons.TryGetValue(key, out var image))
        {
            image = EtoPlatform.Current.IconProvider.GetIcon(section.IconName, _dpiScale)?.Tint(section.Color).ToSD();
            _sectionIcons[key] = image;
        }
        return image;
    }

    private void ClearIconCache() => _sectionIcons.Clear();

    private void DrawDropIndicator(Graphics g)
    {
        if (_dropIndex < 0 || _dropIndex >= _items.Count)
        {
            return;
        }
        var cell = CellRect(_dropIndex);
        int width = Math.Max(2, Px(3));
        int inset = Px(8);
        var bar = new Rectangle(_dropAfterItem ? cell.Right - width : cell.Left, cell.Top + inset, width,
            Math.Max(1, cell.Height - 2 * inset));
        var old = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var path = FluentShapes.RoundedRect(bar, width / 2f))
        using (var brush = new SolidBrush(_behavior.ColorScheme.AccentColor.ToSD()))
        {
            g.FillPath(brush, path);
        }
        g.SmoothingMode = old;
    }

    private Rectangle? BandRect()
    {
        if (_bandStart is not { } start)
        {
            return null;
        }
        int y1 = start.Y - _scrollY, y2 = _bandEnd.Y - _scrollY;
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
        g.DrawRectangle(pen, band.X, band.Y, band.Width - 1, band.Height - 1);
    }

    private Eto.Drawing.Bitmap? _emptyStateGlyph;

    private void DrawEmptyState(Graphics g)
    {
        var info = _behavior.EmptyState;
        var client = _canvas.ClientRectangle;
        if (info == null || client.Width < Px(120) || client.Height < Px(120))
        {
            return;
        }
        var scheme = _behavior.ColorScheme;
        var old = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        int disc = Px(104), icon = Px(48), gap = Px(20);
        using var titleFont = new Font(_canvas.Font.FontFamily, _canvas.Font.Size * 4 / 3, FontStyle.Bold);
        var titleSize = g.MeasureString(info.Title, titleFont);
        var hintSize = g.MeasureString(info.Hint, _canvas.Font);
        int blockHeight = disc + gap + (int) Math.Ceiling(titleSize.Height) + Px(6) + (int) Math.Ceiling(hintSize.Height);
        int cx = client.Left + client.Width / 2;
        int top = client.Top + (client.Height - blockHeight) / 2;
        using (var discBrush = new SolidBrush(scheme.AccentSubtleBackgroundColor.ToSD()))
        {
            g.FillEllipse(discBrush, cx - disc / 2, top, disc, disc);
        }
        if (_emptyStateGlyph == null)
        {
            _emptyStateGlyph = EtoPlatform.Current.IconProvider.GetIcon(info.IconName, _dpiScale);
            _emptyStateGlyph?.Tint(scheme.AccentColor);
        }
        if (_emptyStateGlyph?.ToSD() is { } glyph)
        {
            g.DrawImage(glyph, cx - icon / 2, top + (disc - icon) / 2, icon, icon);
        }
        int y = top + disc + gap;
        using (var titleBrush = new SolidBrush(scheme.ForegroundColor.ToSD()))
        {
            g.DrawString(info.Title, titleFont, titleBrush, cx - titleSize.Width / 2, y);
        }
        y += (int) Math.Ceiling(titleSize.Height) + Px(6);
        using (var hintBrush = new SolidBrush(scheme.SecondaryTextColor.ToSD()))
        {
            g.DrawString(info.Hint, _canvas.Font, hintBrush, cx - hintSize.Width / 2, y);
        }
        g.SmoothingMode = old;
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

    private void SetFocusIndex(int index)
    {
        if (_focusIndex == index)
        {
            return;
        }
        _focusIndex = index;
        _canvas.Invalidate();
        _canvas.NotifyFocus(index);
    }

    private void MouseDown(MouseEventArgs e)
    {
        _canvas.Focus();
        _focusCues = false;
        var p = e.Location;
        var lane = LaneAtY(p.Y, false);
        if (lane != null && e.Button == MouseButtons.Left && StripRect(lane).Contains(p) && MaxScrollX(lane) > 0)
        {
            var thumb = ThumbRect(lane)!.Value;
            if (p.X >= thumb.Left && p.X <= thumb.Right)
            {
                _thumbDragLane = lane;
                _thumbDragStartX = p.X;
                _thumbDragStartScroll = lane.ScrollX;
            }
            else
            {
                SetScrollX(lane, lane.ScrollX + (p.X < thumb.Left ? -1 : 1) * ViewWidth * 3 / 4);
            }
            return;
        }
        if (lane?.Section != null && HeaderRect(lane).Contains(p))
        {
            var mark = CollapseMarkFor(HeaderRect(lane));
            if (lane.Section.CanCollapse && p.X <= mark.Right + Px(LeonardoTokens.Space.XS))
            {
                SectionToggled?.Invoke(this, lane.SectionIndex);
            }
            else
            {
                SectionClicked?.Invoke(this, lane.SectionIndex);
            }
            return;
        }
        int item = ItemAt(p);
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
                _bandStart = new Point(p.X, p.Y + _scrollY);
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
            var indices = Enumerable.Range(0, _items.Count).Where(i => IsSelected(i) != (i == item));
            SelectIndices(indices.ToList());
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
        if (_thumbDragLane is { } dragLane)
        {
            int max = MaxScrollX(dragLane);
            int track = ViewWidth - (ThumbRect(dragLane)?.Width ?? 0);
            if (track > 0)
            {
                SetScrollX(dragLane, _thumbDragStartScroll + (int) ((long) (e.X - _thumbDragStartX) * max / track));
            }
            return;
        }
        if (_bandStart != null)
        {
            var before = BandRect();
            _bandEnd = new Point(e.X, e.Y + _scrollY);
            var band = BandRect()!.Value;
            var hit = new List<int>();
            foreach (var lane in VisibleLanes())
            {
                if (!RowRect(lane).IntersectsWith(band))
                {
                    continue;
                }
                for (int k = 0; k < lane.Count; k++)
                {
                    var cell = CellRect(lane.Start + k);
                    cell.Inflate(-_cellPad, -_cellPad);
                    if (cell.IntersectsWith(band))
                    {
                        hit.Add(lane.Start + k);
                    }
                }
            }
            var items = hit.Select(i => _items[i]).ToList();
            Selection = ListSelection.From(_bandBase!.Where(x => !items.Contains(x)).Concat(items));
            _canvas.Invalidate();
            return;
        }
        if (_mouseDownItem != -1 && e.Button == MouseButtons.Left && _behavior.AllowDragDrop)
        {
            // The system's drag size is four pixels whatever the scale, which on a 200 % screen is a
            // twitch of the hand: a click that moves two device pixels would move the selected pages.
            int slack = Math.Max(SystemInformation.DragSize.Width / 2, Px(4));
            if (Math.Abs(e.X - _mouseDown.X) > slack || Math.Abs(e.Y - _mouseDown.Y) > slack)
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
        if (_behavior.UseHandCursor)
        {
            _canvas.Cursor = ItemAt(e.Location) == -1 ? Cursors.Default : Cursors.Hand;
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
        _thumbDragLane = null;
        if (_bandStart != null)
        {
            _bandStart = null;
            _bandBase = null;
            _canvas.Invalidate();
        }
    }

    private void MouseDoubleClick(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left && ItemAt(e.Location) != -1)
        {
            ItemClicked?.Invoke(this, EventArgs.Empty);
        }
    }

    private void MouseWheel(MouseEventArgs e, bool horizontal)
    {
        if (e is HandledMouseEventArgs { Handled: true })
        {
            return; // Ctrl+wheel is the window's zoom.
        }
        int step = Math.Max(1, (_cellHeight + _headerHeight) / 3);
        if (horizontal || (System.Windows.Forms.Control.ModifierKeys & Keys.Shift) != 0)
        {
            if (LaneAtY(e.Y, true) is { } lane)
            {
                // A horizontal wheel reports right as positive; Shift+wheel reports down as negative.
                SetScrollX(lane, lane.ScrollX + (horizontal ? e.Delta : -e.Delta) * step / 120);
            }
        }
        else
        {
            SetScrollY(_scrollY - e.Delta * step / 120);
        }
    }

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
                target = focus < 0 ? 0 : Math.Max(0, focus - 1);
                break;
            case Keys.Right:
                target = focus < 0 ? 0 : Math.Min(_items.Count - 1, focus + 1);
                break;
            case Keys.Up:
                target = focus < 0 ? 0 : InNeighbourLane(focus, -1);
                break;
            case Keys.Down:
                target = focus < 0 ? 0 : InNeighbourLane(focus, 1);
                break;
            case Keys.PageUp:
            case Keys.PageDown:
                int lanes = Math.Max(1, ViewHeight / Math.Max(1, _cellHeight + _headerHeight + _stripHeight + _laneGap));
                target = focus < 0 ? 0 : InNeighbourLane(focus, e.KeyCode == Keys.PageUp ? -lanes : lanes);
                break;
            case Keys.Home:
                target = 0;
                break;
            case Keys.End:
                target = _items.Count - 1;
                break;
            case Keys.Space when e.Control && focus >= 0:
                SelectIndices(Enumerable.Range(0, _items.Count).Where(i => IsSelected(i) != (i == focus)).ToList());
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

    /// <summary>The page in the lane <paramref name="delta"/> rows away that sits closest under this one.</summary>
    private int InNeighbourLane(int index, int delta)
    {
        int laneIndex = Math.Clamp(_laneOfItem[index] + delta, 0, _lanes.Count - 1);
        if (laneIndex == _laneOfItem[index])
        {
            return index;
        }
        var cell = CellRect(index);
        var lane = _lanes[laneIndex];
        int k = CellAtOrAfter(lane, cell.Left + cell.Width / 2 - _marginLeft + lane.ScrollX);
        return lane.Start + (k < 0 ? lane.Count - 1 : k);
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
        _lastDragPoint = _canvas.PointToClient(new Point(e.X, e.Y));
        if (_behavior.ScrollOnDrag)
        {
            _dragScrollTimer.Enabled = true;
        }
        if (e.Effect == DragDropEffects.Move && _items.Count > 0)
        {
            var (_, anchor, after) = GetDragPosition(_lastDragPoint);
            SetDropIndicator(anchor, after);
        }
    }

    private void DragDrop(DragEventArgs e)
    {
        var (index, anchor, _) = GetDragPosition(_canvas.PointToClient(new Point(e.X, e.Y)));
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
            SetScrollY(_scrollY - speed);
        }
        else if (p.Y > ViewHeight - edge)
        {
            SetScrollY(_scrollY + speed);
        }
        if (LaneAtY(p.Y, false) is { } lane)
        {
            if (p.X < edge)
            {
                SetScrollX(lane, lane.ScrollX - speed);
            }
            else if (p.X > ViewWidth - edge)
            {
                SetScrollX(lane, lane.ScrollX + speed);
            }
        }
        if (_dropIndex != -1)
        {
            var (_, anchor, after) = GetDragPosition(p);
            SetDropIndicator(anchor, after);
        }
    }

    /// <summary>
    /// Where a drop would land, in the terms <c>WinFormsListView.GetDragPosition</c> reports it: the
    /// index it inserts at, the item the pointer is over, and which side of it.
    /// </summary>
    private (int Index, int Anchor, bool After) GetDragPosition(Point p)
    {
        if (_items.Count == 0)
        {
            return (0, -1, false);
        }
        var lane = LaneAtY(p.Y, true);
        if (lane == null)
        {
            return (-1, -1, false);
        }
        if (lane.Section != null && p.Y < HeaderRect(lane).Bottom && p.Y >= HeaderRect(lane).Top)
        {
            // A heading means the front of its document.
            return (lane.Start, lane.Start, false);
        }
        int laneX = p.X - _marginLeft + lane.ScrollX;
        int k = CellAtOrAfter(lane, laneX);
        if (k < 0)
        {
            k = lane.Count - 1;
        }
        bool after = laneX > (lane.X[k] + lane.X[k + 1]) / 2;
        int index = lane.Start + k;
        return (after ? index + 1 : index, index, after);
    }

    // ---------- accessibility ----------

    /// <summary>
    /// What a screen reader is told about an item: which page of which document. The grid's items have
    /// no name at all (their label is empty), so this is more than the native control says.
    /// </summary>
    private string AccessibleNameOf(int index)
    {
        var section = _lanes[_laneOfItem[index]].Section;
        if (section is { Collapsed: true })
        {
            return $"{section.Title}, collapsed, {section.CollapsedLabel}";
        }
        return section == null ? $"Page {LabelFor(index)}" : $"Page {LabelFor(index)}, {section.Title}";
    }

    /// <summary>The flat list handed to assistive technology: each heading, then its pages.</summary>
    private List<(Lane Lane, int Item)> BuildAccessibleChildren()
    {
        var list = new List<(Lane, int)>();
        foreach (var lane in _lanes)
        {
            if (lane.Section != null)
            {
                list.Add((lane, -1));
            }
            for (int k = 0; k < lane.Count; k++)
            {
                list.Add((lane, lane.Start + k));
            }
        }
        return list;
    }

    // ---------- measuring (prototype only) ----------

    /// <summary>
    /// With SCANME_LANES_BENCH set to a file path, creating that path with ".go" appended makes the view
    /// scroll itself top to bottom and its widest lane end to end, timing every repaint, and write what
    /// it measured to the path. For the prototype's assessment; not something to ship.
    /// </summary>
    private void StartBenchHook()
    {
        var path = Environment.GetEnvironmentVariable("SCANME_LANES_BENCH");
        if (string.IsNullOrEmpty(path))
        {
            return;
        }
        var timer = new System.Windows.Forms.Timer { Interval = 500 };
        timer.Tick += (_, _) =>
        {
            if (!File.Exists(path + ".go"))
            {
                return;
            }
            File.Delete(path + ".go");
            try
            {
                File.WriteAllText(path, RunBench());
            }
            catch (Exception ex)
            {
                File.WriteAllText(path, ex.ToString());
            }
        };
        timer.Start();
        _canvas.Disposed += (_, _) => timer.Dispose();
    }

    private string RunBench()
    {
        static string Describe(List<double> ms)
        {
            if (ms.Count == 0)
            {
                return "n/a";
            }
            var sorted = ms.OrderBy(x => x).ToList();
            return FormattableString.Invariant(
                $"frames={ms.Count} mean={ms.Average():F2}ms median={sorted[sorted.Count / 2]:F2}ms p95={sorted[(int) (sorted.Count * 0.95)]:F2}ms max={sorted[^1]:F2}ms");
        }
        var sw = new Stopwatch();
        var vertical = new List<double>();
        var painted = new List<int>();
        int maxY = Math.Max(0, _contentHeight - ViewHeight);
        const int frames = 240;
        for (int i = 0; i < frames; i++)
        {
            _scrollY = (int) ((long) maxY * i / (frames - 1));
            _canvas.Invalidate();
            sw.Restart();
            _canvas.Update();
            vertical.Add(sw.Elapsed.TotalMilliseconds);
            painted.Add(_lastPaintedItems);
        }
        _scrollY = 0;
        var horizontal = new List<double>();
        var widest = _lanes.OrderByDescending(MaxScrollX).FirstOrDefault();
        if (widest != null && MaxScrollX(widest) > 0)
        {
            _scrollY = Math.Clamp(widest.Top - _laneGap, 0, maxY);
            int maxX = MaxScrollX(widest);
            for (int i = 0; i < frames; i++)
            {
                widest.ScrollX = (int) ((long) maxX * i / (frames - 1));
                _canvas.Invalidate();
                sw.Restart();
                _canvas.Update();
                horizontal.Add(sw.Elapsed.TotalMilliseconds);
            }
            widest.ScrollX = 0;
        }
        ClampScroll();
        _canvas.Invalidate();
        return $"items={_items.Count} lanes={_lanes.Count} client={_canvas.ClientSize.Width}x{_canvas.ClientSize.Height} " +
               $"scale={_dpiScale} imageSize={_imageSize.Width}\r\n" +
               $"vertical: {Describe(vertical)} itemsPainted(avg)={painted.Average():F1} max={painted.Max()}\r\n" +
               $"horizontal: {Describe(horizontal)}\r\n";
    }

    // ---------- the control ----------

    private sealed class Canvas : Control
    {
        private const int WM_MOUSEHWHEEL = 0x020E;
        private readonly WinFormsLanesView<T> _owner;
        private List<(Lane Lane, int Item)>? _accessibleChildren;

        public Canvas(WinFormsLanesView<T> owner)
        {
            _owner = owner;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw |
                     ControlStyles.Selectable | ControlStyles.StandardClick | ControlStyles.StandardDoubleClick, true);
            AccessibleRole = AccessibleRole.List;
        }

        protected override void OnPaint(PaintEventArgs e) => _owner.Paint(e);

        protected override void OnPaintBackground(PaintEventArgs e)
        {
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            _owner.ClampScroll();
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
            Cursor = Cursors.Default;
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            _owner.MouseWheel(e, false);
        }

        protected override void WndProc(ref Message m)
        {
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

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _owner._dragScrollTimer.Dispose();
                _owner.ClearImages();
            }
            base.Dispose(disposing);
        }

        // ----- accessibility -----

        protected override AccessibleObject CreateAccessibilityInstance() => new CanvasAccessible(this);

        public List<(Lane Lane, int Item)> AccessibleChildren =>
            _accessibleChildren ??= _owner.BuildAccessibleChildren();

        private readonly Dictionary<int, ChildAccessible> _childObjects = new();

        public void ResetAccessibleChildren()
        {
            _accessibleChildren = null;
            _childObjects.Clear();
            if (IsHandleCreated)
            {
                AccessibilityNotifyClients(AccessibleEvents.Reorder, -1);
            }
        }

        private int ChildIdOfItem(int item) => AccessibleChildren.FindIndex(x => x.Item == item);

        public void NotifyFocus(int item)
        {
            if (IsHandleCreated && item >= 0 && ChildIdOfItem(item) is >= 0 and var id)
            {
                AccessibilityNotifyClients(AccessibleEvents.Focus, id);
            }
        }

        public void NotifySelection(int item)
        {
            if (!IsHandleCreated)
            {
                return;
            }
            if (item >= 0 && item < _owner._items.Count && _owner.IsSelected(item) &&
                ChildIdOfItem(item) is >= 0 and var id)
            {
                AccessibilityNotifyClients(AccessibleEvents.Selection, id);
            }
            else
            {
                AccessibilityNotifyClients(AccessibleEvents.SelectionWithin, -1);
            }
        }

        private ChildAccessible? ChildObject(int index)
        {
            if (index < 0 || index >= AccessibleChildren.Count)
            {
                return null;
            }
            if (!_childObjects.TryGetValue(index, out var child))
            {
                child = new ChildAccessible(this, index);
                _childObjects[index] = child;
            }
            return child;
        }

        private sealed class CanvasAccessible(Canvas canvas) : ControlAccessibleObject(canvas)
        {
            public override AccessibleRole Role => AccessibleRole.List;

            public override string Name => canvas.AccessibleName ?? "Pages";

            public override int GetChildCount() => canvas.AccessibleChildren.Count;

            public override AccessibleObject? GetChild(int index) => canvas.ChildObject(index);

            public override AccessibleObject? HitTest(int x, int y)
            {
                var p = canvas.PointToClient(new Point(x, y));
                if (!canvas.ClientRectangle.Contains(p))
                {
                    return null;
                }
                var owner = canvas._owner;
                int item = owner.ItemAt(p);
                if (item != -1)
                {
                    return canvas.ChildObject(canvas.ChildIdOfItem(item));
                }
                var lane = owner.LaneAtY(p.Y, false);
                if (lane?.Section != null && owner.HeaderRect(lane).Contains(p))
                {
                    return canvas.ChildObject(canvas.AccessibleChildren.FindIndex(c => c.Lane == lane && c.Item == -1));
                }
                return this;
            }

            public override AccessibleObject? GetFocused() =>
                canvas.Focused && canvas._owner._focusIndex >= 0
                    ? canvas.ChildObject(canvas.ChildIdOfItem(canvas._owner._focusIndex))
                    : null;

            public override AccessibleObject? GetSelected()
            {
                int first = canvas._owner.FirstSelectedIndex();
                return first < 0 ? null : canvas.ChildObject(canvas.ChildIdOfItem(first));
            }
        }

        /// <summary>A heading or a page, as assistive technology sees it.</summary>
        private sealed class ChildAccessible(Canvas canvas, int index) : AccessibleObject
        {
            private WinFormsLanesView<T> Owner => canvas._owner;
            private (Lane Lane, int Item) Entry =>
                index < canvas.AccessibleChildren.Count ? canvas.AccessibleChildren[index] : default;
            private bool IsHeading => Entry.Item == -1;
            private bool Stale => Entry.Lane == null || (!IsHeading && Entry.Item >= Owner._items.Count);

            public override AccessibleObject Parent => canvas.AccessibilityObject;

            public override AccessibleRole Role => IsHeading ? AccessibleRole.Grouping : AccessibleRole.ListItem;

            public override string? Name
            {
                get
                {
                    if (Stale)
                    {
                        return null;
                    }
                    var section = Entry.Lane.Section;
                    return IsHeading ? $"{section!.Title}, {section.Meta}" : Owner.AccessibleNameOf(Entry.Item);
                }
            }

            public override Rectangle Bounds
            {
                get
                {
                    if (Stale)
                    {
                        return Rectangle.Empty;
                    }
                    var rect = IsHeading ? Owner.HeaderRect(Entry.Lane) : Owner.CellRect(Entry.Item);
                    return canvas.RectangleToScreen(rect);
                }
            }

            public override AccessibleStates State
            {
                get
                {
                    if (Stale)
                    {
                        return AccessibleStates.Unavailable;
                    }
                    var rect = IsHeading ? Owner.HeaderRect(Entry.Lane) : Owner.CellRect(Entry.Item);
                    var state = canvas.ClientRectangle.IntersectsWith(rect)
                        ? AccessibleStates.None
                        : AccessibleStates.Offscreen;
                    if (IsHeading)
                    {
                        var section = Entry.Lane.Section!;
                        if (section.CanCollapse)
                        {
                            state |= section.Collapsed ? AccessibleStates.Collapsed : AccessibleStates.Expanded;
                        }
                        return state;
                    }
                    state |= AccessibleStates.Selectable | AccessibleStates.Focusable;
                    if (Owner._behavior.MultiSelect)
                    {
                        state |= AccessibleStates.MultiSelectable;
                    }
                    if (Owner.IsSelected(Entry.Item))
                    {
                        state |= AccessibleStates.Selected;
                    }
                    if (canvas.Focused && Owner._focusIndex == Entry.Item)
                    {
                        state |= AccessibleStates.Focused;
                    }
                    return state;
                }
            }

            public override string? DefaultAction => Stale
                ? null
                : IsHeading
                    ? Entry.Lane.Section!.CanCollapse ? (Entry.Lane.Section.Collapsed ? "Expand" : "Collapse") : "Select"
                    : "Open";

            public override void DoDefaultAction()
            {
                if (Stale)
                {
                    return;
                }
                if (IsHeading)
                {
                    if (Entry.Lane.Section!.CanCollapse)
                    {
                        Owner.SectionToggled?.Invoke(Owner, Entry.Lane.SectionIndex);
                    }
                    else
                    {
                        Owner.SectionClicked?.Invoke(Owner, Entry.Lane.SectionIndex);
                    }
                    return;
                }
                Owner.SelectIndices([Entry.Item]);
                Owner.ItemClicked?.Invoke(Owner, EventArgs.Empty);
            }

            public override void Select(AccessibleSelection flags)
            {
                if (Stale)
                {
                    return;
                }
                if (IsHeading)
                {
                    Owner.SectionClicked?.Invoke(Owner, Entry.Lane.SectionIndex);
                    return;
                }
                int item = Entry.Item;
                if ((flags & AccessibleSelection.TakeFocus) != 0)
                {
                    canvas.Focus();
                    Owner._focusCues = true;
                    Owner.SetFocusIndex(item);
                    Owner.EnsureVisible(item);
                }
                if ((flags & AccessibleSelection.TakeSelection) != 0)
                {
                    Owner.SelectIndices([item]);
                    Owner._anchorIndex = item;
                }
                if ((flags & AccessibleSelection.AddSelection) != 0 && !Owner.IsSelected(item))
                {
                    Owner.SelectIndices(Enumerable.Range(0, Owner._items.Count)
                        .Where(i => i == item || Owner.IsSelected(i)).ToList());
                }
                if ((flags & AccessibleSelection.RemoveSelection) != 0 && Owner.IsSelected(item))
                {
                    Owner.SelectIndices(Enumerable.Range(0, Owner._items.Count)
                        .Where(i => i != item && Owner.IsSelected(i)).ToList());
                }
                if ((flags & AccessibleSelection.ExtendSelection) != 0)
                {
                    Owner.SelectRange(Owner._anchorIndex < 0 ? item : Owner._anchorIndex, item);
                }
            }

            public override AccessibleObject? Navigate(AccessibleNavigation direction) => direction switch
            {
                AccessibleNavigation.Next or AccessibleNavigation.Right or AccessibleNavigation.Down =>
                    canvas.ChildObject(index + 1),
                AccessibleNavigation.Previous or AccessibleNavigation.Left or AccessibleNavigation.Up =>
                    canvas.ChildObject(index - 1),
                _ => null
            };
        }
    }
}
