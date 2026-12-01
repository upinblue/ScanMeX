#nullable enable
using Eto.Drawing;
using NAPS2.EtoForms.Widgets;
using Xunit;

namespace NAPS2.Lib.Tests.EtoForms;

/// <summary>
/// Where things are in the lanes view of the canvas, and what a point in it means. The native list view
/// answered these questions for the grid; here they are answered by hand, so they are pinned -- above
/// all the drop position, where a wrong answer files a page under the wrong document.
/// </summary>
public class LaneLayoutTests
{
    // A heading of 30, pages of 100, a scroll strip of 10: a lane with a heading is 140 high. Lanes are
    // 10 apart and start 10 from the left; every page is 50 wide unless a test says otherwise.
    private static readonly LaneLayout.Metrics Metrics = new(30, 100, 10, 10, 10);

    private static readonly Guid A = Guid.NewGuid(), B = Guid.NewGuid(), C = Guid.NewGuid();

    private static ListViewSection Section(string title, int start, int count, Guid? id = null) =>
        new(title, "", Colors.Black, start, count, DocumentId: id);

    /// <summary>A of 4 pages at y 10, B of 2 at y 160, C of 10 at y 310, in a view of 400 x 300.</summary>
    private static LaneLayout ThreeDocuments(int viewWidth = 400, int viewHeight = 300)
    {
        var layout = LaneLayout.Build([Section("A", 0, 4, A), Section("B", 4, 2, B), Section("C", 6, 10, C)],
            16, _ => 50, Metrics);
        layout.SetViewport(viewWidth, viewHeight);
        return layout;
    }

    [Fact]
    public void EverySectionIsOneLane()
    {
        var layout = ThreeDocuments();

        Assert.Equal([(0, 4), (4, 2), (6, 10)], layout.Lanes.Select(x => (x.Start, x.Count)));
        Assert.Equal([0, 1, 2], layout.Lanes.Select(x => x.SectionIndex));
        Assert.Equal([10, 160, 310], layout.Lanes.Select(x => x.Top));
        Assert.Equal(460, layout.ContentHeight);
        Assert.Empty(layout.Truncated);
    }

    [Fact]
    public void PagesOutsideEverySectionGetALaneWithoutAHeadingWhereTheyAre()
    {
        var layout = LaneLayout.Build([Section("B", 4, 2)], 8, _ => 50, Metrics);

        Assert.Equal([(0, 4), (4, 2), (6, 2)], layout.Lanes.Select(x => (x.Start, x.Count)));
        Assert.Equal([null, "B", null], layout.Lanes.Select(x => x.Section?.Title));
        Assert.Equal(110, layout.LaneHeight(layout.Lanes[0]));
        Assert.Equal(140, layout.LaneHeight(layout.Lanes[1]));
    }

    /// <summary>
    /// No documents -- imported pages, or a profile that does not separate -- leaves nothing for a row to
    /// be, and every page in one lane is an endless row. They wrap into rows that fit instead.
    /// </summary>
    [Fact]
    public void NoSectionsAtAllWrapsThePagesIntoRowsThatFit()
    {
        var layout = LaneLayout.Build([], 5, _ => 50, Metrics);
        layout.SetViewport(220, 300);

        Assert.True(layout.IsWrapped);
        // 220 less a margin at each end leaves 200: four pages of 50 to a row.
        Assert.Equal([(0, 4), (4, 1)], layout.Lanes.Select(x => (x.Start, x.Count)));
        Assert.All(layout.Lanes, x => Assert.Null(x.Section));
        Assert.All(layout.Lanes, x => Assert.Equal(0, layout.MaxScrollX(x)));
        // Nothing scrolls, so there is no strip for a scroll bar, and no heading either.
        Assert.Equal(100, layout.LaneHeight(layout.Lanes[0]));
        Assert.Equal([10, 120], layout.Lanes.Select(x => x.Top));
    }

    [Fact]
    public void SectionsMeanNothingIsWrapped()
    {
        Assert.False(ThreeDocuments().IsWrapped);
        Assert.False(LaneLayout.Build([Section("B", 4, 2)], 8, _ => 50, Metrics).IsWrapped);
    }

