using System.Drawing;
using System.Runtime.InteropServices;

namespace NAPS2.EtoForms.WinForms;

/// <summary>
/// What the lanes view tells its UI Automation provider about itself. Lanes and items are addressed by
/// position, as they stand at the moment of the call.
/// </summary>
internal interface ILanesAutomationHost
{
    /// <summary>Whether the control has a window yet. Asking for its handle before that would create one.</summary>
    bool HasWindow { get; }
    IntPtr WindowHandle { get; }
    string CanvasName { get; }
    bool HasKeyboardFocus { get; }
    bool MultiSelect { get; }
    Rectangle ScreenBounds { get; }

    int LaneCount { get; }
    /// <summary>What a lane is recognised by across changes to the canvas.</summary>
    object LaneKey(int lane);
    int LaneOfKey(object key);
    string LaneName(int lane);
    Rectangle LaneScreenBounds(int lane);
    bool LaneHasHeading(int lane);
    bool LaneCanCollapse(int lane);
    bool LaneCollapsed(int lane);
    int LaneStart(int lane);
    int LaneItemCount(int lane);
    /// <summary>How far the lane is scrolled sideways, 0 to 100, or -1 when all of it is in view.</summary>
    double LaneScrollPercent(int lane);
    /// <summary>The share of the lane that is in view, 0 to 100.</summary>
    double LaneViewPercent(int lane);
    void SetLaneScrollPercent(int lane, double percent);
    void ToggleLane(int lane);
    void SelectLane(int lane);

    /// <summary>How far the canvas is scrolled down, 0 to 100, or -1 when all of it is in view.</summary>
    double ScrollPercent { get; }
    double ViewPercent { get; }
    void SetScrollPercent(double percent);

    int ItemCount { get; }
    object ItemKey(int item);
    int ItemOfKey(object key);
    int LaneOfItem(int item);
    string ItemName(int item);
    /// <summary>The page's number within its document, counted from one, and how many the document has.</summary>
    (int Position, int Size) ItemPosition(int item);
    Rectangle ItemScreenBounds(int item);
    bool ItemOnScreen(int item);
    bool ItemSelected(int item);
    int FocusedItem { get; }
    IReadOnlyList<int> SelectedItems { get; }
    void SelectOnly(int item);
    void AddToSelection(int item);
    void RemoveFromSelection(int item);
    void FocusItem(int item);
    void ScrollToItem(int item);
    void OpenItem(int item);

    /// <summary>What is at a point on the screen: an item, else the lane whose heading it is, else neither.</summary>
    (int Lane, int Item) HitTest(Point screen);
}

/// <summary>
/// The lanes view as UI Automation sees it: a list, a group for every document, and the pages as list
/// items inside their document's group.
/// </summary>
/// <remarks>
/// <para>
/// Written against the provider interfaces directly because WinForms leaves no other way. Its public
/// <c>AccessibleObject</c> reaches UI Automation only through the MSAA bridge, which knows a flat list
/// of children and three of the patterns; the members that would make an <c>AccessibleObject</c> a real
/// provider are internal to System.Windows.Forms. So the control answers <c>WM_GETOBJECT</c> itself and
/// hands out these objects. The interfaces and ids below are declared from the Windows SDK's
/// <c>UIAutomationCore.h</c>; the order of the members is the binary contract and must not change.
/// </para>
/// <para>
/// A provider object stands for a document or a page, not for a position: positions shift with every
/// scanned page, and a screen reader holding on to "the third item" must not find another page behind
/// it. Each one keeps the key the view gave it and looks its position up on every call; an element
/// whose page has gone answers that it is no longer available.
/// </para>
/// </remarks>
internal sealed class LanesAutomation
{
    private const int UiaAppendRuntimeId = 3;
    private const int ElementNotAvailable = unchecked((int) 0x80040201);

