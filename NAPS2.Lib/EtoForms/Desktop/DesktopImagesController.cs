using NAPS2.PostScan;

namespace NAPS2.EtoForms.Desktop;

public class DesktopImagesController
{
    private readonly UiImageList _imageList;
    private readonly DocumentPageTracker _pageTracker;

    public DesktopImagesController(UiImageList imageList, DocumentPageTracker pageTracker)
    {
        _imageList = imageList;
        _pageTracker = pageTracker;
    }

    /// <summary>
    /// Constructs a receiver for scanned images.
    /// This keeps images from the same source together, even if multiple sources are providing images at the same time.
    /// </summary>
    /// <returns></returns>
    public Action<ProcessedImage> ReceiveScannedImage()
    {
        var lockObj = new object();
        UiImage? last = null;
        return scannedImage =>
        {
            lock (lockObj)
            {
                var uiImage = new UiImage(scannedImage);
                _imageList.Mutate(new ImageListMutation.InsertAfter(uiImage, last), isPassiveInteraction: true);
                last = uiImage;
            }
        };
    }

    /// <summary>
    /// Constructs a receiver for pasted images: they go directly behind the selection, in the order they
    /// arrive, and join the document of the page they are put behind.
    /// </summary>
    /// <remarks>
    /// Pasted pages used to go to the end of the window like a scan, so a page copied to sit next to
    /// its original turned up a batch away from it and had to be dragged back.
    ///
    /// The position is decided once, when the paste starts: the pages arrive one at a time while they
    /// are decoded, and following a selection that changes underneath would scatter them. With nothing
    /// selected there is no place to mean, and they go to the end as before.
    /// </remarks>
    public Action<ProcessedImage> ReceivePastedImage()
    {
        var selection = _imageList.Selection;
        var anchor = _imageList.Images.LastOrDefault(selection.Contains);
        if (anchor == null)
        {
            ScanConsole.Document("Nothing is selected, so the pasted page(s) go to the end of the window.");
            return ReceiveScannedImage();
        }

        var joins = true;
        var document = _pageTracker.DocumentFor(anchor);
        if (document != null && (document.IsFiledRemotely || document.Status == DocumentStatus.Working))
        {
            // Its pages are the record of what is in the archive, or are being written at this moment.
            // A page put between them would be drawn inside a document that cannot take it, so it goes
            // directly behind the document instead and belongs to none.
            anchor = _imageList.Images.Last(x => ReferenceEquals(_pageTracker.DocumentFor(x), document));
            joins = false;
            ScanConsole.Document(
                $"The selection is in {document.Describe()}, which is " +
                (document.IsFiledRemotely ? "already archived" : "being filed right now") +
                "; the pasted page(s) go behind it and belong to no document.");
        }
        else
        {
            ScanConsole.Document(document != null
                ? $"The pasted page(s) go behind the selection and join {document.Describe()}."
                : "The pasted page(s) go behind the selection.");
        }

        var lockObj = new object();
        var last = anchor;
        return pastedImage =>
        {
            lock (lockObj)
            {
                var uiImage = new UiImage(pastedImage);
                if (joins)
                {
                    _pageTracker.ReportInsert(uiImage, last);
                }
                // If the page it goes behind has been deleted in the meantime, this falls back to the end.
                _imageList.Mutate(new ImageListMutation.InsertAfter(uiImage, last), isPassiveInteraction: true);
                last = uiImage;
            }
        };
    }

    public void AppendImageBatch(IEnumerable<ProcessedImage> images)
    {
        _imageList.Mutate(
            new ImageListMutation.Append(images.Select(image => new UiImage(image))),
            isPassiveInteraction: true);
    }
}
