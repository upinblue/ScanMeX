using Eto.Drawing;

namespace NAPS2.EtoForms.Widgets;

/// <summary>
/// Where everything is in the lanes view of the page canvas: one row of pages per section, each row
/// scrolling sideways on its own, the rows stacked and scrolling together.
/// </summary>
/// <remarks>
/// Kept apart from the control that draws it, and free of anything from a UI toolkit but a rectangle,
/// because this is the part the native list view used to answer for and that now has to be right by
/// hand: which page is under the pointer, and -- above all -- what a drop at a given point means. The
/// grid reports a drop as an insert position plus the page the pointer was over (see
/// <see cref="DropEventArgs.AnchorIndex"/>); <see cref="DropPosition"/> has to report the same two
/// numbers for the same gesture, or a page dragged between two documents joins the wrong one with
/// nothing on screen saying so. All coordinates are device pixels relative to the control.
/// </remarks>
public sealed class LaneLayout
{
    /// <param name="HeaderHeight">The band a section's heading is drawn in.</param>
    /// <param name="CellHeight">The height of the row of pages.</param>
    /// <param name="StripHeight">The band under the pages that shows how far a lane is scrolled.</param>
    /// <param name="LaneGap">The space above the first lane and between two lanes.</param>
    /// <param name="Margin">The space before a lane's first page and after its last.</param>
    /// <param name="BottomMargin">Room to scroll the last lane clear of what is laid over the canvas.</param>
    public sealed record Metrics(int HeaderHeight, int CellHeight, int StripHeight, int LaneGap, int Margin,
        int BottomMargin = 0);

    public sealed class Lane
    {
        internal Lane(int index, ListViewSection? section, int sectionIndex, int start, int count)
        {
            Index = index;
            Section = section;
            SectionIndex = sectionIndex;
            Start = start;
            Count = count;
            X = new int[count + 1];
        }

        /// <summary>The lane's place among the lanes.</summary>
        public int Index { get; }

        /// <summary>The section the lane shows, or null for pages that belong to none.</summary>
        public ListViewSection? Section { get; }

        /// <summary>The section's index in the list the layout was built from, or -1.</summary>
        public int SectionIndex { get; }

        public int Start { get; }

        public int Count { get; }

        public int End => Start + Count - 1;

        /// <summary>The top of the lane, in content coordinates -- before vertical scrolling.</summary>
        public int Top { get; internal set; }

        /// <summary>The left edge of each cell relative to the first; one more entry than cells.</summary>
        public int[] X { get; }

        public int ScrollX { get; internal set; }

        public int ContentWidth => X[Count];

        /// <summary>What a lane is recognised by after the layout is rebuilt, to keep its scroll position.</summary>
        public string Key => Section?.DocumentId?.ToString() ?? "#" + Start;
    }

    private readonly Metrics _metrics;
    private readonly IReadOnlyList<ListViewSection> _sections;
    private readonly Func<int, int> _cellWidth;
    private readonly List<Lane> _lanes = [];
    private readonly List<ListViewSection> _truncated = [];
    private int[] _laneOfItem = [];

    private LaneLayout(Metrics metrics, IReadOnlyList<ListViewSection> sections, Func<int, int> cellWidth)
    {
        _metrics = metrics;
        _sections = sections;
        _cellWidth = cellWidth;
    }

    /// <summary>
    /// Lays the items out under the given sections. Items no section covers get a lane without a
    /// heading, in their place. The scroll positions and the viewport are taken over from
    /// <paramref name="previous"/>, lane by lane.
    /// </summary>
    /// <remarks>
    /// With no section at all -- pages that belong to no document, because they were imported or
    /// because the profile does not separate -- there is nothing for a row to be: one lane of every
    /// page would be an endless row with a scroll bar. The pages wrap into rows of whatever fits the
    /// view instead (<see cref="IsWrapped"/>), the way the grid shows them, and the rows follow the
    /// view's width. They are lanes like any other, so everything that addresses a lane -- hit
    /// testing, the drop position, the arrow keys -- needs no case of its own.
    /// </remarks>
    public static LaneLayout Build(IReadOnlyList<ListViewSection> sections, int itemCount, Func<int, int> cellWidth,
        Metrics metrics, LaneLayout? previous = null)
    {
        var layout = new LaneLayout(metrics, sections, cellWidth) { ItemCount = itemCount };
        if (previous != null)
        {
            layout.ViewWidth = previous.ViewWidth;
            layout.ViewHeight = previous.ViewHeight;
            layout.ScrollY = previous.ScrollY;
        }
        layout.Rebuild();
        if (previous != null)
        {
            layout.TakeScrollPositions(previous);
            layout.SetViewport(previous.ViewWidth, previous.ViewHeight);
        }
        return layout;
    }

