using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Eto.WinForms;
using Eto.WinForms.Forms.Menu;
using NAPS2.EtoForms.Widgets;
using NAPS2.WinForms;
using ContextMenu = Eto.Forms.ContextMenu;

namespace NAPS2.EtoForms.WinForms;

public class WinFormsListView<T> : IListView<T> where T : notnull
{
    private readonly PageCanvasPainter _painter;
    private readonly ListView _view;
    private readonly Eto.Forms.Control _viewEtoControl;
    private readonly ListViewBehavior<T> _behavior;

    private ListSelection<T> _selection = ListSelection.Empty<T>();
    private bool _refreshing;
    private ContextMenu? _contextMenu;
    private IReadOnlyList<ListViewSection> _sections = [];
    /// <summary>Where a drop would insert, drawn by us; see <see cref="DrawDropIndicator"/>.</summary>
    private int _dropIndex = -1;
    private bool _dropAfterItem;
    private float _dpiScale = 1f;
    private Eto.Drawing.Size _imageSize = new(48, 48);

    public WinFormsListView(ListViewBehavior<T> behavior)
    {
        _behavior = behavior;
        _painter = new PageCanvasPainter(behavior.ColorScheme);
        _view = behavior.ScrollOnDrag ? new DragScrollListView() : new OverlayPaintListView();
        _view.MultiSelect = behavior.MultiSelect;

        if (_behavior.Checkboxes)
        {
            _view.View = View.List;
            _view.CheckBoxes = true;
            _view.ItemChecked += OnSelectedIndexChanged;
        }
        else
        {
            _view.View = View.LargeIcon;
            _view.LargeImageList = new ImageList
            {
                ColorDepth = ColorDepth.Depth32Bit,
                TransparentColor = Color.Transparent
            };
            WinFormsHacks.SetControlStyle(_view,
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint,
                true);
            _view.SelectedIndexChanged += OnSelectedIndexChanged;
        }

        if (_behavior.UseCanvasBackground)
        {
            _view.BackColor = _behavior.ColorScheme.CanvasColor.ToSD();
        }

        if (_view is OverlayPaintListView overlayView)
        {
            if (_behavior.EmptyState != null)
            {
                overlayView.OverlayPaint += DrawEmptyState;
            }
            // Section headings and the drop indicator are both drawn over the native control: comctl32
            // draws its own group headings in the light Explorer blue whatever the window's theme, and
            // it stops drawing the insertion mark altogether once groups are switched on.
            overlayView.OverlayPaint += DrawSectionHeaders;
            overlayView.OverlayPaint += DrawDropIndicator;
        }

        _view.AllowDrop = _behavior.AllowDragDrop;
        _view.ItemActivate += OnItemActivate;
        _view.ItemDrag += OnItemDrag;
        _view.DragEnter += OnDragEnter;
        _view.DragDrop += OnDragDrop;
        _view.DragOver += OnDragOver;
        _view.DragLeave += OnDragLeave;
        _view.MouseMove += OnMouseMove;
        _view.MouseLeave += OnMouseLeave;
        _view.MouseDown += OnMouseDown;

        _viewEtoControl = Eto.Forms.WinFormsHelpers.ToEto(_view);
        ImageList = UseCustomRendering
            ? new WinFormsImageList<T>.Custom(this, _behavior)
            : !_behavior.Checkboxes
                ? new WinFormsImageList<T>.Native(this, _behavior)
                : new WinFormsImageList<T>.Stub(this, _behavior);
        if (UseCustomRendering)
        {
            _view.OwnerDraw = true;
            _view.DrawItem += CustomRenderItem;
        }

        EtoPlatform.Current.AttachDpiDependency(_viewEtoControl, scale =>
        {
            _dpiScale = scale;
            _painter.DpiScale = scale;
            // Reset internal size based on new scale
            ImageSize = ImageSize;
        });
    }

    private bool UseCustomRendering => !_behavior.ShowLabels && !_behavior.Checkboxes;

