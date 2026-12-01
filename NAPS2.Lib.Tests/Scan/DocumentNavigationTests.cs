#nullable enable
using Eto.Drawing;
using NAPS2.EtoForms.Desktop;
using NAPS2.EtoForms.Widgets;
using Xunit;

namespace NAPS2.Lib.Tests.Scan;

/// <summary>
/// Where "next document" and "previous document" go. The commands step from heading to heading; what
/// needs pinning down is where a step starts when the selection is empty or spans several documents,
/// and that the ends of the list are ends rather than a wrap-around.
/// </summary>
public class DocumentNavigationTests
{
    // Three documents of 3, 1 and 4 pages: indices 0-2, 3, 4-7.
    private static readonly IReadOnlyList<ListViewSection> Sections =
    [
        Section(0, 3), Section(3, 1), Section(4, 4)
    ];

    [Fact]
    public void ForwardGoesToTheDocumentAfterTheSelection()
    {
        Assert.Equal(1, DocumentNavigation.Target(Sections, [1], forward: true));
        Assert.Equal(2, DocumentNavigation.Target(Sections, [3], forward: true));
    }

    [Fact]
    public void BackGoesToTheDocumentBeforeTheSelection()
    {
        Assert.Equal(1, DocumentNavigation.Target(Sections, [6], forward: false));
        Assert.Equal(0, DocumentNavigation.Target(Sections, [3], forward: false));
    }

    [Fact]
    public void TheEndsAreEnds()
    {
        // No wrap-around: holding the key down must come to rest on the last document, not start a
        // second lap through a stack the operator believes they have reached the end of.
        Assert.Equal(-1, DocumentNavigation.Target(Sections, [7], forward: true));
        Assert.Equal(-1, DocumentNavigation.Target(Sections, [0], forward: false));
    }

    [Fact]
    public void WithNothingSelectedTheStepStartsOutsideTheList()
    {
        Assert.Equal(0, DocumentNavigation.Target(Sections, [], forward: true));
        Assert.Equal(2, DocumentNavigation.Target(Sections, [], forward: false));
    }

    [Fact]
    public void ASelectionAcrossDocumentsIsSteppedFromItsFarEnd()
    {
        // Pages of the first and the second document are selected. Stepping from the selection's near
        // end would land on the second document going forward -- inside what is already selected.
        Assert.Equal(2, DocumentNavigation.Target(Sections, [2, 3], forward: true));
        Assert.Equal(0, DocumentNavigation.Target(Sections, [3, 5], forward: false));
    }

    [Fact]
    public void AWholeDocumentSelectedStepsToItsNeighbour()
    {
        // What a step leaves behind: all pages of the document it landed on. The next step has to
        // leave that document, not find another page of it.
        Assert.Equal(2, DocumentNavigation.Target(Sections, [3], forward: true));
        Assert.Equal(1, DocumentNavigation.Target(Sections, [4, 5, 6, 7], forward: false));
    }

    [Fact]
    public void WithoutSectionsThereIsNowhereToGo()
    {
        Assert.Equal(-1, DocumentNavigation.Target([], [0], forward: true));
        Assert.Equal(-1, DocumentNavigation.Target([], [], forward: false));
    }

    private static ListViewSection Section(int start, int count) =>
        new("", "", Colors.Black, start, count);
}