    /// <summary>Whether the pages are wrapped into rows because no section says what a row would be.</summary>
    public bool IsWrapped { get; private set; }

    private void TakeScrollPositions(LaneLayout previous)
    {
        var scroll = new Dictionary<string, int>();
        foreach (var lane in previous._lanes)
        {
            scroll[lane.Key] = lane.ScrollX;
        }
        foreach (var lane in _lanes)
        {
            lane.ScrollX = scroll.GetValueOrDefault(lane.Key);
        }
    }

    private void Rebuild()
    {
        _lanes.Clear();
        _truncated.Clear();
        int next = 0;
        void Add(ListViewSection? section, int sectionIndex, int start, int count) =>
            _lanes.Add(new Lane(_lanes.Count, section, sectionIndex, start, count));

        foreach (var (section, i) in _sections.Select((s, i) => (s, i)).OrderBy(x => x.s.StartIndex))
        {
            if (section.Count <= 0 || section.StartIndex < next)
            {
                continue;
            }
            if (section.StartIndex >= ItemCount)
            {
                _truncated.Add(section);
                continue;
            }
            if (section.StartIndex > next)
            {
                Add(null, -1, next, section.StartIndex - next);
            }
            int count = Math.Min(section.Count, ItemCount - section.StartIndex);
            if (count < section.Count)
            {
                _truncated.Add(section);
            }
            Add(section, i, section.StartIndex, count);
            next = section.StartIndex + count;
        }
        IsWrapped = _lanes.Count == 0 && ItemCount > 0;
        if (IsWrapped)
        {
            // Greedily, at least one page to a row; a page wider than the view gets a row to itself and
            // scrolls like any lane.
            int available = ViewWidth - 2 * _metrics.Margin;
            int rowStart = 0, rowWidth = 0;
            for (int i = 0; i < ItemCount; i++)
            {
                int width = Math.Max(1, _cellWidth(i));
                if (i > rowStart && rowWidth + width > available)
                {
                    Add(null, -1, rowStart, i - rowStart);
                    rowStart = i;
                    rowWidth = 0;
                }
                rowWidth += width;
            }
            Add(null, -1, rowStart, ItemCount - rowStart);
        }
        else if (next < ItemCount)
        {
            Add(null, -1, next, ItemCount - next);
        }

        _laneOfItem = new int[ItemCount];
        int y = _metrics.LaneGap;
        foreach (var lane in _lanes)
        {
            lane.Top = y;
            for (int k = 0; k < lane.Count; k++)
            {
                _laneOfItem[lane.Start + k] = lane.Index;
                lane.X[k + 1] = lane.X[k] + Math.Max(1, _cellWidth(lane.Start + k));
            }
            y += LaneHeight(lane) + _metrics.LaneGap;
        }
        ContentHeight = y + _metrics.BottomMargin;
    }

    public IReadOnlyList<Lane> Lanes => _lanes;

    /// <summary>
    /// Sections that name items the canvas does not hold. Never, as long as the sections are built over
    /// the pages the canvas was brought to; reported so the view can say so instead of drawing a page
    /// under no document in silence.
    /// </summary>
    public IReadOnlyList<ListViewSection> Truncated => _truncated;

    public int ItemCount { get; private init; }

    public int ContentHeight { get; private set; }

    public int ScrollY { get; private set; }

    /// <summary>The width the lanes can use: the control's, less its vertical scroll bar.</summary>
    public int ViewWidth { get; private set; } = 1;

    public int ViewHeight { get; private set; } = 1;

    public int MaxScrollY => Math.Max(0, ContentHeight - ViewHeight);

    public int MaxScrollX(Lane lane) => Math.Max(0, 2 * _metrics.Margin + lane.ContentWidth - ViewWidth);

    public int HeaderHeight(Lane lane) => lane.Section != null ? _metrics.HeaderHeight : 0;

    /// <summary>The band under a lane's pages for its scroll bar; wrapped rows never scroll, so have none.</summary>
    public int StripHeightOf(Lane lane) => IsWrapped ? 0 : _metrics.StripHeight;

    public int LaneHeight(Lane lane) => HeaderHeight(lane) + _metrics.CellHeight + StripHeightOf(lane);

    public Lane LaneOf(int index) => _lanes[_laneOfItem[index]];

    /// <summary>How many lanes fit in the view, for Page Up and Page Down; at least one.</summary>
    public int LanesPerPage =>
        Math.Max(1, ViewHeight / Math.Max(1, _metrics.HeaderHeight + _metrics.CellHeight + _metrics.StripHeight +
                                             _metrics.LaneGap));

