using System.Runtime.CompilerServices;
using NAPS2.Images;

namespace NAPS2.PostScan;

/// <summary>
/// Keeps every document's pages in step with the pages in the window: a page deleted, reordered or
/// edited there is a page deleted, reordered or edited in the document that will be archived.
/// </summary>
/// <remarks>
/// A document used to be a frozen copy of the pages it was split from, and the only thing connecting it
/// to the window was that the two held images with the same storage and the same transforms. That is
/// exactly what stops being true the moment anyone straightens a page: the window's copy grows a
/// transform, the document's does not, and the two silently part company -- the archived file kept
/// showing the raw scan, and rotating every page of a document made it look, to the window, as if all of
/// its pages had been deleted.
///
/// Here the document is pointed at the window's own page objects instead, which survive being edited
/// because that is what they are for. It only happens once every page of a document has arrived: a
/// document exists the moment the scan is split, while its pages are still on their way into the window,
/// and a document pointed at half of itself would write half a document.
/// </remarks>
public class DocumentPageTracker : IDisposable
{
    private readonly UiImageList _imageList;
    private readonly DocumentQueue _queue;

    /// <summary>
    /// What each page in the window carried when it first appeared there. An edit replaces that
    /// instance, so the value a page arrived with is the one thing it still has in common with the
    /// document that produced it.
    /// </summary>
    private readonly Dictionary<UiImage, ProcessedImage> _asInserted = new();

    /// <summary>
    /// Which document each page in the window belongs to. Kept here rather than asked of every document
    /// in turn, because the canvas needs the answer for every page it draws.
    /// </summary>
    private Dictionary<UiImage, ScannedDocument> _owners = new();

    /// <summary>
    /// The order the pages were in at the last sync. What moved since is what decides where a page
    /// belongs now; see <see cref="DocumentPageAssignment"/>.
    /// </summary>
    private IReadOnlyList<UiImage> _previousOrder = [];

    /// <summary>
    /// The pages the operator moved, for the sync that rearranging the window is about to cause. Null
    /// the rest of the time, and taken by the very next sync either way: a hint left lying around would
    /// be read as the answer to a change it has nothing to do with.
    /// </summary>
    private IReadOnlyCollection<UiImage>? _movedPages;

    /// <summary>
    /// The page a drop landed on, alongside <see cref="_movedPages"/> and taken at the same moment. It
    /// is the document that page belongs to that the dropped pages join.
    /// </summary>
    private UiImage? _dropAnchor;

    /// <summary>
    /// Pages put into the window behind a page the operator chose -- a paste -- and the page each was
    /// put behind. Unlike <see cref="_movedPages"/> this is kept per page rather than for the next sync:
    /// a paste delivers its pages one at a time as they are decoded, each with a sync of its own.
    /// </summary>
    private readonly Dictionary<UiImage, UiImage> _insertedBehind = new();

    private readonly object _lock = new();
    private bool _syncing;

    public DocumentPageTracker(UiImageList imageList, DocumentQueue queue)
    {
        _imageList = imageList;
        _queue = queue;
        _imageList.ImagesUpdated += OnImagesUpdated;
    }

    private void OnImagesUpdated(object? sender, ImageListEventArgs e) => Sync();

    /// <summary>
    /// Says which pages the operator is moving, immediately before the command rearranges the window.
    /// </summary>
    /// <remarks>
    /// The alternative is reading it back out of the new order, and for a short move across a document
    /// boundary that is genuinely ambiguous -- "this page went up" and "the one above it went down"
    /// describe the same result. The command that moved them is the one place that knows which it was.
    /// Naming a page is not the same as claiming it went anywhere: see
    /// <see cref="DocumentPageAssignment"/> for what happens to one that did not.
    /// </remarks>
    /// <param name="pages">The pages the command is about to move.</param>
    /// <param name="droppedOnto">For a drop, the page the pointer was over. Its document is the one the
    /// moved pages join, which is the only thing that can tell a drop at the end of one document from a
    /// drop at the start of the next -- the two are the same insert position. Null for Move up and Move
    /// down, which land nowhere in particular.</param>
    public void ReportMove(IEnumerable<UiImage> pages, UiImage? droppedOnto = null)
    {
        lock (_lock)
        {
            _movedPages = pages.ToList();
            _dropAnchor = droppedOnto;
        }
    }

    /// <summary>
    /// Says that a page is about to be put into the window directly behind another one, on purpose --
    /// a paste behind the selection. The new page joins the document of the page it is put behind.
    /// </summary>
    /// <remarks>
    /// A new page otherwise never adopts a neighbour, which is right for a scan and for an import and
    /// wrong here: a page belonging to no document in the middle of a document cuts it into two runs,
    /// and the shorter one then stops belonging to it without anyone having touched those pages.
    /// </remarks>
    public void ReportInsert(UiImage page, UiImage behind)
    {
        lock (_lock)
        {
            _insertedBehind[page] = behind;
        }
    }