    /// <summary>
    /// Draws the empty state into the list's own background, so it costs no window and therefore
    /// doesn't intercept the file drops that land in the middle of the list. It paints only while
    /// the list is empty, so there is nothing to hide once the first page arrives.
    /// </summary>
    private void DrawEmptyState(object? sender, PaintEventArgs e)
    {
        var info = _behavior.EmptyState;
        if (info == null || _view.Items.Count > 0)
        {
            return;
        }
        _painter.DrawEmptyState(e.Graphics, _view.ClientRectangle, info.IconName, info.Title, info.Hint,
            _view.Font);
    }

    private void CustomRenderItem(object? sender, DrawListViewItemEventArgs e)
    {
        var image = ImageList.Get(e.Item);
        int imageSizeW = (int) Math.Round(_imageSize.Width * _dpiScale);
        int imageSizeH = (int) Math.Round(_imageSize.Height * _dpiScale);
        var section = _sections.FirstOrDefault(x => x.Contains(e.ItemIndex));
        string? label = _behavior.ShowPageNumbers
            ? PageCanvasPainter.PageLabel(section, e.ItemIndex, _view.Items.Count)
            : null;
        var size = PageCanvasPainter.MeasurePage(image.Width, image.Height, imageSizeW, imageSizeH,
            _painter.LabelOffset(_view.Font, label != null));
        _painter.DrawPage(e.Graphics, e.Bounds, size, label, _view.Font, e.Item.Selected,
            section is { Collapsed: true }, (g, rect) => g.DrawImage(image, rect));
    }

    public Eto.Drawing.Size ImageSize
    {
        get => _imageSize;
        set
        {
            _imageSize = value;
            if (_view.LargeImageList != null)
            {
                int w = (int) Math.Round(_imageSize.Width * _dpiScale);
                int h = (int) Math.Round(_imageSize.Height * _dpiScale);
                WinFormsHacks.SetImageSize(_view.LargeImageList!, new Size(w, h));
            }
        }
    }

    // ---------- sections ----------

    /// <summary>The height of a group's heading band, remembered so it can be drawn while scrolled.</summary>
    private int _headerBandHeight;

    private Func<Guid, (float ArriveBar, float Confirmation)>? _sectionMotion;

    public void SetSectionMotion(Func<Guid, (float ArriveBar, float Confirmation)>? motion)
    {
        _sectionMotion = motion;
    }

    /// <summary>
    /// Repaints only the heading bands -- a frame of motion changes a 3 px bar and a 16 px icon, and the
    /// thumbnails under them have no reason to be drawn again 60 times a second.
    /// </summary>
    public void InvalidateSections()
    {
        for (int i = 0; i < _sections.Count; i++)
        {
            if (HeaderBandFor(i) is { } band)
            {
                _view.Invalidate(band);
            }
        }
    }

    public void SetSections(IReadOnlyList<ListViewSection> sections)
    {
        if (_sections.SequenceEqual(sections))
        {
            return;
        }
        _sections = sections.ToList();
        _view.BeginUpdate();
        try
        {
            _view.Groups.Clear();
            _view.ShowGroups = _sections.Count > 0;
            foreach (var section in _sections)
            {
                // The heading text is left blank on purpose: comctl32 draws its own in the light
                // Explorer blue whatever the window's theme is, and no theming call changes that. It
                // still reserves the band, which is what DrawSectionHeaders paints into.
                var group = new ListViewGroup(" ") { HeaderAlignment = HorizontalAlignment.Left };
                _view.Groups.Add(group);
                if (section.EndIndex >= Items.Count)
                {
                    // Never, now that the sections are built over the very pages this list was brought
                    // to. It used to happen at the end of every scan -- they were built over the image
                    // list, which runs ahead -- and the pages past the end quietly got no group at all,
                    // which puts them in the control's own default group under a heading of its own.
                    // Guarded rather than assumed, because the alternative is an exception thrown from
                    // a repaint; said out loud, because a page drawn outside its document with nothing
                    // reporting why is what this cost a customer a morning of scanning.
                    ScanConsole.App(
                        $"The canvas holds {Items.Count} page(s) but was asked to head " +
                        $"{section.StartIndex + section.Count} of them as '{section.Title}'. The pages " +
                        "past the end are drawn under no document until the next change puts it right.");
                }
                for (int i = section.StartIndex; i <= section.EndIndex && i < Items.Count; i++)
                {
                    Items[i].Group = group;
                }
            }
        }
        finally
        {
            _view.EndUpdate();
        }
        _view.Invalidate();
    }

