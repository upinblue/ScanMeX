namespace NAPS2.EtoForms.Widgets;

/// <summary>
/// The two decisions about a page on the canvas that do not depend on a toolkit: how large it is drawn,
/// and what its number says. Both views of the canvas -- the wrapping grid and the lanes -- ask here, so
/// a page is the same size and carries the same number in either, and this is the part that can be
/// pinned by tests.
/// </summary>
public static class PageCanvasGeometry
{
    /// <summary>
    /// The size a page is drawn at inside a box of the thumbnail size. With numbers the page is fitted
    /// into what is left once the label has its room; without, the longer side fills the box.
    /// </summary>
    /// <param name="labelOffset">What the page number takes under the page, or 0 when none is shown.</param>
    public static (int Width, int Height) MeasurePage(int imageWidth, int imageHeight, int boxWidth, int boxHeight,
        int labelOffset)
    {
        if (labelOffset > 0)
        {
            float scale = Math.Min((float) boxWidth / imageWidth, (float) (boxHeight - labelOffset) / imageHeight);
            return (Math.Max(1, (int) Math.Round(imageWidth * scale)),
                Math.Max(1, (int) Math.Round(imageHeight * scale)));
        }
        return imageWidth > imageHeight
            ? (boxWidth, Math.Max(1, (int) Math.Round(boxWidth * (imageHeight / (double) imageWidth))))
            : (Math.Max(1, (int) Math.Round(boxHeight * (imageWidth / (double) imageHeight))), boxHeight);
    }

    /// <summary>
    /// Numbered within its own document where there are sections: which page of this document it is
    /// answers the question the operator has, where its place in the whole batch does not. The one tile
    /// of a collapsed document is not "1 / 1": it says how many pages it stands for.
    /// </summary>
    public static string PageLabel(ListViewSection? section, int index, int itemCount) =>
        section?.CollapsedLabel ?? (section != null
            ? $"{index - section.StartIndex + 1} / {section.Count}"
            : $"{index + 1} / {itemCount}");
}