    private readonly ILanesAutomationHost _host;
    private readonly Root _root;
    private readonly Dictionary<object, LaneElement> _lanes = new();
    private readonly Dictionary<object, ItemElement> _items = new();
    private int _nextId = 1;
    private Dictionary<object, bool> _collapsed = new();

    public LanesAutomation(ILanesAutomationHost host)
    {
        _host = host;
        _root = new Root(this);
    }

    /// <summary>Answers <c>WM_GETOBJECT</c> for the control.</summary>
    public IntPtr ReturnProvider(IntPtr wParam, IntPtr lParam) =>
        Native.UiaReturnRawElementProvider(_host.WindowHandle, wParam, lParam, _root);

    /// <summary>Lets go of every client; for when the window is destroyed.</summary>
    public void Disconnect()
    {
        try
        {
            Native.UiaReturnRawElementProvider(_host.WindowHandle, IntPtr.Zero, IntPtr.Zero, null);
            Native.UiaDisconnectProvider(_root);
        }
        catch (Exception ex)
        {
            Log.ErrorException("Error disconnecting the canvas from UI Automation", ex);
        }
    }

    /// <summary>The pages or the documents changed: what a client has read of the tree is stale.</summary>
    public void StructureChanged()
    {
        // Elements whose page or document is gone are let go of; a client still holding one is told
        // it is unavailable, by the lookup in the element itself.
        foreach (var key in _items.Keys.Where(x => _host.ItemOfKey(x) < 0).ToList())
        {
            _items.Remove(key);
        }
        foreach (var key in _lanes.Keys.Where(x => _host.LaneOfKey(x) < 0).ToList())
        {
            _lanes.Remove(key);
        }
        RaiseExpandCollapseChanges();
        Raise(() => Native.UiaRaiseStructureChangedEvent(_root, StructureChangeType.ChildrenInvalidated, null, 0));
    }

    /// <summary>
    /// Tells a client which documents were collapsed or expanded since the last change. A structure change
    /// alone says only that the tree is stale; a screen reader announces "collapsed" or "expanded" from this
    /// event, and without it a document folded away by the heading's mark, the menu or the shortcut changes
    /// state without a word. Remembered for every lane, listened to or not -- otherwise the first change
    /// after a client attaches would have nothing to compare against.
    /// </summary>
    private void RaiseExpandCollapseChanges()
    {
        var now = new Dictionary<object, bool>();
        for (int lane = 0; lane < _host.LaneCount; lane++)
        {
            if (_host.LaneCanCollapse(lane) || _host.LaneCollapsed(lane))
            {
                now[_host.LaneKey(lane)] = _host.LaneCollapsed(lane);
            }
        }
        foreach (var (key, collapsed) in now)
        {
            if (_collapsed.TryGetValue(key, out bool was) && was != collapsed)
            {
                int lane = _host.LaneOfKey(key);
                var oldState = (int) (was ? ExpandCollapseState.Collapsed : ExpandCollapseState.Expanded);
                var newState = (int) (collapsed ? ExpandCollapseState.Collapsed : ExpandCollapseState.Expanded);
                Raise(() => Native.UiaRaiseAutomationPropertyChangedEvent(Lane(lane),
                    PropertyId.ExpandCollapseState, oldState, newState));
            }
        }
        _collapsed = now;
    }

    public void FocusChanged(int item)
    {
        if (item >= 0 && item < _host.ItemCount)
        {
            Raise(() => Native.UiaRaiseAutomationEvent(Item(item), EventId.AutomationFocusChanged));
        }
    }

    public void SelectionChanged()
    {
        var selected = _host.SelectedItems;
        if (selected.Count == 1)
        {
            Raise(() => Native.UiaRaiseAutomationEvent(Item(selected[0]), EventId.ElementSelected));
        }
        else
        {
            Raise(() => Native.UiaRaiseAutomationEvent(_root, EventId.SelectionInvalidated));
        }
    }

