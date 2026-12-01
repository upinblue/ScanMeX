#nullable enable
using NAPS2.EtoForms;
using NAPS2.EtoForms.Desktop;
using NAPS2.EtoForms.Notifications;
using NAPS2.Images;
using NAPS2.Pdf;
using NAPS2.PostScan;
using NAPS2.Sap;
using NAPS2.Scan;
using NAPS2.Sdk.Tests;
using NSubstitute;
using Xunit;

namespace NAPS2.Lib.Tests.Scan;

/// <summary>
/// A collapsed document is drawn as its first page alone. What has to hold is that this is only ever a
/// matter of what the canvas is given: which pages it leaves out, that the one left showing stands for
/// all of them, that a position counted in what is on screen is translated before anything moves, and
/// that no page the operator is acting on stays out of sight.
/// </summary>
public class DocumentCollapseTests : ContextualTests
{
    private readonly DocumentQueue _queue = new();
    private readonly UiImageList _imageList = new();
    private readonly DocumentPageTracker _pageTracker;
    private readonly DocumentCollapse _collapse;
    private readonly DocumentSectionBuilder _builder;

    public DocumentCollapseTests()
    {
        _pageTracker = new DocumentPageTracker(_imageList, _queue);
        _collapse = new DocumentCollapse(_pageTracker, _queue);
        var colorScheme = new ColorScheme(Substitute.For<IDarkModeProvider>()) { Config = Naps2Config.Stub() };
        _builder = new DocumentSectionBuilder(_pageTracker, colorScheme, _collapse);
    }

    [Fact]
    public async Task ACollapsedDocumentShowsOnlyItsFirstPage()
    {
        await TwoDocuments();
        var pages = _imageList.Images;

        _collapse.Set([_queue.Documents[0]], true);

        Assert.False(_collapse.IsHidden(pages[0]));
        Assert.True(_collapse.IsHidden(pages[1]));
        Assert.True(_collapse.IsHidden(pages[2]));
        // The other document is untouched.
        Assert.False(_collapse.IsHidden(pages[3]));
        Assert.False(_collapse.IsHidden(pages[4]));
    }

    [Fact]
    public async Task TheCanvasIsGivenTheCollapsedDocumentAsOnePage()
    {
        // The canvas hears of a collapse as an ordinary change to its items -- pages replaced and
        // trimmed, exactly as if they had been deleted -- and needs to know nothing about why.
        await TwoDocuments();
        var pages = _imageList.Images;
        var differ = new ImageListDiffer(_imageList, _collapse.IsHidden);
        differ.GetAndFlushDiffs();
        Assert.Equal(5, differ.CurrentPages.Count);

        _collapse.Set([_queue.Documents[0]], true);
        var diffs = differ.GetAndFlushDiffs();

        Assert.Equal(new[] { pages[0], pages[3], pages[4] }, differ.CurrentPages);
        Assert.Equal(2, Assert.Single(diffs.TrimOperations).Count);

        _collapse.Set([_queue.Documents[0]], false);
        differ.GetAndFlushDiffs();
        Assert.Equal(pages, differ.CurrentPages);
    }

    [Fact]
    public async Task TheHeadingStillSaysHowManyPagesThereAre()
    {
        // One item on screen, three pages in the archive. A heading that counted what is drawn would
        // say "1 page" over a document of three.
        await TwoDocuments();
        var first = _queue.Documents[0];
        _collapse.Set([first], true);
        var canvas = _imageList.Images.Where(x => !_collapse.IsHidden(x)).ToList();

        var sections = _builder.Build(canvas);

        Assert.Equal(2, sections.Count);
        Assert.Equal(1, sections[0].Count);
        Assert.True(sections[0].Collapsed);
        Assert.True(sections[0].CanCollapse);
        Assert.StartsWith(DocumentInspector.PageCount(3), sections[0].Meta);
        Assert.Equal(DocumentInspector.PageCount(3), sections[0].CollapsedLabel);
        // The open one is as it always was.
        Assert.False(sections[1].Collapsed);
        Assert.Null(sections[1].CollapsedLabel);
        Assert.Equal(1, sections[1].StartIndex);
        Assert.Equal(2, sections[1].Count);
    }

    [Fact]
    public async Task ADocumentWithOnePageHasNothingToCollapse()
    {
        var pipeline = CreatePipeline();
        await ScanIntoWindow(pipeline, ImageResources.dog);
        var document = Assert.Single(_queue.Documents);

        _collapse.Set([document], true);

        Assert.False(_collapse.CanCollapse(document));
        Assert.False(_collapse.IsCollapsed(document));
        Assert.False(Assert.Single(_builder.Build(_imageList.Images)).CanCollapse);
    }