    /// <summary>
    /// The document a page in the window belongs to, or null for one that belongs to none -- an imported
    /// page, or one left over from a document that has been discarded.
    /// </summary>
    public ScannedDocument? DocumentFor(UiImage image) =>
        _owners.TryGetValue(image, out var document) ? document : null;

    /// <summary>
    /// Brings every document in line with what the window holds. Called on every change to the image
    /// list, and by the pipeline once a scan has been split -- by which time the pages are usually
    /// already in the window, so nothing else would announce them.
    /// </summary>
    public void Sync()
    {
        var dropped = new List<ScannedDocument>();
        bool changed;
        lock (_lock)
        {
            if (_syncing)
            {
                // Removing a document notifies the queue, which can come back round to here. The move's
                // own sync is the one the hint belongs to, so it is dropped rather than left for
                // whatever change comes next.
                _movedPages = null;
                _dropAnchor = null;
                return;
            }
            _syncing = true;
            try
            {
                changed = SyncCore(dropped);
            }
            finally
            {
                _syncing = false;
            }
        }
        foreach (var document in dropped)
        {
            _queue.Remove(document);
        }
        if (changed && dropped.Count == 0)
        {
            _queue.NotifyChanged();
        }
    }

    private bool SyncCore(List<ScannedDocument> dropped)
    {
        var images = _imageList.Images;
        var present = new HashSet<UiImage>(images);
        var order = new Dictionary<UiImage, int>();
        for (int i = 0; i < images.Count; i++)
        {
            order[images[i]] = i;
            if (!_asInserted.ContainsKey(images[i]))
            {
                _asInserted[images[i]] = images[i].GetImageWeakReference().ProcessedImage;
            }
        }
        foreach (var gone in _asInserted.Keys.Where(x => !present.Contains(x)).ToList())
        {
            _asInserted.Remove(gone);
        }

        var changed = false;
        foreach (var document in _queue.Documents)
        {
            // Finished ones too: a profile that only files locally finishes a document the moment it is
            // written, which can be before its pages have reached the window, and a document that never
            // took them over would leave its own pages drawn as belonging to nothing.
            if (document.HasAdoptedWindowPages)
            {
                continue;
            }
            changed |= TryAdopt(document, images, order);
        }

        // Who owns what before the reordering is taken into account.
        var before = new Dictionary<UiImage, ScannedDocument>();
        var beforeCounts = new Dictionary<ScannedDocument, int>();
        foreach (var document in _queue.Documents)
        {
            foreach (var page in (document.WindowPages ?? []).Where(present.Contains))
            {
                before[page] = document;
            }
            beforeCounts[document] = document.PageCount;
        }
        // Documents that reached an archive neither lose nor gain pages: they are the record that exactly
        // those pages are in there. Being finished is not enough -- a save-only profile finishes a
        // document as soon as it is written, and locking those would mean nobody who uploads nowhere
        // could ever edit a page again.
        // Being written or uploaded right now counts too: its pages are in use at this moment.
        var locked = _queue.Documents
            .Where(x => x.IsFiledRemotely || x.Status == DocumentStatus.Working)
            .ToHashSet();

        // Pasted pages take the document of the page they were put behind. In window order, so a run of
        // pasted pages resolves front to back: the second one sits behind the first.
        foreach (var page in images)
        {
            if (!_insertedBehind.Remove(page, out var behind))
            {
                continue;
            }
            if (!before.TryGetValue(behind, out var target))
            {
                // Behind a page that belongs to no document; the new one belongs to none either.
                continue;
            }
            if (locked.Contains(target) || !target.HasAdoptedWindowPages)
            {
                ScanConsole.Document(
                    $"A page was pasted behind a page of {target.Describe()}, which cannot take pages " +
                    "at this moment; the pasted page belongs to no document.");
                continue;
            }
            before[page] = target;
            ScanConsole.Document($"A pasted page joins {target.Describe()}, behind the page it was pasted after.");
        }

        var movedPages = _movedPages;
        var dropAnchor = _dropAnchor;
        _movedPages = null;
        _dropAnchor = null;
        var assignment = DocumentPageAssignment.Normalize(_previousOrder, images, before, locked,
            movedPages, dropAnchor);
        var pagesByDocument = new Dictionary<ScannedDocument, List<UiImage>>();
        for (int i = 0; i < images.Count; i++)
        {
            if (assignment[i] is { } document)
            {
                pagesByDocument.GetOrSet(document, () => []).Add(images[i]);
            }
        }

        foreach (var document in _queue.Documents)
        {
            if (locked.Contains(document) || !document.HasAdoptedWindowPages)
            {
                continue;
            }
            var pages = pagesByDocument.Get(document) ?? [];
            if (pages.Count == 0)
            {
                if (document.Status == DocumentStatus.Done)
                {
                    // Already filed. The queue entry is the record that it was, and clearing the window
                    // is the normal way to start the next batch, so a document whose pages have simply
                    // left the window keeps them and stays.
                    //
                    // Pages that are still in the window are a different matter: they were dragged into
                    // another document, which holds them now. Going on claiming them leaves two
                    // documents owning one page, and everything downstream picks a side by accident --
                    // the owner map takes whichever document the queue reaches last, so the page is
                    // drawn under the one it just left, in the middle of the one it was dropped into,
                    // which reads as that document having been split at the drop position.
                    var left = (document.WindowPages ?? []).Where(x => !present.Contains(x)).ToList();
                    if (left.Count != document.WindowPages?.Count)
                    {
                        document.SetWindowPages(left);
                        changed = true;
                        ScanConsole.Document(
                            $"{document.Describe()}: its page(s) were moved into another document, and " +
                            "it has none of its own left in the window. The file it was already filed " +
                            "as stays where it is.");
                    }
                    continue;
                }
                ScanConsole.Document(
                    $"{document.Describe()}: it has no pages left in the window, so the document is gone " +
                    "too.");
                dropped.Add(document);
                changed = true;
                continue;
            }
            if (document.SetWindowPages(pages))
            {
                changed = true;
                ReportChange(document, beforeCounts.Get(document), pages.Count);
                if (document.Status == DocumentStatus.Done)
                {
                    // It was filed, and the file no longer shows what the document contains. Pending
                    // again, so the upload button has something to do and files it as it now stands.
                    document.Status = DocumentStatus.Pending;
                    ScanConsole.Document(
                        $"{document.Describe()}: it had been filed already; press upload to file it " +
                        "again as it now stands.");
                }
            }
        }
        _previousOrder = images;

        // Rebuilt rather than patched: it has to agree with what the documents say afterwards, and a
        // stale entry here would draw a page into the wrong section of the canvas.
        var owners = new Dictionary<UiImage, ScannedDocument>();
        foreach (var document in _queue.Documents)
        {
            if (dropped.Contains(document))
            {
                // Still in the queue at this moment, gone from it by the time the canvas is redrawn:
                // the removal happens once the sync is over. An entry here would head a section with a
                // document that no longer exists, and nothing would take it back -- the queue changing
                // does not start another sync.
                continue;
            }
            foreach (var page in document.WindowPages ?? [])
            {
                if (present.Contains(page))
                {
                    owners[page] = document;
                }
            }
        }
        changed |= owners.Count != _owners.Count ||
                   owners.Any(x => !_owners.TryGetValue(x.Key, out var d) || d != x.Value);
        _owners = owners;
        return changed;
    }