    private void Raise(Func<int> raise)
    {
        try
        {
            // Building an element for an event nobody receives is the cost of every arrow key otherwise.
            if (_host.HasWindow && Native.UiaClientsAreListening())
            {
                raise();
            }
        }
        catch (Exception ex)
        {
            // Raised from the middle of a click or a key press; an assistive technology that has gone
            // away must not take the gesture with it.
            Log.ErrorException("Error raising a UI Automation event for the canvas", ex);
        }
    }

    private LaneElement Lane(int lane)
    {
        var key = _host.LaneKey(lane);
        if (!_lanes.TryGetValue(key, out var element))
        {
            element = _lanes[key] = new LaneElement(this, key, _nextId++);
        }
        return element;
    }

    private ItemElement Item(int item)
    {
        var key = _host.ItemKey(item);
        if (!_items.TryGetValue(key, out var element))
        {
            element = _items[key] = new ItemElement(this, key, _nextId++);
        }
        return element;
    }

    private static UiaRect ToUia(Rectangle rect) =>
        new() { Left = rect.Left, Top = rect.Top, Width = rect.Width, Height = rect.Height };

    private static Exception Gone() => new COMException("The element is no longer in the canvas.", ElementNotAvailable);

    // ---------- the canvas ----------

    private sealed class Root(LanesAutomation owner) : IRawElementProviderSimple, IRawElementProviderFragment,
        IRawElementProviderFragmentRoot, ISelectionProvider, IScrollProvider
    {
        private ILanesAutomationHost Host => owner._host;

        public ProviderOptions ProviderOptions => ProviderOptions.ServerSideProvider | ProviderOptions.UseComThreading;

        public object? GetPatternProvider(int patternId) => patternId switch
        {
            PatternId.Selection => this,
            PatternId.Scroll => this,
            _ => null
        };

        public object? GetPropertyValue(int propertyId) => propertyId switch
        {
            PropertyId.ControlType => ControlTypeId.List,
            PropertyId.Name => Host.CanvasName,
            PropertyId.AutomationId => "PageCanvas",
            PropertyId.IsKeyboardFocusable => true,
            PropertyId.HasKeyboardFocus => Host.HasKeyboardFocus && Host.FocusedItem < 0,
            PropertyId.IsControlElement => true,
            PropertyId.IsContentElement => true,
            _ => null
        };

        public IRawElementProviderSimple? HostRawElementProvider
        {
            get
            {
                Native.UiaHostProviderFromHwnd(Host.WindowHandle, out var provider);
                return provider;
            }
        }

        public IRawElementProviderFragment? Navigate(NavigateDirection direction) => direction switch
        {
            NavigateDirection.FirstChild when Host.LaneCount > 0 => owner.Lane(0),
            NavigateDirection.LastChild when Host.LaneCount > 0 => owner.Lane(Host.LaneCount - 1),
            _ => null
        };

        // The window supplies the root's own id.
        public int[]? GetRuntimeId() => null;

        public UiaRect BoundingRectangle => ToUia(Host.ScreenBounds);

        public object[]? GetEmbeddedFragmentRoots() => null;

        public void SetFocus()
        {
        }

        public IRawElementProviderFragmentRoot FragmentRoot => this;

        public IRawElementProviderFragment ElementProviderFromPoint(double x, double y)
        {
            var (lane, item) = Host.HitTest(new Point((int) x, (int) y));
            return item >= 0 ? owner.Item(item) : lane >= 0 ? owner.Lane(lane) : this;
        }

        public IRawElementProviderFragment? GetFocus() =>
            Host.HasKeyboardFocus && Host.FocusedItem >= 0 ? owner.Item(Host.FocusedItem) : null;

        public object[] GetSelection() => Host.SelectedItems.Select(x => (object) owner.Item(x)).ToArray();

        public bool CanSelectMultiple => Host.MultiSelect;

        public bool IsSelectionRequired => false;

        public void Scroll(ScrollAmount horizontal, ScrollAmount vertical)
        {
            double step = vertical switch
            {
                ScrollAmount.LargeDecrement => -Host.ViewPercent,
                ScrollAmount.SmallDecrement => -Host.ViewPercent / 4,
                ScrollAmount.SmallIncrement => Host.ViewPercent / 4,
                ScrollAmount.LargeIncrement => Host.ViewPercent,
                _ => 0
            };
            if (step != 0 && Host.ScrollPercent >= 0)
            {
                Host.SetScrollPercent(Math.Clamp(Host.ScrollPercent + step, 0, 100));
            }
        }

        public void SetScrollPercent(double horizontal, double vertical)
        {
            if (vertical >= 0 && Host.ScrollPercent >= 0)
            {
                Host.SetScrollPercent(Math.Clamp(vertical, 0, 100));
            }
        }

        // -1 is UI Automation's "this direction does not scroll". The canvas as a whole never scrolls
        // sideways; each document's group does.
        public double HorizontalScrollPercent => -1;

        public double VerticalScrollPercent => Host.ScrollPercent;

        public double HorizontalViewSize => 100;

        public double VerticalViewSize => Host.ViewPercent;

        public bool HorizontallyScrollable => false;

        public bool VerticallyScrollable => Host.ScrollPercent >= 0;
    }