    /// <summary>
    /// The band a section's heading goes in, in the same coordinates as the item bounds, or null when it
    /// is not on screen.
    /// </summary>
    private Rectangle? HeaderBandFor(int sectionIndex)
    {
        var band = NativeHeaderBand(sectionIndex);
        if (band == null)
        {
            // Derived instead: comctl32 reserves the band directly above the section's first item.
            var section = _sections[sectionIndex];
            if (section.StartIndex >= Items.Count || _headerBandHeight <= 0)
            {
                return null;
            }
            var top = Items[section.StartIndex].Bounds.Top - _headerBandHeight;
            band = new Rectangle(0, top, _view.ClientRectangle.Width, _headerBandHeight);
        }
        else
        {
            _headerBandHeight = band.Value.Height;
        }
        return band.Value.Bottom < 0 || band.Value.Top > _view.ClientRectangle.Height ? null : band;
    }

    /// <summary>
    /// Asks the control where the heading is, which only the native list view knows.
    /// </summary>
    private Rectangle? NativeHeaderBand(int sectionIndex) =>
        ListViewGroups.HeaderBounds(_view, sectionIndex);

    /// <summary>
    /// The heading of each section: a status shape, the document's name, and a quieter line saying how
    /// many pages it has and where it stands. The drawing is <see cref="PageCanvasPainter"/>'s; the band
    /// the native control reserves is ours to fill first.
    /// </summary>
    private void DrawSectionHeaders(object? sender, PaintEventArgs e)
    {
        if (_sections.Count == 0 || Items.Count == 0)
        {
            return;
        }
        using var titleFont = new Font(_view.Font, FontStyle.Bold);
        using var background = new SolidBrush(_behavior.ColorScheme.CanvasColor.ToSD());
        for (int i = 0; i < _sections.Count; i++)
        {
            var band = HeaderBandFor(i);
            if (band == null)
            {
                continue;
            }
            var section = _sections[i];
            e.Graphics.FillRectangle(background, band.Value);
            var motion = section.DocumentId is { } id && _sectionMotion != null ? _sectionMotion(id) : (0f, 0f);
            _painter.DrawHeading(e.Graphics, band.Value, section, titleFont, _view.Font, motion);
        }
    }

    /// <summary>
    /// Where a drop would put the pages. Drawn here rather than with the control's own insertion mark,
    /// which stops appearing as soon as the items are grouped.
    /// </summary>
    private void DrawDropIndicator(object? sender, PaintEventArgs e)
    {
        if (_dropIndex < 0 || _dropIndex >= Items.Count)
        {
            return;
        }
        _painter.DrawDropBar(e.Graphics, Items[_dropIndex].Bounds, _dropAfterItem);
    }

    private void SetDropIndicator(int index, bool afterItem)
    {
        if (_dropIndex == index && _dropAfterItem == afterItem)
        {
            return;
        }
        _dropIndex = index;
        _dropAfterItem = afterItem;
        _view.Invalidate();
    }

    /// <summary>
    /// A click on a heading takes hold of the whole document. Only on the heading itself: the empty
    /// space beside the last row of a section is where a drop lands, and selecting everything from a
    /// click there would fight what the drag is about to do.
    /// </summary>
    private void OnMouseDown(object? sender, MouseEventArgs e)
    {
        if (_sections.Count == 0 || _view.GetItemAt(e.X, e.Y) != null)
        {
            return;
        }
        for (int i = 0; i < _sections.Count; i++)
        {
            if (HeaderBandFor(i) is { } band && band.Contains(e.X, e.Y))
            {
                // The mark's own column, widened to the band's height and out to the edge: a 16 px
                // glyph is the drawing, not the target.
                var mark = _painter.CollapseMarkFor(band);
                if (_sections[i].CanCollapse && e.X <= mark.Right + (int) Math.Round(LeonardoTokens.Space.XS * _dpiScale))
                {
                    SectionToggled?.Invoke(this, i);
                }
                else
                {
                    SectionClicked?.Invoke(this, i);
                }
                return;
            }
        }
    }