    /// <summary>Sets the size of the view and brings every scroll position back inside it.</summary>
    /// <returns>
    /// Whether the lanes themselves changed, which only wrapped rows do when the width does -- the caller
    /// has to treat that like any other change to the items.
    /// </returns>
    public bool SetViewport(int width, int height)
    {
        int oldWidth = ViewWidth;
        ViewWidth = Math.Max(1, width);
        ViewHeight = Math.Max(1, height);
        bool reflowed = false;
        if (IsWrapped && ViewWidth != oldWidth)
        {
            var before = _lanes.Select(x => (x.Start, x.Count)).ToList();
            var old = new LaneLayout(_metrics, _sections, _cellWidth);
            old._lanes.AddRange(_lanes);
            Rebuild();
            TakeScrollPositions(old);
            reflowed = !before.SequenceEqual(_lanes.Select(x => (x.Start, x.Count)));
        }
        ScrollY = Math.Clamp(ScrollY, 0, MaxScrollY);
        foreach (var lane in _lanes)
        {
            lane.ScrollX = Math.Clamp(lane.ScrollX, 0, MaxScrollX(lane));
        }
        return reflowed;
    }

    /// <returns>Whether the position changed.</returns>
    public bool SetScrollY(int value)
    {
        value = Math.Clamp(value, 0, MaxScrollY);
        if (value == ScrollY)
        {
            return false;
        }
        ScrollY = value;
        return true;
    }

    /// <returns>Whether the position changed.</returns>
    public bool SetScrollX(Lane lane, int value)
    {
        value = Math.Clamp(value, 0, MaxScrollX(lane));
        if (value == lane.ScrollX)
        {
            return false;
        }
        lane.ScrollX = value;
        return true;
    }

    public Rectangle LaneRect(Lane lane) => new(0, lane.Top - ScrollY, ViewWidth, LaneHeight(lane));

    public Rectangle HeaderRect(Lane lane) => new(0, lane.Top - ScrollY, ViewWidth, HeaderHeight(lane));

    public Rectangle RowRect(Lane lane) =>
        new(0, lane.Top - ScrollY + HeaderHeight(lane), ViewWidth, _metrics.CellHeight);

    public Rectangle StripRect(Lane lane) =>
        new(0, lane.Top - ScrollY + HeaderHeight(lane) + _metrics.CellHeight, ViewWidth, StripHeightOf(lane));

    /// <summary>
    /// The length of a lane's scroll thumb: the share of the lane that is in view, but never shorter than
    /// <paramref name="minLength"/> -- what a pointer can still take hold of.
    /// </summary>
    private int ThumbLength(Lane lane, int minLength)
    {
        int width = ViewWidth;
        long total = MaxScrollX(lane) + (long) ViewWidth;
        return (int) Math.Clamp(width * (long) ViewWidth / total, Math.Min(minLength, width), width);
    }

    /// <summary>
    /// The thumb of a lane's scroll bar, drawn in the middle of its strip, or null when the lane does not
    /// scroll. The strip is the bar's hit area; the thumb is only what is drawn in it.
    /// </summary>
    public Rectangle? Thumb(Lane lane, int thickness, int minLength)
    {
        int max = MaxScrollX(lane);
        var strip = StripRect(lane);
        if (max <= 0 || strip.Height <= 0)
        {
            return null;
        }
        int length = ThumbLength(lane, minLength);
        int x = strip.Left + (int) ((long) (strip.Width - length) * lane.ScrollX / max);
        thickness = Math.Min(thickness, strip.Height);
        return new Rectangle(x, strip.Top + (strip.Height - thickness) / 2, length, thickness);
    }

    /// <summary>
    /// Where a lane scrolls to when its thumb, taken hold of at <paramref name="startScroll"/>, is dragged
    /// <paramref name="dx"/> pixels: the thumb's whole track is the lane's whole range.
    /// </summary>
    public int ScrollForThumbDrag(Lane lane, int startScroll, int dx, int minLength)
    {
        int track = ViewWidth - ThumbLength(lane, minLength);
        return track <= 0 ? startScroll : startScroll + (int) ((long) dx * MaxScrollX(lane) / track);
    }

    /// <summary>The cell of an item. It may lie outside the view, on any side.</summary>
    public Rectangle CellRect(int index)
    {
        var lane = LaneOf(index);
        int k = index - lane.Start;
        return new Rectangle(_metrics.Margin + lane.X[k] - lane.ScrollX, lane.Top - ScrollY + HeaderHeight(lane),
            lane.X[k + 1] - lane.X[k], _metrics.CellHeight);
    }