    // ---------- a document ----------

    private sealed class LaneElement(LanesAutomation owner, object key, int id) : IRawElementProviderSimple,
        IRawElementProviderFragment, IExpandCollapseProvider, IInvokeProvider, IScrollProvider
    {
        private ILanesAutomationHost Host => owner._host;

        private int Index
        {
            get
            {
                int lane = Host.LaneOfKey(key);
                return lane >= 0 ? lane : throw Gone();
            }
        }

        public ProviderOptions ProviderOptions => ProviderOptions.ServerSideProvider | ProviderOptions.UseComThreading;

        public object? GetPatternProvider(int patternId)
        {
            int lane = Index;
            return patternId switch
            {
                PatternId.ExpandCollapse when Host.LaneCanCollapse(lane) => this,
                PatternId.Invoke when Host.LaneHasHeading(lane) => this,
                PatternId.Scroll => this,
                _ => null
            };
        }

        public object? GetPropertyValue(int propertyId)
        {
            int lane = Index;
            return propertyId switch
            {
                PropertyId.ControlType => ControlTypeId.Group,
                PropertyId.Name => Host.LaneName(lane),
                PropertyId.AutomationId => "Document" + id,
                PropertyId.IsKeyboardFocusable => false,
                PropertyId.HasKeyboardFocus => false,
                PropertyId.IsControlElement => true,
                PropertyId.IsContentElement => true,
                PropertyId.IsOffscreen => !Host.ScreenBounds.IntersectsWith(Host.LaneScreenBounds(lane)),
                PropertyId.PositionInSet => lane + 1,
                PropertyId.SizeOfSet => Host.LaneCount,
                _ => null
            };
        }

        public IRawElementProviderSimple? HostRawElementProvider => null;

        public IRawElementProviderFragment? Navigate(NavigateDirection direction)
        {
            int lane = Index;
            return direction switch
            {
                NavigateDirection.Parent => owner._root,
                NavigateDirection.NextSibling when lane + 1 < Host.LaneCount => owner.Lane(lane + 1),
                NavigateDirection.PreviousSibling when lane > 0 => owner.Lane(lane - 1),
                NavigateDirection.FirstChild when Host.LaneItemCount(lane) > 0 => owner.Item(Host.LaneStart(lane)),
                NavigateDirection.LastChild when Host.LaneItemCount(lane) > 0 =>
                    owner.Item(Host.LaneStart(lane) + Host.LaneItemCount(lane) - 1),
                _ => null
            };
        }

        public int[] GetRuntimeId() => [UiaAppendRuntimeId, id];

        public UiaRect BoundingRectangle => ToUia(Host.LaneScreenBounds(Index));

        public object[]? GetEmbeddedFragmentRoots() => null;

        public void SetFocus()
        {
        }

        public IRawElementProviderFragmentRoot FragmentRoot => owner._root;

        public void Expand()
        {
            int lane = Index;
            if (Host.LaneCollapsed(lane))
            {
                Host.ToggleLane(lane);
            }
        }

        public void Collapse()
        {
            int lane = Index;
            if (!Host.LaneCollapsed(lane))
            {
                Host.ToggleLane(lane);
            }
        }

        public ExpandCollapseState ExpandCollapseState =>
            Host.LaneCollapsed(Index) ? ExpandCollapseState.Collapsed : ExpandCollapseState.Expanded;

        /// <summary>What a click on the heading does: take hold of the whole document.</summary>
        public void Invoke() => Host.SelectLane(Index);

        public void Scroll(ScrollAmount horizontal, ScrollAmount vertical)
        {
            int lane = Index;
            double view = Host.LaneViewPercent(lane);
            double step = horizontal switch
            {
                ScrollAmount.LargeDecrement => -view,
                ScrollAmount.SmallDecrement => -view / 4,
                ScrollAmount.SmallIncrement => view / 4,
                ScrollAmount.LargeIncrement => view,
                _ => 0
            };
            if (step != 0 && Host.LaneScrollPercent(lane) >= 0)
            {
                Host.SetLaneScrollPercent(lane, Math.Clamp(Host.LaneScrollPercent(lane) + step, 0, 100));
            }
        }

        public void SetScrollPercent(double horizontal, double vertical)
        {
            int lane = Index;
            if (horizontal >= 0 && Host.LaneScrollPercent(lane) >= 0)
            {
                Host.SetLaneScrollPercent(lane, Math.Clamp(horizontal, 0, 100));
            }
        }

        public double HorizontalScrollPercent => Host.LaneScrollPercent(Index);

        public double VerticalScrollPercent => -1;

        public double HorizontalViewSize => Host.LaneViewPercent(Index);

        public double VerticalViewSize => 100;

        public bool HorizontallyScrollable => Host.LaneScrollPercent(Index) >= 0;

        public bool VerticallyScrollable => false;
    }