    /// <summary>The section the given y coordinate falls in, heading band included.</summary>
    private ListViewSection? SectionAt(int y)
    {
        for (int i = 0; i < _sections.Count; i++)
        {
            var section = _sections[i];
            if (section.StartIndex >= Items.Count)
            {
                continue;
            }
            var top = HeaderBandFor(i)?.Top ?? Items[section.StartIndex].Bounds.Top;
            var last = Math.Min(section.EndIndex, Items.Count - 1);
            if (y >= top && y <= Items[last].Bounds.Bottom)
            {
                return section;
            }
        }
        return null;
    }

    private void OnDragEnter(object? sender, DragEventArgs e)
    {
        var data = e.Data.ToEto();
        // TODO: Figure out why .Contains is not working correctly on net9
        try
        {
            if (data.Contains(_behavior.CustomDragDataType) && _behavior.AllowDragDrop)
            {
                e.Effect = _behavior.GetCustomDragEffect(data.GetData(_behavior.CustomDragDataType)).ToSwf();
                return;
            }
        }
        catch (COMException)
        {
        }
        if (data.Contains("FileDrop") && _behavior.AllowFileDrop)
        {
            e.Effect = DragDropEffects.Copy;
        }
    }

    public Eto.Forms.Control Control => _viewEtoControl;

    public ContextMenu? ContextMenu
    {
        get => _contextMenu;
        set
        {
            _contextMenu = value;
            _view.ContextMenuStrip = (_contextMenu?.Handler as ContextMenuHandler)?.Control;
        }
    }

    public ListView NativeControl => _view;

    public event EventHandler? SelectionChanged;

    public event EventHandler? ItemClicked;

    public event EventHandler<DropEventArgs>? Drop;

    public event EventHandler<int>? SectionClicked;

    public event EventHandler<int>? SectionToggled;

    private ListView.ListViewItemCollection Items => _view.Items;

    private WinFormsImageList<T> ImageList { get; }

    public void SetItems(IEnumerable<T> items)
    {
        if (_refreshing)
        {
            throw new InvalidOperationException();
        }
        _refreshing = true;
        Items.Clear();
        ImageList.Clear();
        foreach (var item in items)
        {
            var listViewItem = Items.Add(GetLabel(item));
            listViewItem.Tag = item;
            ImageList.Append(item, listViewItem);
        }
        SetSelectedItems();
        _refreshing = false;
    }

    private void SetSelectedItems()
    {
        for (int i = 0; i < Items.Count; i++)
        {
            if (_behavior.Checkboxes)
            {
                Items[i].Checked = Selection.Contains((T) Items[i].Tag!);
            }
            else
            {
                Items[i].Selected = Selection.Contains((T) Items[i].Tag!);
            }
        }
    }

    public void RegenerateImages()
    {
        if (_refreshing || Items.Count == 0)
        {
            return;
        }
        if (!UseCustomRendering)
        {
            // TODO: Not sure why but this gets glitchy unless we reset the items too
            Invoker.Current.InvokeDispatch(() =>
                SetItems(_view.Items.Cast<ListViewItem>().Select(x => (T) x.Tag!).ToList()));
            return;
        }
        _refreshing = true;
        _view.BeginUpdate();
        ImageList.Clear();

        var images = new List<Image>();
        foreach (ListViewItem listViewItem in Items)
        {
            var item = (T) listViewItem.Tag!;
            images.Add(ImageList.PartialAppend(item));
        }
        ImageList.FinishPartialAppends(images);

        _view.EndUpdate();
        _refreshing = false;
    }