    /// <summary>Whether any part of the item's cell is inside the view.</summary>
    public bool IsOnScreen(int index) => CellRect(index).Intersects(new Rectangle(0, 0, ViewWidth, ViewHeight));

    /// <summary>The lanes that are at least partly inside the view, top to bottom.</summary>
    public IEnumerable<Lane> VisibleLanes()
    {
        foreach (var lane in _lanes)
        {
            int top = lane.Top - ScrollY;
            if (top >= ViewHeight)
            {
                yield break;
            }
            if (top + LaneHeight(lane) > 0)
            {
                yield return lane;
            }
        }
    }

    /// <summary>
    /// The cells of a lane that are at least partly inside the view, as positions within the lane:
    /// the first, and one past the last.
    /// </summary>
    public (int First, int End) VisibleCells(Lane lane)
    {
        int first = CellAtOrAfter(lane, lane.ScrollX - _metrics.Margin);
        if (first < 0)
        {
            return (lane.Count, lane.Count);
        }
        int end = CellAtOrAfter(lane, lane.ScrollX - _metrics.Margin + ViewWidth - 1);
        return (first, end < 0 ? lane.Count : end + 1);
    }

    /// <summary>
    /// The lane at a height in the view. A point above the first lane, below the last or in the gap
    /// between two belongs to none -- unless <paramref name="clamp"/> asks for the nearest, in which
    /// case a gap belongs to the lane above it.
    /// </summary>
    public Lane? LaneAt(int y, bool clamp)
    {
        if (_lanes.Count == 0)
        {
            return null;
        }
        int contentY = y + ScrollY;
        foreach (var lane in _lanes)
        {
            if (contentY < lane.Top)
            {
                return clamp ? (lane.Index == 0 ? lane : _lanes[lane.Index - 1]) : null;
            }
            if (contentY < lane.Top + LaneHeight(lane))
            {
                return lane;
            }
        }
        return clamp ? _lanes[^1] : null;
    }

    /// <summary>The lane whose heading is at the point, or null.</summary>
    public Lane? HeaderAt(int x, int y)
    {
        var lane = LaneAt(y, false);
        return lane?.Section != null && HeaderRect(lane).Contains(x, y) ? lane : null;
    }

    /// <summary>The item whose cell is at the point, or -1.</summary>
    public int ItemAt(int x, int y)
    {
        var lane = LaneAt(y, false);
        if (lane == null || !RowRect(lane).Contains(x, y))
        {
            return -1;
        }
        int laneX = x - _metrics.Margin + lane.ScrollX;
        if (laneX < 0)
        {
            return -1;
        }
        int k = CellAtOrAfter(lane, laneX);
        return k < 0 ? -1 : lane.Start + k;
    }

    /// <summary>
    /// Where a drop at the point would land: the index it inserts at, the item the pointer is over, and
    /// which side of that item it is on.
    /// </summary>
    /// <remarks>
    /// The same answer the grid gives. Over the left half of a page: before it, with that page as the
    /// anchor -- so the dropped pages join its document. Over the right half: after it, same anchor.
    /// Past a lane's last page: after that page, so they join the lane's document rather than the next
    /// one, although the insert index is the next document's first. On a heading: the front of its
    /// document. Between or outside the lanes: the nearest lane.
    /// </remarks>
    public (int Index, int Anchor, bool After) DropPosition(int x, int y)
    {
        if (ItemCount == 0)
        {
            return (0, -1, false);
        }
        var lane = LaneAt(y, true);
        if (lane == null)
        {
            return (-1, -1, false);
        }
        var header = HeaderRect(lane);
        if (lane.Section != null && y >= header.Top && y < header.Bottom)
        {
            return (lane.Start, lane.Start, false);
        }
        int laneX = x - _metrics.Margin + lane.ScrollX;
        int k = CellAtOrAfter(lane, laneX);
        if (k < 0)
        {
            k = lane.Count - 1;
        }
        bool after = laneX > (lane.X[k] + lane.X[k + 1]) / 2;
        int index = lane.Start + k;
        return (after ? index + 1 : index, index, after);
    }

    /// <summary>
    /// The item in the lane <paramref name="laneDelta"/> rows away that is nearest under or over the
    /// given one as they stand on screen; the item itself when there is no such lane.
    /// </summary>
    public int Neighbour(int index, int laneDelta)
    {
        var from = LaneOf(index);
        var to = _lanes[Math.Clamp(from.Index + laneDelta, 0, _lanes.Count - 1)];
        if (to == from)
        {
            return index;
        }
        var cell = CellRect(index);
        int k = CellAtOrAfter(to, cell.Left + cell.Width / 2 - _metrics.Margin + to.ScrollX);
        return to.Start + (k < 0 ? to.Count - 1 : k);
    }