    [Fact]
    public void WrappedRowsFollowTheWidthOfTheView()
    {
        var layout = LaneLayout.Build([], 5, _ => 50, Metrics);
        layout.SetViewport(220, 300);

        // Narrower: two to a row, three rows. The caller is told the lanes changed.
        Assert.True(layout.SetViewport(120, 300));
        Assert.Equal([(0, 2), (2, 2), (4, 1)], layout.Lanes.Select(x => (x.Start, x.Count)));
        Assert.Equal(340, layout.ContentHeight);
        // The same width again, or a change that breaks the rows in the same places, is not news.
        Assert.False(layout.SetViewport(120, 500));
        Assert.False(layout.SetViewport(130, 500));
        // Wider than all five: one row.
        Assert.True(layout.SetViewport(400, 300));
        Assert.Equal([(0, 5)], layout.Lanes.Select(x => (x.Start, x.Count)));
    }

    [Fact]
    public void APageWiderThanTheViewGetsARowOfItsOwnAndScrollsLikeALane()
    {
        var layout = LaneLayout.Build([], 3, i => i == 1 ? 300 : 50, Metrics);
        layout.SetViewport(220, 300);

        Assert.Equal([(0, 1), (1, 1), (2, 1)], layout.Lanes.Select(x => (x.Start, x.Count)));
        Assert.Equal([0, 100, 0], layout.Lanes.Select(x => layout.MaxScrollX(x)));
    }

    /// <summary>
    /// Wrapped rows are lanes like any other, so a drop means what it does anywhere else: before or
    /// after the page it is over, and past the end of a row after that row's last page.
    /// </summary>
    [Fact]
    public void ADropInAWrappedLayoutMeansWhatItMeansInALane()
    {
        var layout = LaneLayout.Build([], 5, _ => 50, Metrics);
        layout.SetViewport(220, 300);

        // Second row, left half of its only page.
        Assert.Equal((4, 4, false), layout.DropPosition(20, 150));
        // First row, right half of its last page (160..210), and past it.
        Assert.Equal((4, 3, true), layout.DropPosition(200, 50));
        Assert.Equal((4, 3, true), layout.DropPosition(215, 50));
        // The left half of the first page.
        Assert.Equal((0, 0, false), layout.DropPosition(15, 50));
    }

    [Fact]
    public void DownFromAWrappedRowGoesToThePageUnderIt()
    {
        var layout = LaneLayout.Build([], 6, _ => 50, Metrics);
        layout.SetViewport(220, 300);

        // Rows of four and two: page 1 is over page 5, and page 3 is past the end of the second row.
        Assert.Equal(5, layout.Neighbour(1, 1));
        Assert.Equal(5, layout.Neighbour(3, 1));
        Assert.Equal(1, layout.Neighbour(5, -1));
    }

    [Fact]
    public void ARowKeepsItsScrollPositionAcrossAReflow()
    {
        var layout = LaneLayout.Build([], 3, i => i == 1 ? 300 : 50, Metrics);
        layout.SetViewport(220, 300);
        layout.SetScrollX(layout.Lanes[1], 60);

        layout.SetViewport(240, 300);

        Assert.Equal(60, layout.Lanes[1].ScrollX);
    }

    [Fact]
    public void TheThumbIsAShareOfTheStripAsLongAsTheShareOfTheLaneInView()
    {
        var layout = ThreeDocuments();
        var lane = layout.Lanes[2];

        // 10 pages of 50 and 10 of margin at each end is 520 against 400 in view: 120 to scroll.
        Assert.Equal(120, layout.MaxScrollX(lane));
        var thumb = layout.Thumb(lane, 3, 32)!.Value;
        Assert.Equal(307, thumb.Width);
        Assert.Equal(3, thumb.Height);
        var strip = layout.StripRect(lane);
        // Centred in the strip, which is the hit area and ten high.
        Assert.Equal(strip.Top + 3, thumb.Top);
        Assert.Equal(strip.Left, thumb.Left);

        layout.SetScrollX(lane, 120);
        Assert.Equal(strip.Right, layout.Thumb(lane, 3, 32)!.Value.Right);
    }

