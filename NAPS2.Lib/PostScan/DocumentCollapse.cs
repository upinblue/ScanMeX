using NAPS2.Images;

namespace NAPS2.PostScan;

/// <summary>
/// Which documents are collapsed in the canvas: drawn as their first page alone, standing for all of
/// them, so a long batch fits on a screen and the documents still being worked on are what is left to
/// look at.
/// </summary>
/// <remarks>
/// The list view's own group collapsing is not usable for this. Reading the bounds of an item inside a
/// collapsed native group does not return -- the process hangs -- and the drag code reads exactly those
/// bounds on every mouse move. So a collapsed document's other pages are not handed to the canvas at
/// all: <see cref="IsHidden"/> is the filter the canvas is fed through, and the pages stay in the image
/// list, in their document and in the file that is written.
///
/// <b>The page left showing stands for the whole document.</b> Selecting it selects every page of the
/// document (<see cref="ExpandSelection"/>), so deleting, rotating or dragging the one tile on screen
/// does to the document what it looks like it does. The alternative -- a tile that looks like a
/// document and acts like its cover sheet -- would delete one page of twelve and say nothing.
///
/// <b>A selected page is never hidden on its own.</b> A page can end up inside a collapsed document
/// without having been put there by its tile: Move up and Move down step a page into the document
/// next to it. A page the operator is acting on and cannot see is the invisible edit this app exists
/// to prevent, so a document that holds some but not all of the selection is to be expanded
/// (<see cref="PartlySelected"/>).
///
/// Display only. Nothing downstream of the canvas -- the tracker, the writer, the uploads -- knows or
/// cares whether a document is collapsed.
/// </remarks>
public class DocumentCollapse
{
    private readonly DocumentPageTracker _pageTracker;
    private readonly DocumentQueue _queue;
    private readonly HashSet<Guid> _collapsed = [];
    /// <summary>
    /// Documents that were collapsed for having reached the archive. Remembered so it happens once: a
    /// document the operator opened again must not snap shut on the next change to the queue.
    /// </summary>
    private readonly HashSet<Guid> _collapsedOnArrival = [];

    public DocumentCollapse(DocumentPageTracker pageTracker, DocumentQueue queue)
    {
        _pageTracker = pageTracker;
        _queue = queue;
    }

    /// <summary>Raised when a document was collapsed or expanded. Not on the UI thread by contract.</summary>
    public event EventHandler? Changed;

    /// <summary>
    /// Whether collapsing would hide anything. A document with one page has nothing to hide, and one
    /// whose pages are still on their way into the window has no first page to stand for it yet.
    /// </summary>
    public bool CanCollapse(ScannedDocument document) => PagesInWindow(document).Count > 1;

    public bool IsCollapsed(ScannedDocument document)
    {
        lock (_collapsed)
        {
            if (!_collapsed.Contains(document.Id))
            {
                return false;
            }
        }
        // A collapsed document that has shrunk to one page is simply that page.
        return CanCollapse(document);
    }

    /// <summary>
    /// Whether the canvas leaves a page out: it belongs to a collapsed document and is not the page
    /// that stands for it.
    /// </summary>
    public bool IsHidden(UiImage page)
    {
        var document = _pageTracker.DocumentFor(page);
        if (document == null || !IsCollapsed(document))
        {
            return false;
        }
        return !ReferenceEquals(PagesInWindow(document)[0], page);
    }

    /// <summary>
    /// The document's pages that are in the window, in window order. Asked of the tracker rather than
    /// of the document alone: a finished document keeps pages that have left the window.
    /// </summary>
    public IReadOnlyList<UiImage> PagesInWindow(ScannedDocument document) =>
        (document.WindowPages ?? [])
        .Where(x => ReferenceEquals(_pageTracker.DocumentFor(x), document))
        .ToList();

    /// <summary>Collapses or expands the given documents. Returns whether anything changed.</summary>
    public bool Set(IEnumerable<ScannedDocument> documents, bool collapsed)
    {
        var changed = false;
        lock (_collapsed)
        {
            foreach (var document in documents)
            {
                changed |= collapsed ? _collapsed.Add(document.Id) : _collapsed.Remove(document.Id);
            }
        }
        if (changed)
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }
        return changed;
    }

    public bool Toggle(ScannedDocument document) => Set([document], !IsCollapsed(document));

    /// <summary>Collapses every document that has more than one page in the window.</summary>
    public bool CollapseAll() => Set(_queue.Documents.Where(CanCollapse), true);

    public bool ExpandAll()
    {
        lock (_collapsed)
        {
            if (_collapsed.Count == 0)
            {
                return false;
            }
            _collapsed.Clear();
        }
        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }

    public bool AnyCollapsed => _queue.Documents.Any(IsCollapsed);

    public bool AnyToCollapse => _queue.Documents.Any(x => CanCollapse(x) && !IsCollapsed(x));

    /// <summary>
    /// Collapses the documents that have reached the archive since this was last called, once each.
    /// Their pages can no longer be edited, so in a long batch they are what stands between the
    /// operator and the documents that still need something.
    /// </summary>
    public bool CollapseArchived()
    {
        var arrived = new List<ScannedDocument>();
        lock (_collapsed)
        {
            foreach (var document in _queue.Documents)
            {
                if (document.IsFiledRemotely && _collapsedOnArrival.Add(document.Id))
                {
                    arrived.Add(document);
                }
            }
        }
        return arrived.Count > 0 && Set(arrived, true);
    }

    /// <summary>The documents the given pages belong to, each once.</summary>
    public IReadOnlyList<ScannedDocument> DocumentsOf(IEnumerable<UiImage> pages) =>
        pages.Select(_pageTracker.DocumentFor).Where(x => x != null).Select(x => x!).Distinct().ToList();

    /// <summary>
    /// The selection with every collapsed document it touches taken whole, in window order.
    /// </summary>
    public ListSelection<UiImage> ExpandSelection(IEnumerable<UiImage> selection,
        IReadOnlyList<UiImage> allPages)
    {
        var selected = new HashSet<UiImage>(selection);
        var whole = selected
            .Select(_pageTracker.DocumentFor)
            .Where(x => x != null && IsCollapsed(x))
            .Distinct()
            .ToList();
        foreach (var document in whole)
        {
            selected.UnionWith(PagesInWindow(document!));
        }
        return ListSelection.From(allPages.Where(selected.Contains));
    }

    /// <summary>
    /// The collapsed documents that hold some of the selected pages but not all of their own -- which
    /// means a selected page that is not on screen.
    /// </summary>
    public IReadOnlyList<ScannedDocument> PartlySelected(IEnumerable<UiImage> selection)
    {
        var selected = new HashSet<UiImage>(selection);
        return selected
            .Select(_pageTracker.DocumentFor)
            .Where(x => x != null && IsCollapsed(x))
            .Distinct()
            .Where(x => PagesInWindow(x!).Any(page => !selected.Contains(page)))
            .Select(x => x!)
            .ToList();
    }
}