    [Fact]
    public async Task TheTileOfACollapsedDocumentStandsForAllOfItsPages()
    {
        // Selecting the one tile on screen selects the document. A tile that looks like a document and
        // acts like its cover sheet would delete one page of three and say nothing.
        await TwoDocuments();
        var pages = _imageList.Images;
        _collapse.Set([_queue.Documents[0]], true);

        var selection = _collapse.ExpandSelection([pages[0], pages[4]], pages);

        Assert.Equal(new[] { pages[0], pages[1], pages[2], pages[4] }, selection.ToList());
    }

    [Fact]
    public async Task ASelectionInAnOpenDocumentIsLeftAsItIs()
    {
        await TwoDocuments();
        var pages = _imageList.Images;
        _collapse.Set([_queue.Documents[0]], true);

        var selection = _collapse.ExpandSelection([pages[4]], pages);

        Assert.Equal(new[] { pages[4] }, selection.ToList());
    }

    [Fact]
    public async Task APageSelectedInsideACollapsedDocumentIsReported()
    {
        // Move up and Move down step a page into the document next door. If that document is
        // collapsed the page is selected and out of sight, which is the edit nobody can see.
        await TwoDocuments();
        var pages = _imageList.Images;
        var first = _queue.Documents[0];
        _collapse.Set([first], true);

        Assert.Equal(new[] { first }, _collapse.PartlySelected([pages[2]]));
        // Taken whole, it is the tile that is selected, and there is nothing to reveal.
        Assert.Empty(_collapse.PartlySelected([pages[0], pages[1], pages[2]]));
        Assert.Empty(_collapse.PartlySelected([pages[3]]));
    }

    [Fact]
    public async Task CollapsingEverythingLeavesOneTilePerDocument()
    {
        await TwoDocuments();

        Assert.True(_collapse.AnyToCollapse);
        _collapse.CollapseAll();

        Assert.Equal(2, _imageList.Images.Count(x => !_collapse.IsHidden(x)));
        Assert.False(_collapse.AnyToCollapse);
        Assert.True(_collapse.AnyCollapsed);

        _collapse.ExpandAll();
        Assert.DoesNotContain(_imageList.Images, _collapse.IsHidden);
    }

    [Fact]
    public async Task AnArchivedDocumentIsCollapsedOnceAndStaysOpenWhenReopened()
    {
        // The option folds a document away when it reaches the archive. It must not fold it away
        // again on the next change to the queue after the operator has opened it to look.
        await TwoDocuments();
        var first = _queue.Documents[0];
        Assert.False(_collapse.CollapseArchived());

        first.CompletedTargets.Add("SharePoint");
        Assert.True(_collapse.CollapseArchived());
        Assert.True(_collapse.IsCollapsed(first));
        Assert.False(_collapse.IsCollapsed(_queue.Documents[1]));

        _collapse.Set([first], false);
        Assert.False(_collapse.CollapseArchived());
        Assert.False(_collapse.IsCollapsed(first));
    }

    [Fact]
    public async Task ChangesAreAnnouncedOnlyWhenSomethingChanged()
    {
        await TwoDocuments();
        var announced = 0;
        _collapse.Changed += (_, _) => announced++;
        var first = _queue.Documents[0];

        _collapse.Set([first], true);
        _collapse.Set([first], true);
        _collapse.ExpandAll();
        _collapse.ExpandAll();

        Assert.Equal(2, announced);
    }

    [Fact]
    public async Task ADropPositionCountedOnScreenIsTranslatedBeforeAnythingMoves()
    {
        // First document collapsed: the canvas shows [A1] [B1] [B2], the list holds A1 A2 A3 B1 B2.
        await TwoDocuments();
        var all = _imageList.Images;
        _collapse.Set([_queue.Documents[0]], true);
        var canvas = all.Where(x => !_collapse.IsHidden(x)).ToList();

        // In front of the collapsed document's tile.
        Assert.Equal(0, CanvasProjection.ToInsertIndex(canvas, all, 0));
        // Behind it, which is in front of B1 -- behind every page the tile stands for, not behind A1
        // in the middle of pages nobody can see.
        Assert.Equal(3, CanvasProjection.ToInsertIndex(canvas, all, 1));
        Assert.Equal(4, CanvasProjection.ToInsertIndex(canvas, all, 2));
        // Past the last item is the end of the list.
        Assert.Equal(5, CanvasProjection.ToInsertIndex(canvas, all, 3));
        Assert.Equal(-1, CanvasProjection.ToInsertIndex(canvas, all, -1));

        // The page the pointer was over, which is what says which document the pages join.
        Assert.Equal(0, CanvasProjection.ToItemIndex(canvas, all, 0));
        Assert.Equal(3, CanvasProjection.ToItemIndex(canvas, all, 1));
        Assert.Equal(-1, CanvasProjection.ToItemIndex(canvas, all, -1));
        Assert.Equal(-1, CanvasProjection.ToItemIndex(canvas, all, 3));
    }

