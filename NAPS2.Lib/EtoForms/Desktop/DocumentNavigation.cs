using NAPS2.EtoForms.Widgets;

namespace NAPS2.EtoForms.Desktop;

/// <summary>
/// Which section "next document" and "previous document" go to, given where the selection is.
/// </summary>
/// <remarks>
/// With two hundred pages in the window the way to the tenth document was the scroll wheel. These two
/// commands step from heading to heading instead, the way Page Down steps through a text.
///
/// Pure on purpose -- sections in, an index out -- because where the step starts from is the part
/// with rules worth pinning down, and none of it needs a window.
/// </remarks>
public static class DocumentNavigation
{
    /// <summary>
    /// The index of the section to go to, or -1 when there is nowhere to go: no sections at all, or the
    /// selection already sits in the first one going back, or the last one going forward.
    /// </summary>
    /// <param name="sections">The canvas's sections, in order.</param>
    /// <param name="selectedIndices">The positions of the selected pages in the canvas.</param>
    /// <param name="forward">True for the next document, false for the previous one.</param>
    public static int Target(IReadOnlyList<ListViewSection> sections, IReadOnlyCollection<int> selectedIndices,
        bool forward)
    {
        if (sections.Count == 0)
        {
            return -1;
        }
        if (selectedIndices.Count == 0)
        {
            // Nothing to step from, so the step starts outside the list: forward lands on the first
            // document and back on the last, which is also what makes the commands a way in.
            return forward ? 0 : sections.Count - 1;
        }
        // A selection spanning several documents is stepped from its far end in the direction of
        // travel -- otherwise "next" from a selection of documents two to four would land on three,
        // inside what is already selected.
        var from = forward ? selectedIndices.Max() : selectedIndices.Min();
        var current = IndexOfSectionContaining(sections, from);
        if (current == -1)
        {
            return forward ? 0 : sections.Count - 1;
        }
        var target = forward ? current + 1 : current - 1;
        return target >= 0 && target < sections.Count ? target : -1;
    }

    private static int IndexOfSectionContaining(IReadOnlyList<ListViewSection> sections, int index)
    {
        for (int i = 0; i < sections.Count; i++)
        {
            if (sections[i].Contains(index))
            {
                return i;
            }
        }
        return -1;
    }
}