    // ---------- a page ----------

    private sealed class ItemElement(LanesAutomation owner, object key, int id) : IRawElementProviderSimple,
        IRawElementProviderFragment, ISelectionItemProvider, IInvokeProvider, IScrollItemProvider
    {
        private ILanesAutomationHost Host => owner._host;

        private int Index
        {
            get
            {
                int item = Host.ItemOfKey(key);
                return item >= 0 ? item : throw Gone();
            }
        }

        public ProviderOptions ProviderOptions => ProviderOptions.ServerSideProvider | ProviderOptions.UseComThreading;

        public object? GetPatternProvider(int patternId) => patternId switch
        {
            PatternId.SelectionItem => this,
            PatternId.Invoke => this,
            PatternId.ScrollItem => this,
            _ => null
        };

        public object? GetPropertyValue(int propertyId)
        {
            int item = Index;
            return propertyId switch
            {
                PropertyId.ControlType => ControlTypeId.ListItem,
                PropertyId.Name => Host.ItemName(item),
                PropertyId.AutomationId => "Page" + id,
                PropertyId.IsKeyboardFocusable => true,
                PropertyId.HasKeyboardFocus => Host.HasKeyboardFocus && Host.FocusedItem == item,
                PropertyId.IsControlElement => true,
                PropertyId.IsContentElement => true,
                PropertyId.IsOffscreen => !Host.ItemOnScreen(item),
                PropertyId.PositionInSet => Host.ItemPosition(item).Position,
                PropertyId.SizeOfSet => Host.ItemPosition(item).Size,
                _ => null
            };
        }

        public IRawElementProviderSimple? HostRawElementProvider => null;

        public IRawElementProviderFragment? Navigate(NavigateDirection direction)
        {
            int item = Index;
            int lane = Host.LaneOfItem(item);
            int start = Host.LaneStart(lane), count = Host.LaneItemCount(lane);
            return direction switch
            {
                NavigateDirection.Parent => owner.Lane(lane),
                NavigateDirection.NextSibling when item + 1 < start + count => owner.Item(item + 1),
                NavigateDirection.PreviousSibling when item > start => owner.Item(item - 1),
                _ => null
            };
        }

        public int[] GetRuntimeId() => [UiaAppendRuntimeId, id];

        public UiaRect BoundingRectangle => ToUia(Host.ItemScreenBounds(Index));

        public object[]? GetEmbeddedFragmentRoots() => null;

        public void SetFocus() => Host.FocusItem(Index);

        public IRawElementProviderFragmentRoot FragmentRoot => owner._root;

        public void Select() => Host.SelectOnly(Index);

        public void AddToSelection() => Host.AddToSelection(Index);

        public void RemoveFromSelection() => Host.RemoveFromSelection(Index);

        public bool IsSelected => Host.ItemSelected(Index);

        public IRawElementProviderSimple SelectionContainer => owner._root;

        /// <summary>What a double click does: open the page in the viewer.</summary>
        public void Invoke() => Host.OpenItem(Index);

        public void ScrollIntoView() => Host.ScrollToItem(Index);
    }