    [Fact]
    public async Task WithNothingCollapsedThePositionsAreTheSame()
    {
        await TwoDocuments();
        var all = _imageList.Images;

        for (int i = 0; i <= all.Count; i++)
        {
            Assert.Equal(i, CanvasProjection.ToInsertIndex(all, all, i));
        }
    }

    [Fact]
    public async Task DraggingTheTileTakesEveryPageOfTheDocumentAlong()
    {
        // The end-to-end shape of it: the tile is selected, which is the whole document; it is
        // dropped behind the other document's last page; all three pages go, in order.
        //
        // Where they belong afterwards is the same rule as for any other drag -- pages that moved join
        // the document they land in -- so this is a merge, exactly as it is when the same three pages
        // are selected in an open document and dragged there. Collapsing changes what is on screen,
        // not what a drag means.
        await TwoDocuments();
        var all = _imageList.Images;
        var first = _queue.Documents[0];
        var second = _queue.Documents[1];
        _collapse.Set([first], true);
        var canvas = all.Where(x => !_collapse.IsHidden(x)).ToList();
        var selection = _collapse.ExpandSelection([canvas[0]], all);

        // Dropped at the end of the canvas, with nothing under the pointer.
        _pageTracker.ReportMove(selection);
        _imageList.Mutate(new ImageListMutation.MoveTo(CanvasProjection.ToInsertIndex(canvas, all, 3)), selection);

        var after = _imageList.Images;
        Assert.Equal(new[] { all[3], all[4], all[0], all[1], all[2] }, after);
        Assert.Same(second, Assert.Single(_queue.Documents));
        Assert.Equal(5, second.PageCount);
        Assert.All(after, page => Assert.False(_collapse.IsHidden(page)));
    }

    /// <summary>A document of three pages followed by one of two, both waiting for the upload button.</summary>
    private async Task TwoDocuments()
    {
        var pipeline = CreatePipeline();
        var profile = WaitingProfile();
        await ScanIntoWindow(pipeline, profile, ImageResources.dog, ImageResources.dog_gray, ImageResources.dog);
        await ScanIntoWindow(pipeline, profile, ImageResources.dog_gray, ImageResources.dog);
        Assert.Equal(2, _queue.Documents.Count);
    }

    private DocumentPipeline CreatePipeline() => new(
        Substitute.For<ErrorOutput>(),
        Substitute.For<ISaveNotify>(),
        _imageList,
        _queue,
        new DocumentWriter(
            new PdfExporter(ScanningContext),
            Substitute.For<IOverwritePrompt>(),
            Substitute.For<OperationProgress>(),
            Naps2Config.Stub(),
            ImageContext,
            Substitute.For<DialogHelper>()),
        Substitute.For<DocumentUploadService>(Naps2Config.Stub(), Substitute.For<OperationProgress>(),
            Substitute.For<ISaveNotify>()),
        _pageTracker);

    private Task ScanIntoWindow(DocumentPipeline pipeline, params byte[][] images) =>
        ScanIntoWindow(pipeline, WaitingProfile(), images);

    private async Task ScanIntoWindow(DocumentPipeline pipeline, ScanProfile profile, params byte[][] images)
    {
        var produced = await pipeline
            .Process(profile, CreateScannedImages(images).ToAsyncEnumerable())
            .ToListAsync();
        _imageList.Mutate(new ImageListMutation.Append(produced.Select(x => new UiImage(x))),
            isPassiveInteraction: true);
    }

    private ScanProfile WaitingProfile() => new()
    {
        DisplayName = "Test",
        EnableAutoSave = true,
        DocumentWorkflow = new DocumentWorkflowSettings
        {
            Version = DocumentWorkflowSettings.CURRENT_VERSION,
            SeparationMode = DocumentSeparationMode.None,
            BarcodeSymbologies = [],
            SaveLocally = true,
            LocalFolder = FolderPath,
            DocumentNameTemplate = "test$(n).pdf",
            CleanupAfterCompletion = false,
            UploadTrigger = UploadTrigger.Manual
        },
        SapArchiveSettings = new SapArchiveProfileSettings { EnableUpload = true, ArchiveId = "PS" }
    };
}