    public void ApplyDiffs(ListViewDiffs<T> diffs)
    {
        if (_refreshing)
        {
            throw new InvalidOperationException();
        }
        _refreshing = true;
        _view.BeginUpdate();

        // TODO: We might want to make the differ even smarter. e.g. maybe it can generate an arbitrary order of operations that minimizes update cost
        // example: clear then append 1 instead of delete all but 1
        var originalItemsList = Items.OfType<ListViewItem>().Select(x => (T) x.Tag!).ToList();
        var originalItemsSet = new HashSet<T>(originalItemsList);
        if (!diffs.AppendOperations.Any() && !diffs.ReplaceOperations.Any() &&
            diffs.TrimOperations.Any(x => x.Count == Items.Count))
        {
            ImageList.Clear();
            Items.Clear();
        }
        else
        {
            foreach (var append in diffs.AppendOperations)
            {
                // TODO: We want to use the thumbnail bitmap from the ImageRenderState, though we need to consider lifetime/disposal
                // TODO: Use AddRange instead?
                // TODO: Add this to the new ImageListViewBehavior
                //  _thumbnailProvider.GetThumbnail(append.Image.Source, ThumbnailSize)
                var listViewItem = Items.Add(GetLabel(append.Item));
                listViewItem.Tag = append.Item;
                ImageList.Append(append.Item, listViewItem);
            }
            foreach (var replace in diffs.ReplaceOperations)
            {
                // TODO: This seems to have some race condition (errors when changing languages while thumbnails render)
                Items[replace.Index].Tag = replace.Item;
                ImageList.Replace(replace.Item, replace.Index);
            }
            foreach (var trim in diffs.TrimOperations)
            {
                for (int i = 0; i < trim.Count; i++)
                {
                    Items.RemoveAt(Items.Count - 1);
                    ImageList.DeleteFromEnd();
                }
            }
        }
        SetSelectedItems();
        var newItemsList = Items.OfType<ListViewItem>().Select(x => (T) x.Tag!).ToList();
        var newItemsSet = new HashSet<T>(newItemsList);
        if (originalItemsSet.SetEquals(newItemsSet) && !originalItemsList.SequenceEqual(newItemsList))
        {
            ScrollToSelection();
        }
        _view.EndUpdate();
        _view.Invalidate();
        _refreshing = false;
    }

    /// <summary>
    /// Brings a page into view, and with it the heading of its document when it is the document's first
    /// page -- which is what jumping to a document means.
    /// </summary>
    /// <remarks>
    /// EnsureVisible alone puts the item at the edge of the view and leaves the heading above it cut
    /// off, so the operator lands on a row of pages with nothing saying whose they are. The list is
    /// nudged down by what is missing of the band.
    /// </remarks>
    public void ScrollTo(int index)
    {
        if (index < 0 || index >= Items.Count)
        {
            return;
        }
        _view.EnsureVisible(index);
        for (int i = 0; i < _sections.Count; i++)
        {
            if (_sections[i].StartIndex != index)
            {
                continue;
            }
            // Read after EnsureVisible: the band is where the scroll has just put it.
            var top = Items[index].Bounds.Top - _headerBandHeight;
            if (ListViewGroups.HeaderBounds(_view, i) is { } band)
            {
                top = band.Top;
            }
            if (top < 0)
            {
                ListViewGroups.ScrollBy(_view, top);
            }
            return;
        }
    }

    public (int First, int Last) GetVisibleRange()
    {
        int first = -1, last = -1;
        var client = _view.ClientRectangle;
        for (int i = 0; i < Items.Count; i++)
        {
            if (!Items[i].Bounds.IntersectsWith(client))
            {
                continue;
            }
            if (first < 0)
            {
                first = i;
            }
            last = i;
        }
        return (first, last);
    }

    private void ScrollToSelection()
    {
        // If selection is empty (e.g. after interleave), this scrolls to top
        _view.EnsureVisible(_view.SelectedIndices.OfType<int>().LastOrDefault());
        _view.EnsureVisible(_view.SelectedIndices.OfType<int>().FirstOrDefault());
    }