    /// <summary>
    /// Says what happened to a document's pages, and whether that leaves its file out of date.
    /// </summary>
    /// <remarks>
    /// A page leaving a document is not distinguishable here from a page being deleted -- both are "it
    /// is not ours any more" -- so the line names both possibilities rather than picking one and being
    /// wrong half the time.
    /// </remarks>
    private static void ReportChange(ScannedDocument document, int before, int after)
    {
        ScanConsole.Document(after switch
        {
            _ when after < before =>
                $"{document.Describe()}: {before - after} page(s) left it -- deleted from the window or " +
                $"moved to another document -- leaving {after}.",
            _ when after > before =>
                $"{document.Describe()}: {after - before} page(s) were moved into it, giving it {after}.",
            _ => $"{document.Describe()}: its pages changed in the window."
        });
        if (document.SavedPath != null)
        {
            ScanConsole.Document(
                $"{document.Describe()}: '{document.FileName}' no longer shows what the document " +
                "contains, so it is written again the next time the document is filed.");
        }
    }

    /// <summary>
    /// Points a document at the window's page objects, but only once every one of its pages is there.
    /// </summary>
    private bool TryAdopt(ScannedDocument document, IReadOnlyList<UiImage> images,
        Dictionary<UiImage, int> order)
    {
        if (document.WindowPageCandidates.Count == 0)
        {
            // Nothing was ever handed to a window -- the command line scanner. The document keeps the
            // scan's own copies for good, which is what it is written from there.
            return false;
        }
        var wanted = new HashSet<ProcessedImage>(document.WindowPageCandidates, SameInstance.Comparer);
        var found = images.Where(x => wanted.Contains(_asInserted[x])).OrderBy(x => order[x]).ToList();
        if (found.Count < document.WindowPageCandidates.Count)
        {
            // Still arriving. Saying nothing here is deliberate: this is true for a fraction of a second
            // after every scan, and a console line per page on the way in would bury the scan itself.
            return false;
        }
        document.SetWindowPages(found);
        ScanConsole.Document(
            $"{document.Describe()}: its {found.Count} page(s) in the window are now the document's own, " +
            "so corrections made there reach the archived file.");
        return true;
    }

    public void Dispose()
    {
        _imageList.ImagesUpdated -= OnImagesUpdated;
    }

    /// <summary>
    /// Reference identity. <see cref="ProcessedImage"/> compares by storage and transforms, which two
    /// clones of the same page share -- exactly the case that has to be told apart here.
    /// </summary>
    public sealed class SameInstance : IEqualityComparer<ProcessedImage>
    {
        public static readonly IEqualityComparer<ProcessedImage> Comparer = new SameInstance();

        public bool Equals(ProcessedImage? x, ProcessedImage? y) => ReferenceEquals(x, y);

        public int GetHashCode(ProcessedImage obj) => RuntimeHelpers.GetHashCode(obj);
    }
}