    [Fact]
    public void TheThumbIsNeverShorterThanAPointerCanTakeHoldOf()
    {
        var layout = LaneLayout.Build([Section("A", 0, 400)], 400, _ => 50, Metrics);
        layout.SetViewport(400, 300);

        Assert.Equal(32, layout.Thumb(layout.Lanes[0], 3, 32)!.Value.Width);
    }

    [Fact]
    public void ALaneThatFitsHasNoThumb()
    {
        var layout = ThreeDocuments();

        Assert.Null(layout.Thumb(layout.Lanes[0], 3, 32));
        Assert.Null(layout.Thumb(layout.Lanes[1], 3, 32));
    }

    [Fact]
    public void DraggingTheThumbAcrossItsTrackScrollsTheWholeLane()
    {
        var layout = ThreeDocuments();
        var lane = layout.Lanes[2];

        // The thumb is 307 of 400 wide, so it has 93 to travel for the 120 of scroll.
        Assert.Equal(120, layout.ScrollForThumbDrag(lane, 0, 93, 32));
        Assert.Equal(59, layout.ScrollForThumbDrag(lane, 0, 46, 32));
        Assert.Equal(0, layout.ScrollForThumbDrag(lane, 120, -93, 32));
    }

    /// <summary>
    /// The canvas trails the image list while a scan arrives. A section naming pages that are not there
    /// yet is cut to the ones that are, and reported so the view can say so.
    /// </summary>
    [Fact]
    public void ASectionReachingPastTheLastPageIsCutAndReported()
    {
        var layout = LaneLayout.Build([Section("A", 0, 6), Section("B", 6, 2)], 4, _ => 50, Metrics);

        var lane = Assert.Single(layout.Lanes);
        Assert.Equal(4, lane.Count);
        Assert.Equal(["A", "B"], layout.Truncated.Select(x => x.Title));
    }

    [Fact]
    public void PagesAreAsWideAsTheyAreToldToBe()
    {
        var layout = LaneLayout.Build([Section("A", 0, 3)], 3, i => i == 1 ? 120 : 50, Metrics);
        layout.SetViewport(400, 300);

        Assert.Equal(new Rectangle(10, 40, 50, 100), layout.CellRect(0));
        Assert.Equal(new Rectangle(60, 40, 120, 100), layout.CellRect(1));
        Assert.Equal(new Rectangle(180, 40, 50, 100), layout.CellRect(2));
    }

    [Theory]
    [InlineData(115, 50, 2)] // inside the third page of A
    [InlineData(10, 40, 0)] // the first pixel of the first page
    [InlineData(115, 20, -1)] // the heading
    [InlineData(5, 50, -1)] // the margin before the first page
    [InlineData(215, 50, -1)] // past A's last page
    [InlineData(115, 145, -1)] // the scroll strip
    [InlineData(115, 155, -1)] // the gap between A and B
    [InlineData(15, 200, 4)] // the first page of B
    public void ThePageUnderAPoint(int x, int y, int expected)
    {
        Assert.Equal(expected, ThreeDocuments().ItemAt(x, y));
    }

    [Fact]
    public void ALaneScrolledSidewaysMovesOnlyItsOwnPages()
    {
        var layout = ThreeDocuments(viewHeight: 500);
        Assert.True(layout.SetScrollX(layout.Lanes[2], 100));

        Assert.Equal(8, layout.ItemAt(15, 350));
        Assert.Equal(0, layout.ItemAt(15, 50));
        Assert.Equal(new Rectangle(-90, 340, 50, 100), layout.CellRect(6));
    }

    [Fact]
    public void ScrollingDownMovesEveryLane()
    {
        var layout = ThreeDocuments();
        layout.SetScrollY(150);

        Assert.Equal(-1, layout.ItemAt(15, 20));
        Assert.Equal(4, layout.ItemAt(15, 50));
        Assert.Equal(6, layout.ItemAt(15, 200));
    }

    /// <summary>
    /// The boundary between two documents is one insert index. Which of the two the pages join is said
    /// by the page the pointer is over -- exactly as the grid reports it.
    /// </summary>
    [Fact]
    public void TheSameInsertIndexMeansTheDocumentOfThePageUnderThePointer()
    {
        var layout = ThreeDocuments();

        // The left half of B's first page: into B.
        Assert.Equal((4, 4, false), layout.DropPosition(20, 200));
        // The right half of A's last page: the same index, into A.
        Assert.Equal((4, 3, true), layout.DropPosition(200, 50));
    }

