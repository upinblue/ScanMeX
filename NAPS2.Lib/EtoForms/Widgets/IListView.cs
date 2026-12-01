using Eto.Forms;

namespace NAPS2.EtoForms.Widgets;

public interface IListView<T> : Util.ISelectable<T> where T : notnull
{
    Control Control { get; }

    ContextMenu? ContextMenu { get; set; }

    Eto.Drawing.Size ImageSize { get; set; }

    event EventHandler SelectionChanged;

    event EventHandler ItemClicked;

    event EventHandler<DropEventArgs> Drop;

    /// <summary>
    /// A section's heading was clicked, by index into the sections last given to
    /// <see cref="SetSections"/>. The heading stands for the whole document, so clicking it is how you
    /// take hold of all of its pages at once.
    /// </summary>
    event EventHandler<int> SectionClicked;

    /// <summary>
    /// The collapse mark in a section's heading was clicked, by index into the sections last given to
    /// <see cref="SetSections"/>. Only raised for a section that says it <c>CanCollapse</c>.
    /// </summary>
    event EventHandler<int> SectionToggled
    {
        add { }
        remove { }
    }

    void SetItems(IEnumerable<T> items);

    /// <summary>
    /// Groups the items into sections drawn under headings of their own, or ungroups them when given an
    /// empty list. Call it after every change to the items, since the sections address them by index.
    /// </summary>
    void SetSections(IReadOnlyList<ListViewSection> sections);

    void ApplyDiffs(ListViewDiffs<T> diffs);

    void RegenerateImages();

    /// <summary>
    /// Where the section headings read their motion from: for a document id, the opacity of its arrive
    /// marker and how much of the success colour its status icon still carries. A platform that draws
    /// no headings of its own can ignore it.
    /// </summary>
    void SetSectionMotion(Func<Guid, (float ArriveBar, float Confirmation)>? motion)
    {
    }

    /// <summary>
    /// Brings the item at the given index into view, together with the heading of its section when it
    /// is the section's first item. Does not touch the selection.
    /// </summary>
    void ScrollTo(int index)
    {
    }

    /// <summary>
    /// The first and the last item that are at least partly on screen, or (-1, -1) when none is or the
    /// platform cannot say. What the page canvas reads before it swaps one view for the other, so the
    /// same pages are in front of the operator afterwards.
    /// </summary>
    (int First, int Last) GetVisibleRange() => (-1, -1);

    /// <summary>Repaints the section headings, for a frame of their motion.</summary>
    void InvalidateSections()
    {
    }
}