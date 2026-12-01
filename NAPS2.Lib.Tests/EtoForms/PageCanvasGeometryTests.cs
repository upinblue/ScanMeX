using Eto.Drawing;
using NAPS2.EtoForms.Widgets;
using Xunit;

namespace NAPS2.Lib.Tests.EtoForms;

/// <summary>
/// How big a page is drawn and what its number says. Both views of the canvas ask this class, and the
/// grid's pixels must not change because of it, so the numbers are pinned.
/// </summary>
public class PageCanvasGeometryTests
{
    [Fact]
    public void WithoutNumbersTheLongerSideFillsTheBox()
    {
        // A portrait page: the height fills the box and the width follows.
        Assert.Equal((100, 130), PageCanvasGeometry.MeasurePage(1275, 1650, 100, 130, 0));
        // A landscape page: the width fills it.
        Assert.Equal((130, 100), PageCanvasGeometry.MeasurePage(1650, 1275, 130, 130, 0));
    }

    [Fact]
    public void WithNumbersThePageGivesWayToTheLabel()
    {
        // The box is 130 high and the label takes 30 of it, so the page is fitted into 130 x 100.
        Assert.Equal((77, 100), PageCanvasGeometry.MeasurePage(1275, 1650, 130, 130, 30));
        // A wide page is limited by the height that is left, just as narrowly.
        Assert.Equal((129, 100), PageCanvasGeometry.MeasurePage(1650, 1275, 130, 130, 30));
    }

    [Fact]
    public void ANeedleOfAPageIsStillOnePixel()
    {
        Assert.Equal((1, 130), PageCanvasGeometry.MeasurePage(1, 5000, 130, 130, 0));
        Assert.Equal((1, 100), PageCanvasGeometry.MeasurePage(1, 5000, 130, 130, 30));
    }

    [Fact]
    public void ThePageNumberIsCountedWithinItsDocument()
    {
        var section = new ListViewSection("A", "", Colors.Black, 10, 4);

        Assert.Equal("1 / 4", PageCanvasGeometry.PageLabel(section, 10, 50));
        Assert.Equal("4 / 4", PageCanvasGeometry.PageLabel(section, 13, 50));
    }

    [Fact]
    public void WithoutSectionsThePageNumberIsCountedInTheWholeBatch()
    {
        Assert.Equal("1 / 7", PageCanvasGeometry.PageLabel(null, 0, 7));
        Assert.Equal("7 / 7", PageCanvasGeometry.PageLabel(null, 6, 7));
    }

    [Fact]
    public void ACollapsedDocumentsTileSaysHowManyPagesItStandsFor()
    {
        var section = new ListViewSection("A", "", Colors.Black, 0, 1, Collapsed: true, CollapsedLabel: "16 pages");

        Assert.Equal("16 pages", PageCanvasGeometry.PageLabel(section, 0, 50));
    }
}