    [Theory]
    [InlineData(70, 50, 1, 1, false)] // left half of A's second page
    [InlineData(100, 50, 2, 1, true)] // right half of it
    [InlineData(350, 50, 4, 3, true)] // the empty space after A's last page still means A
    [InlineData(2, 50, 0, 0, false)] // the margin before A's first page
    [InlineData(200, 170, 4, 4, false)] // B's heading: the front of B
    [InlineData(200, 20, 0, 0, false)] // A's heading
    [InlineData(200, 145, 4, 3, true)] // A's scroll strip belongs to A
    [InlineData(200, 155, 4, 3, true)] // the gap under A belongs to A too
    [InlineData(200, 3, 4, 3, true)] // above the first lane: the first lane
    public void WhereADropLands(int x, int y, int index, int anchor, bool after)
    {
        Assert.Equal((index, anchor, after), ThreeDocuments().DropPosition(x, y));
    }

    /// <summary>
    /// Right to left, a lane starts at the right edge, so the half of a page that means "before it" is
    /// the right half on screen -- the left half in a language that reads left to right. The view turns
    /// a pointer into the layout's coordinates with <see cref="LaneLayout.MirrorX"/>; this pins that the
    /// two together give the grid's answer for the gesture the operator sees.
    /// </summary>
    [Theory]
    [InlineData(330, 1, 1, false)] // the right half of A's second page on screen: before it
    [InlineData(300, 2, 1, true)] // the left half of it: after it
    [InlineData(395, 0, 0, false)] // the margin at the right edge: before A's first page
    [InlineData(20, 4, 3, true)] // the empty space at the left, past A's last page, still means A
    public void RightToLeftADropMeansTheMirroredHalf(int deviceX, int index, int anchor, bool after)
    {
        var layout = ThreeDocuments();

        Assert.Equal((index, anchor, after), layout.DropPosition(LaneLayout.MirrorX(deviceX, 400), 50));
    }

    [Fact]
    public void RightToLeftAPageIsDrawnWhereThePointerFindsIt()
    {
        var layout = ThreeDocuments();
        for (int item = 0; item < 4; item++)
        {
            var onScreen = LaneLayout.Mirror(layout.CellRect(item), 400);
            Assert.Equal(item, layout.ItemAt(LaneLayout.MirrorX(onScreen.Left, 400), 50));
            Assert.Equal(item, layout.ItemAt(LaneLayout.MirrorX(onScreen.Right - 1, 400), 50));
        }
        // A's first page is at the right edge: 400 less the margin.
        Assert.Equal(new Rectangle(340, 40, 50, 100), LaneLayout.Mirror(layout.CellRect(0), 400));
    }

    /// <summary>
    /// A sideways swipe scrolls the lane under the finger and nothing else. Windows hands an unclaimed
    /// sideways swipe on as a mouse drag, which picked up the page under the finger and dropped it
    /// somewhere else.
    /// </summary>
    [Fact]
    public void ASidewaysPanScrollsTheLaneItStartedOn()
    {
        var layout = ThreeDocuments(viewHeight: 500);
        var pan = layout.BeginPan(350);

        Assert.True(layout.MovePan(pan, -60, 5, 8));

        Assert.True(pan.Horizontal);
        Assert.Equal(60, layout.Lanes[2].ScrollX);
        Assert.Equal(0, layout.Lanes[0].ScrollX);
        Assert.Equal(0, layout.ScrollY);
    }

    [Fact]
    public void APanIsLockedToTheWayItFirstWent()
    {
        var layout = ThreeDocuments(viewHeight: 300);
        layout.SetScrollY(150);
        var pan = layout.BeginPan(250);
        layout.MovePan(pan, -40, 0, 8);

        // The finger drifts up as well; the canvas does not follow it.
        layout.MovePan(pan, -80, 100, 8);

        Assert.Equal(80, layout.Lanes[2].ScrollX);
        Assert.Equal(150, layout.ScrollY);
    }