    // ---------- UIAutomationCore.h ----------

    private static class PropertyId
    {
        public const int ControlType = 30003;
        public const int Name = 30005;
        public const int HasKeyboardFocus = 30008;
        public const int IsKeyboardFocusable = 30009;
        public const int AutomationId = 30011;
        public const int IsControlElement = 30016;
        public const int IsContentElement = 30017;
        public const int IsOffscreen = 30022;
        public const int ExpandCollapseState = 30070;
        public const int PositionInSet = 30152;
        public const int SizeOfSet = 30153;
    }

    private static class PatternId
    {
        public const int Invoke = 10000;
        public const int Selection = 10001;
        public const int Scroll = 10004;
        public const int ExpandCollapse = 10005;
        public const int SelectionItem = 10010;
        public const int ScrollItem = 10017;
    }

    private static class ControlTypeId
    {
        public const int ListItem = 50007;
        public const int List = 50008;
        public const int Group = 50026;
    }

    private static class EventId
    {
        public const int AutomationFocusChanged = 20005;
        public const int ElementSelected = 20012;
        public const int SelectionInvalidated = 20013;
    }

    private static class Native
    {
        [DllImport("UIAutomationCore.dll")]
        public static extern IntPtr UiaReturnRawElementProvider(IntPtr hwnd, IntPtr wParam, IntPtr lParam,
            IRawElementProviderSimple? provider);

        [DllImport("UIAutomationCore.dll")]
        public static extern int UiaHostProviderFromHwnd(IntPtr hwnd, out IRawElementProviderSimple provider);

        [DllImport("UIAutomationCore.dll")]
        public static extern int UiaRaiseAutomationEvent(IRawElementProviderSimple provider, int eventId);

        [DllImport("UIAutomationCore.dll")]
        public static extern int UiaRaiseAutomationPropertyChangedEvent(IRawElementProviderSimple provider,
            int propertyId, [MarshalAs(UnmanagedType.Struct)] object oldValue,
            [MarshalAs(UnmanagedType.Struct)] object newValue);

        [DllImport("UIAutomationCore.dll")]
        public static extern int UiaRaiseStructureChangedEvent(IRawElementProviderSimple provider,
            StructureChangeType type, int[]? runtimeId, int runtimeIdLength);

        [DllImport("UIAutomationCore.dll")]
        public static extern int UiaDisconnectProvider(IRawElementProviderSimple provider);

