namespace NAPS2.EtoForms.Desktop;

/// <summary>
/// Turns a position in the canvas into a position in the image list. The two are the same list until
/// a document is collapsed; after that the canvas holds fewer pages, and a drop position counted in
/// what is on screen has to be translated before anything is moved.
/// </summary>
/// <remarks>
/// Pure on purpose. Everything else about collapsing is a filter; this is the one place where getting
/// an index wrong moves the operator's pages to the wrong place, and it can be pinned down without a
/// window.
/// </remarks>
public static class CanvasProjection
{
    /// <summary>
    /// Where in the image list a drop "in front of the canvas's item <paramref name="canvasIndex"/>"
    /// inserts. In front of the page that item is -- which is behind every hidden page of a collapsed
    /// document shown just before it, so a drop after a collapsed document lands after all of it and
    /// not in the middle of pages nobody can see.
    /// </summary>
    public static int ToInsertIndex(IReadOnlyList<UiImage> canvasPages, IReadOnlyList<UiImage> allPages,
        int canvasIndex)
    {
        if (canvasIndex < 0)
        {
            return -1;
        }
        if (canvasIndex >= canvasPages.Count)
        {
            return allPages.Count;
        }
        var index = IndexOf(allPages, canvasPages[canvasIndex]);
        // A page the canvas holds and the list no longer does was deleted a moment ago; the end of the
        // list is where a drop that can no longer say where it meant goes.
        return index >= 0 ? index : allPages.Count;
    }

    /// <summary>
    /// The image list's index of the page the canvas shows at <paramref name="canvasIndex"/>, or -1
    /// when there is none.
    /// </summary>
    public static int ToItemIndex(IReadOnlyList<UiImage> canvasPages, IReadOnlyList<UiImage> allPages,
        int canvasIndex)
    {
        if (canvasIndex < 0 || canvasIndex >= canvasPages.Count)
        {
            return -1;
        }
        return IndexOf(allPages, canvasPages[canvasIndex]);
    }

    private static int IndexOf(IReadOnlyList<UiImage> pages, UiImage page)
    {
        for (int i = 0; i < pages.Count; i++)
        {
            if (ReferenceEquals(pages[i], page))
            {
                return i;
            }
        }
        return -1;
    }
}