    public ListSelection<T> Selection
    {
        get => _selection;
        set
        {
            if (_selection == value)
            {
                return;
            }
            _selection = value ?? throw new ArgumentNullException(nameof(value));
            if (!_refreshing)
            {
                _refreshing = true;
                SetSelectedItems();
                _refreshing = false;
            }
            SelectionChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private string GetLabel(T item) => _behavior.ShowLabels ? _behavior.GetLabel(item) : "";

    private void OnSelectedIndexChanged(object? sender, EventArgs e)
    {
        if (!_refreshing)
        {
            _refreshing = true;
            var items = _behavior.Checkboxes
                ? _view.CheckedItems.Cast<ListViewItem>()
                : _view.SelectedItems.Cast<ListViewItem>();
            Selection = ListSelection.From(items.Select(x => (T) x.Tag!));
            _refreshing = false;
        }
    }

    private void OnItemActivate(object? sender, EventArgs e)
    {
        ItemClicked?.Invoke(this, EventArgs.Empty);
    }

    private void OnItemDrag(object? sender, ItemDragEventArgs e)
    {
        if (!_behavior.AllowDragDrop)
        {
            return;
        }
        // Provide drag data
        if (Selection.Count > 0)
        {
            var dataObject = new DataObject();
            dataObject.SetData(_behavior.CustomDragDataType, _behavior.SerializeCustomDragData(Selection.ToArray()));
            _view.DoDragDrop(dataObject, DragDropEffects.Move | DragDropEffects.Copy);
        }
    }

    private void OnDragDrop(object? sender, DragEventArgs e)
    {
        var (index, anchor, _) = GetDragPosition(e);
        SetDropIndicator(-1, false);
        if (index != -1)
        {
            var data = e.Data.ToEto();
            // TODO: Figure out why .Contains is not working correctly on net9
            try
            {
                if (data.Contains(_behavior.CustomDragDataType))
                {
                    Drop?.Invoke(this,
                        new DropEventArgs(index, data.GetData(_behavior.CustomDragDataType), anchor));
                }
            }
            catch (COMException)
            {
            }
            try
            {
                if (data.Contains("FileDrop"))
                {
                    var filePaths = (string[]) e.Data!.GetData(DataFormats.FileDrop)!;
                    Drop?.Invoke(this, new DropEventArgs(index, filePaths, anchor));
                }
            }
            catch (COMException)
            {
            }
        }
    }

    private void OnDragLeave(object? sender, EventArgs e)
    {
        SetDropIndicator(-1, false);
    }

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        if (e.Effect == DragDropEffects.Move && Items.Count > 0)
        {
            // Drawn against the page the pointer is over rather than the page the insert index names,
            // so the bar sits inside the section the drop will land in. Between two documents those are
            // different places: the same index is both "after the last page of this one" and "before the
            // first page of the next", and the bar has to say which of the two is about to happen.
            var (_, anchor, after) = GetDragPosition(e);
            SetDropIndicator(anchor, after);
        }
    }

    /// <summary>
    /// Where a drop would land: the index it inserts at, the item the pointer is over, and which side of
    /// that item it is on. The last two are what say which document the pages join; see
    /// <see cref="DropEventArgs.AnchorIndex"/>.
    /// </summary>
    private (int Index, int Anchor, bool After) GetDragPosition(DragEventArgs e)
    {
        if (Items.Count == 0)
        {
            return (0, -1, false);
        }
        Point cp = _view.PointToClient(new Point(e.X, e.Y));
        ListViewItem? dragToItem = _view.GetItemAt(cp.X, cp.Y);
        if (dragToItem == null)
        {
            var items = Items.Cast<ListViewItem>().ToList();
            var minY = items.Select(x => x.Bounds.Top).Min();
            var maxY = items.Select(x => x.Bounds.Bottom).Max();
            if (cp.Y < minY)
            {
                cp.Y = minY;
            }
            if (cp.Y > maxY)
            {
                cp.Y = maxY;
            }
            var row = items.Where(x => x.Bounds.Top <= cp.Y && x.Bounds.Bottom >= cp.Y).OrderBy(x => x.Bounds.X)
                .ToList();
            dragToItem = row.FirstOrDefault(x => x.Bounds.Right >= cp.X) ?? row.LastOrDefault();
        }
        if (dragToItem == null)
        {
            // With sections there are bands between the rows that hold no item -- the headings. A drop
            // on one of those means the section it belongs to, not nowhere, and it means the front of
            // it: the heading is above the section's first page.
            var section = SectionAt(cp.Y);
            return section == null ? (-1, -1, false) : (section.StartIndex, section.StartIndex, false);
        }
        var after = cp.X > dragToItem.Bounds.X + dragToItem.Bounds.Width / 2;
        return (after ? dragToItem.Index + 1 : dragToItem.Index, dragToItem.Index, after);
    }

    private void OnMouseMove(object? sender, MouseEventArgs e)
    {
        if (_behavior.UseHandCursor)
        {
            _view.Cursor = _view.GetItemAt(e.X, e.Y) == null ? Cursors.Default : Cursors.Hand;
        }
    }

    private void OnMouseLeave(object? sender, EventArgs e)
    {
        if (_behavior.UseHandCursor)
        {
            _view.Cursor = Cursors.Default;
        }
    }
}