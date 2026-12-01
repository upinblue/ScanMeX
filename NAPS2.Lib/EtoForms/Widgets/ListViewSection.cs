using Eto.Drawing;

namespace NAPS2.EtoForms.Widgets;

/// <summary>
/// A run of consecutive items in a list view drawn under a heading of its own -- on the page canvas, the
/// pages that make up one document.
/// </summary>
/// <remarks>
/// A range rather than a set of items on purpose: a document is a run of consecutive pages, so a section
/// can never be interleaved with another one and the flat index of an item still says where it is on the
/// screen. Everything that addresses pages by position -- moving them, the drop position, the selection
/// -- therefore keeps working unchanged.
/// </remarks>
/// <param name="Title">The name of the document, or what stands in for it.</param>
/// <param name="Meta">The second, quieter line: page count, status, where it is going.</param>
/// <param name="Color">The status colour the icon is tinted in.</param>
/// <param name="StartIndex">The index of the section's first item.</param>
/// <param name="Count">How many items are in it.</param>
/// <param name="IconName">
/// The status icon drawn in front of the title, or null for none. A shape, not just a colour: done,
/// failed and waiting must stay distinguishable without colour vision and in a contrast theme.
/// </param>
/// <param name="DocumentId">The document the section heads, for its motion; null for unassigned pages.</param>
/// <param name="CanCollapse">Whether the heading offers to collapse or expand the section.</param>
/// <param name="Collapsed">Whether the section is collapsed: its one item stands for all of its pages,
/// and is drawn as a stack.</param>
/// <param name="CollapsedLabel">What is written under the one item of a collapsed section in place of
/// its page number -- how many pages it stands for.</param>
public record ListViewSection(string Title, string Meta, Color Color, int StartIndex, int Count,
    string? IconName = null, Guid? DocumentId = null, bool CanCollapse = false, bool Collapsed = false,
    string? CollapsedLabel = null)
{
    public int EndIndex => StartIndex + Count - 1;

    public bool Contains(int index) => index >= StartIndex && index <= EndIndex;
}