    [Fact]
    public void AnUpwardPanScrollsTheCanvasAndNoLane()
    {
        var layout = ThreeDocuments();
        var pan = layout.BeginPan(50);

        Assert.True(layout.MovePan(pan, 3, -100, 8));

        Assert.False(pan.Horizontal);
        Assert.Equal(100, layout.ScrollY);
        Assert.All(layout.Lanes, x => Assert.Equal(0, x.ScrollX));
    }

    [Fact]
    public void AMovementWithinTheSlopDecidesNothing()
    {
        var layout = ThreeDocuments(viewHeight: 500);
        var pan = layout.BeginPan(350);

        Assert.False(layout.MovePan(pan, -8, 6, 8));

        Assert.Null(pan.Horizontal);
        Assert.Equal(0, layout.Lanes[2].ScrollX);
    }

    [Fact]
    public void APanCarriesOnAcrossARebuildOfTheLayout()
    {
        var layout = ThreeDocuments(viewHeight: 500);
        var pan = layout.BeginPan(350);
        layout.MovePan(pan, -30, 0, 8);

        // A page arrives while the finger is down, and the lanes are laid out again.
        var rebuilt = LaneLayout.Build([Section("A", 0, 4, A), Section("B", 4, 2, B), Section("C", 6, 11, C)],
            17, _ => 50, Metrics, layout);
        Assert.True(rebuilt.MovePan(pan, -70, 0, 8));

        Assert.Equal(70, rebuilt.Lanes[2].ScrollX);
    }

    [Fact]
    public void ADropBelowTheLastLaneLandsInIt()
    {
        var layout = ThreeDocuments(viewHeight: 1000);

        Assert.Equal((6, 6, false), layout.DropPosition(15, 900));
        // C is wider than the view; the right edge of the view is over its eighth page.
        Assert.Equal((14, 13, true), layout.DropPosition(395, 900));
    }

    [Fact]
    public void ADropInAScrolledLaneCountsFromWhatIsOnScreen()
    {
        var layout = ThreeDocuments(viewHeight: 500);
        layout.SetScrollX(layout.Lanes[2], 100);

        Assert.Equal((8, 8, false), layout.DropPosition(15, 350));
    }

    [Fact]
    public void ADropOnAnEmptyCanvasInsertsAtTheFront()
    {
        var layout = LaneLayout.Build([], 0, _ => 50, Metrics);
        layout.SetViewport(400, 300);

        Assert.Equal((0, -1, false), layout.DropPosition(100, 100));
    }

    [Fact]
    public void DownAndUpGoToThePageNearestUnderOrOver()
    {
        var layout = ThreeDocuments();

        Assert.Equal(4, layout.Neighbour(0, 1));
        Assert.Equal(5, layout.Neighbour(1, 1));
        // B has nothing under A's third page; its last page is the nearest.
        Assert.Equal(5, layout.Neighbour(2, 1));
        Assert.Equal(1, layout.Neighbour(5, -1));
        Assert.Equal(6, layout.Neighbour(4, 1));
    }

    [Fact]
    public void DownAndUpStopAtTheFirstAndLastLane()
    {
        var layout = ThreeDocuments();

        Assert.Equal(2, layout.Neighbour(2, -1));
        Assert.Equal(8, layout.Neighbour(8, 1));
        // Page Down past the end comes to rest in the last lane.
        Assert.Equal(6, layout.Neighbour(0, 5));
    }

    [Fact]
    public void DownGoesByWhatIsOnScreenNotByPosition()
    {
        var layout = ThreeDocuments();
        layout.SetScrollX(layout.Lanes[2], 100);

        // C's third page is what now stands under B's first.
        Assert.Equal(8, layout.Neighbour(4, 1));
    }

    [Fact]
    public void BringingAPageIntoViewScrollsBothWaysAndNoFurtherThanNeeded()
    {
        var layout = ThreeDocuments();

        Assert.True(layout.EnsureVisible(15));
        Assert.Equal(150, layout.ScrollY);
        Assert.Equal(120, layout.Lanes[2].ScrollX);
        Assert.True(layout.IsOnScreen(15));
        Assert.False(layout.EnsureVisible(15));

        // Back to the first page of the same lane: sideways only.
        Assert.True(layout.EnsureVisible(6));
        Assert.Equal(150, layout.ScrollY);
        Assert.Equal(0, layout.Lanes[2].ScrollX);

        // To the top: the lane comes back with its heading and the gap above it.
        Assert.True(layout.EnsureVisible(0));
        Assert.Equal(0, layout.ScrollY);
    }