    /// <summary>
    /// A point's x in a view <paramref name="width"/> wide, mirrored for a language that reads right to left.
    /// The layout counts from the start of a lane; the view turns what the pointer says into that with
    /// this, and what the layout says back into the screen with <see cref="Mirror(Rectangle,int)"/>.
    /// </summary>
    public static int MirrorX(int x, int width) => width - 1 - x;

    /// <summary>A rectangle mirrored in a view <paramref name="width"/> wide; the counterpart to <see cref="MirrorX"/>.</summary>
    public static Rectangle Mirror(Rectangle rect, int width) =>
        new(width - rect.Right, rect.Top, rect.Width, rect.Height);

    /// <summary>A touch pan in progress: where it started, and which way it has been locked.</summary>
    public sealed class Pan
    {
        internal Pan(Lane? lane, int scrollX, int scrollY)
        {
            Lane = lane;
            StartScrollX = scrollX;
            StartScrollY = scrollY;
        }

        /// <summary>The lane the finger came down on, or the nearest one; what a sideways pan scrolls.</summary>
        public Lane? Lane { get; }

        public int StartScrollX { get; }

        public int StartScrollY { get; }

        /// <summary>Null until the finger has moved far enough to say which way it means.</summary>
        public bool? Horizontal { get; internal set; }
    }

    /// <summary>Starts a touch pan at a point in the view.</summary>
    public Pan BeginPan(int y)
    {
        var lane = LaneAt(y, true);
        return new Pan(lane, lane?.ScrollX ?? 0, ScrollY);
    }

    /// <summary>
    /// Follows the finger of a touch pan: the content moves with it, sideways in the lane it started on
    /// or up and down over all of them -- one or the other, decided by the first movement larger than
    /// <paramref name="slop"/>, the way a list scrolls on a phone. A row of pages that also drifted
    /// up and down under a sideways swipe would be impossible to read while it moves.
    /// </summary>
    /// <param name="dx">How far the finger has moved since the pan began, in logical coordinates --
    /// towards the end of a lane is positive, whichever way the language reads.</param>
    /// <param name="dy">How far it has moved down since the pan began.</param>
    /// <returns>Whether anything scrolled.</returns>
    public bool MovePan(Pan pan, int dx, int dy, int slop)
    {
        if (pan.Horizontal == null)
        {
            if (Math.Max(Math.Abs(dx), Math.Abs(dy)) <= slop)
            {
                return false;
            }
            pan.Horizontal = Math.Abs(dx) > Math.Abs(dy);
        }
        if (pan.Horizontal == true)
        {
            // The lane may have been rebuilt under the finger by a page arriving; it is the same lane
            // as long as it shows the same document.
            var lane = pan.Lane == null ? null : _lanes.FirstOrDefault(x => x.Key == pan.Lane.Key);
            return lane != null && SetScrollX(lane, pan.StartScrollX - dx);
        }
        return SetScrollY(pan.StartScrollY - dy);
    }

    /// <summary>
    /// Scrolls as little as it takes to bring an item's lane, heading included, and the item itself
    /// into the view.
    /// </summary>
    /// <returns>Whether anything scrolled.</returns>
    public bool EnsureVisible(int index)
    {
        if (index < 0 || index >= ItemCount)
        {
            return false;
        }
        bool changed = false;
        var lane = LaneOf(index);
        if (lane.Top - _metrics.LaneGap < ScrollY)
        {
            changed |= SetScrollY(lane.Top - _metrics.LaneGap);
        }
        else if (lane.Top + LaneHeight(lane) > ScrollY + ViewHeight)
        {
            changed |= SetScrollY(lane.Top + LaneHeight(lane) - ViewHeight);
        }
        int k = index - lane.Start;
        if (lane.X[k] < lane.ScrollX)
        {
            changed |= SetScrollX(lane, lane.X[k]);
        }
        else if (lane.X[k + 1] + 2 * _metrics.Margin > lane.ScrollX + ViewWidth)
        {
            changed |= SetScrollX(lane, lane.X[k + 1] + 2 * _metrics.Margin - ViewWidth);
        }
        return changed;
    }

    /// <summary>
    /// The first cell of a lane whose right edge lies past the given offset from the lane's first
    /// cell, or -1 when the offset is past the last cell.
    /// </summary>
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
}