        [DllImport("UIAutomationCore.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool UiaClientsAreListening();
    }
}

[Flags]
internal enum ProviderOptions
{
    ServerSideProvider = 0x2,
    UseComThreading = 0x20
}

internal enum NavigateDirection
{
    Parent = 0,
    NextSibling = 1,
    PreviousSibling = 2,
    FirstChild = 3,
    LastChild = 4
}

internal enum ExpandCollapseState
{
    Collapsed = 0,
    Expanded = 1
}

internal enum StructureChangeType
{
    ChildrenInvalidated = 2
}

internal enum ScrollAmount
{
    LargeDecrement = 0,
    SmallDecrement = 1,
    NoAmount = 2,
    LargeIncrement = 3,
    SmallIncrement = 4
}

[StructLayout(LayoutKind.Sequential)]
internal struct UiaRect
{
    public double Left;
    public double Top;
    public double Width;
    public double Height;
}

[ComImport, Guid("d6dd68d1-86fd-4332-8666-9abedea2d24c"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IRawElementProviderSimple
{
    ProviderOptions ProviderOptions { get; }

    [return: MarshalAs(UnmanagedType.IUnknown)]
    object? GetPatternProvider(int patternId);

    object? GetPropertyValue(int propertyId);

    IRawElementProviderSimple? HostRawElementProvider { get; }
}

[ComImport, Guid("f7063da8-8359-439c-9297-bbc5299a7d87"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IRawElementProviderFragment
{
    IRawElementProviderFragment? Navigate(NavigateDirection direction);

    [return: MarshalAs(UnmanagedType.SafeArray, SafeArraySubType = VarEnum.VT_I4)]
    int[]? GetRuntimeId();

    UiaRect BoundingRectangle { get; }

    [return: MarshalAs(UnmanagedType.SafeArray, SafeArraySubType = VarEnum.VT_UNKNOWN)]
    object[]? GetEmbeddedFragmentRoots();

    void SetFocus();

    IRawElementProviderFragmentRoot FragmentRoot { get; }
}

[ComImport, Guid("620ce2a5-ab8f-40a9-86cb-de3c75599b58"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IRawElementProviderFragmentRoot
{
    IRawElementProviderFragment ElementProviderFromPoint(double x, double y);

    IRawElementProviderFragment? GetFocus();
}

[ComImport, Guid("fb8b03af-3bdf-48d4-bd36-1a65793be168"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface ISelectionProvider
{
    [return: MarshalAs(UnmanagedType.SafeArray, SafeArraySubType = VarEnum.VT_UNKNOWN)]
    object[] GetSelection();

    bool CanSelectMultiple { [return: MarshalAs(UnmanagedType.Bool)] get; }

    bool IsSelectionRequired { [return: MarshalAs(UnmanagedType.Bool)] get; }
}

[ComImport, Guid("2acad808-b2d4-452d-a407-91ff1ad167b2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface ISelectionItemProvider
{
    void Select();

    void AddToSelection();

    void RemoveFromSelection();

    bool IsSelected { [return: MarshalAs(UnmanagedType.Bool)] get; }

    IRawElementProviderSimple SelectionContainer { get; }
}

[ComImport, Guid("54fcb24b-e18e-47a2-b4d3-eccbe77599a2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IInvokeProvider
{
    void Invoke();
}

[ComImport, Guid("d847d3a5-cab0-4a98-8c32-ecb45c59ad24"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IExpandCollapseProvider
{
    void Expand();

    void Collapse();

    ExpandCollapseState ExpandCollapseState { get; }
}

[ComImport, Guid("2360c714-4bf1-4b26-ba65-9b21316127eb"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IScrollItemProvider
{
    void ScrollIntoView();
}

[ComImport, Guid("b38b8077-1fc3-42a5-8cae-d40c2215055a"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IScrollProvider
{
    void Scroll(ScrollAmount horizontal, ScrollAmount vertical);

    void SetScrollPercent(double horizontal, double vertical);

    double HorizontalScrollPercent { get; }

    double VerticalScrollPercent { get; }

    double HorizontalViewSize { get; }

    double VerticalViewSize { get; }

    bool HorizontallyScrollable { [return: MarshalAs(UnmanagedType.Bool)] get; }

    bool VerticallyScrollable { [return: MarshalAs(UnmanagedType.Bool)] get; }
}