    [Fact]
    public void BringingAPageIntoViewLeavesAPageThatIsVisibleAlone()
    {
        var layout = ThreeDocuments();

        Assert.False(layout.EnsureVisible(1));
        Assert.False(layout.EnsureVisible(-1));
        Assert.False(layout.EnsureVisible(16));
    }

    /// <summary>
    /// Every scanned page rebuilds the layout. A lane the operator has scrolled must not jump back to
    /// its start because another document gained a page.
    /// </summary>
    [Fact]
    public void ALaneKeepsItsScrollPositionWhenTheLayoutIsRebuilt()
    {
        var layout = ThreeDocuments();
        layout.SetScrollY(100);
        layout.SetScrollX(layout.Lanes[2], 100);

        var rebuilt = LaneLayout.Build(
            [Section("A", 0, 5, A), Section("B", 5, 2, B), Section("C", 7, 10, C)], 17, _ => 50, Metrics, layout);

        Assert.Equal(100, rebuilt.ScrollY);
        Assert.Equal([0, 0, 100], rebuilt.Lanes.Select(x => x.ScrollX));
        Assert.Equal((400, 300), (rebuilt.ViewWidth, rebuilt.ViewHeight));
    }

    [Fact]
    public void AScrollPositionThatNoLongerExistsIsPulledBack()
    {
        var layout = ThreeDocuments();
        layout.SetScrollY(160);
        layout.SetScrollX(layout.Lanes[2], 120);

        var rebuilt = LaneLayout.Build([Section("C", 0, 3, C)], 3, _ => 50, Metrics, layout);

        Assert.Equal(0, rebuilt.ScrollY);
        Assert.Equal(0, rebuilt.Lanes[0].ScrollX);
    }

    [Fact]
    public void AWiderWindowPullsALaneBackThatNoLongerOverflows()
    {
        var layout = ThreeDocuments();
        layout.SetScrollX(layout.Lanes[2], 120);

        layout.SetViewport(600, 300);

        Assert.Equal(0, layout.Lanes[2].ScrollX);
        Assert.Equal(0, layout.MaxScrollX(layout.Lanes[2]));
    }

    [Fact]
    public void ScrollingStopsAtBothEnds()
    {
        var layout = ThreeDocuments();
        var c = layout.Lanes[2];

        Assert.False(layout.SetScrollY(-50));
        Assert.True(layout.SetScrollY(5000));
        Assert.Equal(160, layout.ScrollY);
        Assert.True(layout.SetScrollX(c, 5000));
        Assert.Equal(120, c.ScrollX);
        Assert.False(layout.SetScrollX(layout.Lanes[0], 50));
    }

    /// <summary>What makes two hundred pages cost no more to draw than twenty.</summary>
    [Fact]
    public void OnlyWhatIsInTheViewIsReportedAsVisible()
    {
        var layout = ThreeDocuments();

        Assert.Equal(["A", "B"], layout.VisibleLanes().Select(x => x.Section!.Title));
        Assert.Equal((0, 8), layout.VisibleCells(layout.Lanes[2]));

        layout.SetScrollY(160);
        layout.SetScrollX(layout.Lanes[2], 100);

        Assert.Equal(["B", "C"], layout.VisibleLanes().Select(x => x.Section!.Title));
        Assert.Equal((1, 10), layout.VisibleCells(layout.Lanes[2]));
        Assert.False(layout.IsOnScreen(0));
        Assert.False(layout.IsOnScreen(6));
        Assert.True(layout.IsOnScreen(7));
    }

    [Fact]
    public void AHeadingIsFoundOnlyOnItsOwnBand()
    {
        var layout = LaneLayout.Build([Section("B", 2, 2)], 4, _ => 50, Metrics);
        layout.SetViewport(400, 300);

        Assert.Equal("B", layout.HeaderAt(200, 140)?.Section?.Title);
        Assert.Null(layout.HeaderAt(200, 170));
        // The lane above has no section, so no heading and nothing to click.
        Assert.Null(layout.HeaderAt(200, 15));
    }
}
