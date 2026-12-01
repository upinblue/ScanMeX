using System.Collections.Immutable;
using System.ComponentModel;
using System.Threading;
using Eto.Drawing;
using Eto.Forms;
using NAPS2.EtoForms.Desktop;
using NAPS2.EtoForms.Layout;
using NAPS2.EtoForms.Notifications;
using NAPS2.EtoForms.Widgets;
using NAPS2.ImportExport.Images;
using NAPS2.PostScan;
using NAPS2.Scan;

namespace NAPS2.EtoForms.Ui;

public abstract class DesktopForm : EtoFormBase
{
    private readonly DesktopKeyboardShortcuts _keyboardShortcuts;
    private readonly NotificationManager _notificationManager;
    private readonly CultureHelper _cultureHelper;
    protected readonly ColorScheme _colorScheme;
    protected readonly IProfileManager _profileManager;
    protected readonly ThumbnailController _thumbnailController;
    private readonly UiThumbnailProvider _thumbnailProvider;
    protected readonly DesktopController _desktopController;
    protected readonly IDesktopScanController _desktopScanController;
    private readonly ImageListActions _imageListActions;
    private readonly DesktopFormProvider _desktopFormProvider;
    private readonly IDesktopSubFormController _desktopSubFormController;
    private readonly ImageTransfer _imageTransfer = new();
    private readonly Lazy<DesktopCommands> _commands;
    private readonly Sidebar _sidebar;
    private readonly DocumentPanel _documentPanel;
    private readonly DocumentUploadController _documentUploadController;
    private readonly DocumentQueue _documentQueue;
    protected readonly IIconProvider _iconProvider;

    protected readonly ListProvider<Command> _scanMenuCommands = new();
    private readonly ListProvider<Command> _languageMenuCommands = new();
    protected readonly ListProvider<Command> _editWithCommands = new();
    private readonly ContextMenu _contextMenu = new();

    private readonly NotificationArea _notificationArea;
    private readonly DocumentSectionBuilder _sectionBuilder;
    private readonly DocumentEditor _documentEditor;
    protected IListView<UiImage> _listView;
    private readonly ImageListViewBehavior _imageListViewBehavior;
    /// <summary>
    /// What the layout holds in place of the canvas. Which of the two views is inside is decided at
    /// runtime, so it can be swapped without the window being rebuilt.
    /// </summary>
    private readonly CanvasHost _canvasHost = new();
    private bool _canvasIsLanes;
    private ImageListSyncer? _imageListSyncer;

    public DesktopForm(
        Naps2Config config,
        DesktopKeyboardShortcuts keyboardShortcuts,
        NotificationManager notificationManager,
        CultureHelper cultureHelper,
        ColorScheme colorScheme,
        IProfileManager profileManager,
        UiImageList imageList,
        ThumbnailController thumbnailController,
        UiThumbnailProvider thumbnailProvider,
        DesktopController desktopController,
        IDesktopScanController desktopScanController,
        ImageListActions imageListActions,
        ImageListViewBehavior imageListViewBehavior,
        DesktopFormProvider desktopFormProvider,
        IDesktopSubFormController desktopSubFormController,
        Lazy<DesktopCommands> commands,
        Sidebar sidebar,
        DocumentPanel documentPanel,
        IIconProvider iconProvider,
        DocumentUploadController documentUploadController,
        DocumentQueue documentQueue,
        DocumentSectionBuilder sectionBuilder,
        DocumentEditor documentEditor) : base(config)
    {
        Icon = EtoPlatform.Current.IsGtk ? new Icon(1f, Icons.scanner_128.ToEtoImage()) : Icons.favicon.ToEtoIcon();

        _keyboardShortcuts = keyboardShortcuts;
        _notificationManager = notificationManager;
        _cultureHelper = cultureHelper;
        _colorScheme = colorScheme;
        _profileManager = profileManager;
        ImageList = imageList;
        _thumbnailController = thumbnailController;
        _thumbnailProvider = thumbnailProvider;
        _desktopController = desktopController;
        _desktopScanController = desktopScanController;
        _imageListActions = imageListActions;
        _desktopFormProvider = desktopFormProvider;
        _desktopSubFormController = desktopSubFormController;
        _sidebar = sidebar;
        _documentPanel = documentPanel;
        _iconProvider = iconProvider;
        _commands = commands;
        _documentUploadController = documentUploadController;
        _sectionBuilder = sectionBuilder;
        _documentEditor = documentEditor;
        _documentQueue = documentQueue;
        // Documents can be queued while the window is idle, so the button has to react to the queue
        // rather than only to image list changes. So do the section headings: a document that has just
        // been uploaded says so in its heading without a single page having moved.
        _documentQueue.Changed += DocumentQueue_Changed;

        _desktopFormProvider.DesktopForm = this;
        _keyboardShortcuts.Assign(Commands);
        CreateToolbarsAndMenus();
        UpdateScanButton();
        EditWithAppChanged();
        UpdateProfilesToolbar();
        InitLanguageDropdown();

        _imageListViewBehavior = imageListViewBehavior;
        _listView = CreateCanvas();
        _canvasHost.Content = _listView.Control;
        // The collapse state belongs to the app, not to this window, so the subscription is taken back
        // off in OnClosed like the queue's.
        Collapse.Changed += Collapse_Changed;
        // The headings over the pages play the same motion as the document list: one clock, so a new
        // document's marker fades on both at the same moment. Whichever view is showing is repainted.
        var motion = _documentPanel.Motion;
        motion.Frame += (_, _) => _listView.InvalidateSections();
        _documentPanel.DocumentPicked += (_, document) => ScrollToDocument(document.Id);

        // TODO: Fix Eto so that we don't need to set an item here (otherwise the first time we right click nothing happens)
        _contextMenu.Items.Add(Commands.SelectAll);
        _contextMenu.Opening += OpeningContextMenu;
        EtoPlatform.Current.HandleKeyDown(this, _keyboardShortcuts.Perform);

        //
        // Shown += FDesktop_Shown;
        // Closing += FDesktop_Closing;
        // Closed += FDesktop_Closed;
        _thumbnailController.ThumbnailSizeChanged += ThumbnailController_ThumbnailSizeChanged;
        EtoPlatform.Current.AttachDpiDependency(this, scale => _thumbnailController.Oversample = scale);
        ImageList.SelectionChanged += ImageList_SelectionChanged;
        ImageList.ImagesUpdated += ImageList_ImagesUpdated;
        ImageList.ImagesThumbnailInvalidated += ImageList_ImagesThumbnailInvalidated;
        _profileManager.ProfilesUpdated += ProfileManager_ProfilesUpdated;
        _notificationArea = new NotificationArea(_notificationManager, LayoutController);
    }

    /// <summary>
    /// Builds whichever of the two canvas views the setting asks for and connects it to everything that
    /// reacts to it. Everything that belongs to the view rather than to the window is here, so a view
    /// can be thrown away and replaced; what belongs to the window is wired once, in the constructor.
    /// </summary>
    private IListView<UiImage> CreateCanvas()
    {
        _canvasIsLanes = _imageListViewBehavior.Lanes;
        var view = EtoPlatform.Current.CreateListView(_imageListViewBehavior);
        view.Selection = ImageList.Selection;
        view.ItemClicked += ListViewItemClicked;
        view.Drop += ListViewDrop;
        view.SectionClicked += ListViewSectionClicked;
        view.SectionToggled += ListViewSectionToggled;
        view.SelectionChanged += ListViewSelectionChanged;
        var motion = _documentPanel.Motion;
        view.SetSectionMotion(id => (motion.ArriveBar(id), motion.Confirmation(id)));
        view.ImageSize = new Size(_thumbnailController.VisibleSize, _thumbnailController.VisibleSize);
        view.ContextMenu = _contextMenu;
        EtoPlatform.Current.AttachMouseWheelEvent(view.Control, ListViewMouseWheel);
        EtoPlatform.Current.AttachMouseMoveEvent(view.Control, ListViewMouseMove);
        EtoPlatform.Current.HandleKeyDown(view.Control, _keyboardShortcuts.Perform);
        _thumbnailController.ListView = view;
        return view;
    }

    /// <summary>
    /// Replaces the canvas by the other view without touching the rest of the window: the same pages
    /// are selected afterwards and the same pages are in front of the operator, where rebuilding the
    /// window (what a language change does) flickered and came back scrolled to the top.
    /// </summary>
    /// <remarks>
    /// The new view is given what the old one holds -- <see cref="CanvasPages"/>, which is not always the
    /// image list -- and sections over those same pages, so the two cannot disagree about which page a
    /// heading starts at.
    /// </remarks>
    public void SwitchCanvas()
    {
        var old = _listView;
        var (first, last) = old.GetVisibleRange();
        var pages = CanvasPages;
        var view = CreateCanvas();
        view.SetItems(pages);
        view.SetSections(_sectionBuilder.Build(pages));
        _listView = view;
        _canvasHost.Content = view.Control;
        CanvasChanged(view);
        SetThumbnailSpacing(_thumbnailController.VisibleSize, EtoPlatform.Current.GetScaleFactor(this));
        EtoPlatform.Current.AttachDpiDependency(view.Control,
            scale => SetThumbnailSpacing(_thumbnailController.VisibleSize, scale));
        old.ContextMenu = null;
        old.Control.Dispose();
        ScanConsole.App(first >= 0
            ? $"The canvas switched view; page(s) {first + 1} to {last + 1} were on screen and are brought back."
            : "The canvas switched view; there were no pages on screen to bring back.");
        if (first >= 0)
        {
            // Once the host has laid the new view out: the range is only meaningful at its size. The last
            // page first, then the first, so that the first page is the one at the edge.
            Invoker.Current.InvokeDispatch(() =>
            {
                _listView.ScrollTo(Math.Min(last, pages.Count - 1));
                _listView.ScrollTo(Math.Min(first, pages.Count - 1));
            });
        }
    }

    /// <summary>A new canvas view is in place, for the platform to do what only it can.</summary>
    protected virtual void CanvasChanged(IListView<UiImage> view)
    {
    }

    protected override void BuildLayout()
    {
        FormStateController.AutoLayoutSize = false;
        FormStateController.DefaultClientSize = new Size(1210, 600);
        EtoPlatform.Current.AttachDpiDependency(this, _ =>
            MinimumSize = Size.Round(new SizeF(600, 300) * EtoPlatform.Current.GetLayoutScaleFactor(this)));

        LayoutController.RootPadding = 0;

        var pages = L.Overlay(
            // For WinForms, we add 1px of top padding to give us room to draw a border above the listview
            _canvasHost.Padding(top: EtoPlatform.Current.IsWinForms ? 1 : 0),
            L.Column(
                C.Filler(),
                L.Row(
                    GetControlButtons(),
                    C.Filler(),
                    _notificationArea.Content)
            ).Padding(LeonardoTokens.Space.S)
        ).Scale();

        // Pages on the left, documents on the right. The two answer different questions -- what came off
        // the scanner, and what is going to the archive -- and the second one had nowhere to be shown.
        LayoutElement pagesAndDocuments = Config.Get(c => c.HiddenButtons).HasFlag(ToolbarButtons.DocumentPanel)
            ? pages
            : L.RightPanel(
                pages,
                _documentPanel.CreateView(LayoutController)
            ).SizeConfig(
                () => Config.Get(c => c.DocumentPanelWidth),
                width => Config.User.Set(c => c.DocumentPanelWidth, width),
                260);

        LayoutController.Content = L.LeftPanel(
            Config.Get(c => c.HiddenButtons).HasFlag(ToolbarButtons.Sidebar)
                ? C.None()
                : _sidebar.CreateView(this),
            pagesAndDocuments
        ).SizeConfig(
            () => Config.Get(c => c.SidebarWidth),
            width => Config.User.Set(c => c.SidebarWidth, width),
            240);
    }

    private void OpeningContextMenu(object? sender, EventArgs e)
    {
        _contextMenu.Items.Clear();
        if (!EtoPlatform.Current.IsMac)
        {
            // TODO: Can't do this on Mac yet as it disables the menu item indefinitely
            Commands.Paste.Enabled = _imageTransfer.IsInClipboard() || Clipboard.Instance.ContainsImage;
        }
        if (ImageList.Selection.Any())
        {
            // TODO: Is this memory leaking (because of event handlers) when commands are converted to menuitems?
            _contextMenu.Items.AddRange(
            [
                C.ButtonMenuItem(this, Commands.ViewImage),
                new SeparatorMenuItem(),
                C.ButtonMenuItem(this, Commands.SelectAll),
                C.ButtonMenuItem(this, Commands.Copy),
                C.ButtonMenuItem(this, Commands.Paste),
                new SeparatorMenuItem(),
                C.ButtonMenuItem(this, Commands.Undo),
                C.ButtonMenuItem(this, Commands.Redo),
                new SeparatorMenuItem(),
                C.ButtonMenuItem(this, Commands.SplitDocument),
                C.ButtonMenuItem(this, Commands.MergeDocument),
                C.ButtonMenuItem(this, Commands.ToggleCollapse),
                new SeparatorMenuItem(),
                C.ButtonMenuItem(this, Commands.Delete)
            ]);
        }
        else
        {
            _contextMenu.Items.AddRange(
            [
                C.ButtonMenuItem(this, Commands.SelectAll),
                C.ButtonMenuItem(this, Commands.Paste),
                new SeparatorMenuItem(),
                C.ButtonMenuItem(this, Commands.Undo),
                C.ButtonMenuItem(this, Commands.Redo)
            ]);
        }
    }

    /// <summary>
    /// A click on a document's heading takes hold of all of its pages, which is the quickest way to act
    /// on a whole document -- and, through the panel, to bring up what is wrong with it.
    /// </summary>
    private void ListViewSectionClicked(object? sender, int index)
    {
        var pages = CanvasPages;
        var sections = _sectionBuilder.Build(pages);
        if (index < 0 || index >= sections.Count)
        {
            return;
        }
        var section = sections[index];
        ImageList.UpdateSelection(Collapse.ExpandSelection(
            pages.Skip(section.StartIndex).Take(section.Count), ImageList.Images));
    }

    private DocumentCollapse Collapse => _sectionBuilder.Collapse;

    /// <summary>The collapse mark in a heading: folds that document away, or opens it again.</summary>
    private void ListViewSectionToggled(object? sender, int index)
    {
        var sections = _sectionBuilder.Build(CanvasPages);
        if (index < 0 || index >= sections.Count || sections[index].DocumentId is not { } id)
        {
            return;
        }
        var document = _documentQueue.Documents.FirstOrDefault(x => x.Id == id);
        if (document != null)
        {
            SetCollapsed([document], !Collapse.IsCollapsed(document));
        }
    }

    /// <summary>
    /// Collapses or expands documents. A document that holds part of the selection takes the rest of
    /// it on its way down: the tile left on screen stands for the whole document, and a selection the
    /// operator cannot see the extent of is not one they can safely act on.
    /// </summary>
    private void SetCollapsed(IReadOnlyList<ScannedDocument> documents, bool collapsed)
    {
        if (collapsed)
        {
            var selection = ImageList.Selection;
            var whole = documents
                .Select(Collapse.PagesInWindow)
                .Where(pages => pages.Any(selection.Contains))
                .SelectMany(pages => pages)
                .ToHashSet();
            if (whole.Any(x => !selection.Contains(x)))
            {
                ImageList.UpdateSelection(ListSelection.From(
                    ImageList.Images.Where(x => selection.Contains(x) || whole.Contains(x))));
            }
        }
        Collapse.Set(documents, collapsed);
    }

    /// <summary>
    /// Collapses the documents the selection is in, or expands them when all of them already are.
    /// </summary>
    public void ToggleCollapseSelected()
    {
        var documents = Collapse.DocumentsOf(ImageList.Selection).Where(Collapse.CanCollapse).ToList();
        if (documents.Count == 0)
        {
            return;
        }
        var open = documents.Where(x => !Collapse.IsCollapsed(x)).ToList();
        SetCollapsed(open.Count > 0 ? open : documents, open.Count > 0);
    }

    public void CollapseAllDocuments()
    {
        SetCollapsed(_documentQueue.Documents.Where(Collapse.CanCollapse).ToList(), true);
    }

    public void ExpandAllDocuments() => Collapse.ExpandAll();

    private void Collapse_Changed(object? sender, EventArgs e)
    {
        Invoker.Current.Invoke(() =>
        {
            // Collapsing takes pages out of the canvas and expanding puts them back; the canvas hears
            // of either as an ordinary change to its items. The sections follow even when no item
            // moved, because a heading draws whether its document is open.
            _imageListSyncer?.Flush();
            UpdateSections(CanvasPages);
            UpdateToolbar();
        });
    }

    /// <summary>
    /// Opens any collapsed document that holds some of the selected pages but not all of its own. A
    /// page can get into a collapsed document without going through its tile -- Move up and Move down
    /// step into the document next door -- and a selected page that is not on screen must not stay
    /// that way.
    /// </summary>
    private void RevealPartlySelected()
    {
        var partly = Collapse.PartlySelected(ImageList.Selection);
        if (partly.Count > 0)
        {
            Collapse.Set(partly, false);
        }
    }

    private void ApplyListDiffs(ListViewDiffs<UiImage> diffs, IReadOnlyList<UiImage> pages)
    {
        _listView.ApplyDiffs(diffs);
        UpdateSections(pages);
    }

    /// <summary>
    /// The pages the canvas holds, which is not always what the image list holds: while a scan is coming
    /// in the canvas is refreshed on a throttle and trails it by up to a page or two.
    /// </summary>
    /// <remarks>
    /// Everything that addresses the canvas by position belongs on this list. Built from the image list
    /// instead, a section can name a page the canvas has not been given yet -- and that page then gets
    /// no section at all, because there is nothing there to put in one.
    /// </remarks>
    private IReadOnlyList<UiImage> CanvasPages => _imageListSyncer?.CurrentPages ?? ImageList.Images;

    /// <summary>
    /// Groups the pages in the canvas by the document they belong to.
    /// </summary>
    /// <remarks>
    /// Sections address the pages by position, so this has to run after every change to the list -- and
    /// over the very pages the canvas was brought to, never over the image list. The two are a moment
    /// apart whenever a scan is coming in, and a section reaching past the canvas's last page leaves
    /// that page out of every section: on Windows it drops into the list view's own default group,
    /// drawn as though it belonged to no document, while the document list and the archived file have
    /// it all along.
    /// </remarks>
    private void UpdateSections(IReadOnlyList<UiImage> pages)
    {
        _listView.SetSections(_sectionBuilder.Build(pages));
    }

    private void DocumentQueue_Changed(object? sender, EventArgs e)
    {
        Invoker.Current.Invoke(() =>
        {
            UpdateToolbar();
            if (Config.Get(c => c.CollapseArchivedDocuments))
            {
                Collapse.CollapseArchived();
            }
            // The queue changed because a scan has just been split into documents, and the pages those
            // documents are about to head are very likely still waiting on the canvas's throttle. They
            // go in first, so the sections and the pages they address are one and the same list.
            _imageListSyncer?.Flush();
            UpdateSections(CanvasPages);
        });
    }

    private void ImageList_SelectionChanged(object? sender, EventArgs e)
    {
        Invoker.Current.InvokeDispatch(() =>
        {
            RevealPartlySelected();
            UpdateToolbar();
            _listView.Selection = ImageList.Selection;
        });
    }

    private void ImageList_ImagesUpdated(object? sender, ImageListEventArgs e)
    {
        Invoker.Current.InvokeDispatch(() =>
        {
            // After the tracker has said where a moved page belongs now: it runs on the same event,
            // and was subscribed first.
            RevealPartlySelected();
            UpdateToolbar();
        });
    }

    private void ImageList_ImagesThumbnailInvalidated(object? sender, ImageListEventArgs e)
    {
        Invoker.Current.InvokeDispatch(UpdateToolbar);
    }

    private void ProfileManager_ProfilesUpdated(object? sender, EventArgs e)
    {
        UpdateScanButton();
        UpdateProfilesToolbar();
    }

    private void ThumbnailController_ThumbnailSizeChanged(object? sender, EventArgs e)
    {
        SetThumbnailSpacing(_thumbnailController.VisibleSize, EtoPlatform.Current.GetScaleFactor(this));
        UpdateToolbar();
    }

    protected UiImageList ImageList { get; }
    protected DesktopCommands Commands => _commands.Value;

    public void ReassignKeyboardShortcuts()
    {
        _keyboardShortcuts.Assign(Commands);
        UpdateScanButton();
        RecreateToolbarsAndMenus();
    }

    protected virtual void RecreateToolbarsAndMenus() => CreateToolbarsAndMenus();

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        // The canvas is not given the pages a collapsed document hides; see DocumentCollapse.
        _imageListSyncer = new ImageListSyncer(ImageList, ApplyListDiffs, SynchronizationContext.Current!,
            Collapse.IsHidden);
        EtoPlatform.Current.AttachDpiDependency(_listView.Control,
            scale => SetThumbnailSpacing(_thumbnailController.VisibleSize, scale));
        _desktopController.PreInitialize();
    }

    protected override async void OnShown(EventArgs e)
    {
        base.OnShown(e);
        UpdateToolbar();
        await _desktopController.Initialize();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_desktopController.PrepareForClosing(true))
        {
            e.Cancel = true;
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        _desktopController.Cleanup();

        // TODO: Make sure we don't have any remaining memory leaks (toolbars? commands?)
        _thumbnailController.ThumbnailSizeChanged -= ThumbnailController_ThumbnailSizeChanged;
        ImageList.SelectionChanged -= ImageList_SelectionChanged;
        ImageList.ImagesUpdated -= ImageList_ImagesUpdated;
        ImageList.ImagesThumbnailInvalidated -= ImageList_ImagesThumbnailInvalidated;
        _profileManager.ProfilesUpdated -= ProfileManager_ProfilesUpdated;
        _documentQueue.Changed -= DocumentQueue_Changed;
        Collapse.Changed -= Collapse_Changed;
        _notificationArea.Dispose();
        // The panel belongs to this window: its controls die with the window, and a language change
        // builds a second one that must not inherit them. Disposing it here also takes its
        // subscriptions off the queue and the image list, which outlive every window.
        _documentPanel.Dispose();
        _imageListSyncer?.Dispose();
    }

    /// <summary>
    /// Builds the main toolbar in the order of the work it serves: get pages in (scan, import), file
    /// them (upload, save), correct them (image, rotate, move, reorder, document), throw them away.
    /// </summary>
    /// <remarks>
    /// Everything an operator does several times a day is a labelled button; the rest sits behind
    /// "More" (Fluent's CommandBar "See more") so that the row answers "what can I do here" at a
    /// glance and still fits a German label set on a laptop. Nothing was removed: every command keeps
    /// its keyboard shortcut and its HiddenButtons flag, and a command hidden by an administrator is
    /// left out of the menu as well. Language and About moved into the settings dialog, Profiles into
    /// the Scan menu next to the profiles it lists.
    /// </remarks>
    protected virtual void CreateToolbarsAndMenus()
    {
        if (ToolBar == null)
        {
            ToolBar = new ToolBar();
            ConfigureToolbars();
        }
        else
        {
            ToolBar.Items.Clear();
        }

        var hiddenButtons = Config.Get(c => c.HiddenButtons);
        bool Shown(ToolbarButtons button) => !hiddenButtons.HasFlag(button);

        // Get pages in
        if (Shown(ToolbarButtons.Scan))
            CreateToolbarButtonWithMenu(Commands.Scan, DesktopToolbarMenuType.Scan, new MenuProvider()
                .Dynamic(_scanMenuCommands)
                .Separator()
                .Append(Commands.NewProfile)
                .Append(Shown(ToolbarButtons.Profiles) ? Commands.ManageProfiles : null)
                .Separator()
                .Append(Commands.BatchScan)
                .Append(Config.Get(c => c.DisableScannerSharing) ? null : Commands.ScannerSharing));
        if (Shown(ToolbarButtons.Import))
            CreateToolbarButton(Commands.Import);
        CreateToolbarSeparator();

        // File them. Upload first: it is the step ScanMe exists for.
        if (Shown(ToolbarButtons.UploadSharePoint))
            CreateToolbarButton(Commands.UploadDocuments);
        if (Shown(ToolbarButtons.SavePdf))
            CreateToolbarButtonWithMenu(Commands.SavePdf, DesktopToolbarMenuType.SavePdf, new MenuProvider()
                .Append(Commands.SaveAllPdf)
                .Append(Commands.SaveSelectedPdf)
                .Separator()
                .Append(Commands.PdfSettings));
        CreateToolbarSeparator();

        // Correct them
        if (Shown(ToolbarButtons.Image))
            CreateToolbarMenu(Commands.ImageMenu, new MenuProvider()
                .Append(Commands.ViewImage)
                .Separator()
                .Append(Commands.Crop)
                .Append(Commands.BrightCont)
                .Append(Commands.HueSat)
                .Append(Commands.BlackWhite)
                .Append(Commands.Sharpen)
                .Append(Commands.DocumentCorrection)
                .Separator()
                .Append(Commands.Split)
                .Append(Commands.Combine)
                .Separator()
                .Dynamic(_editWithCommands)
                .Append(Commands.EditWithPick)
                .Separator()
                .Append(Commands.ResetImage));
        if (Shown(ToolbarButtons.Rotate))
            CreateToolbarMenu(Commands.RotateMenu, GetRotateMenuProvider());
        if (Shown(ToolbarButtons.Move))
            CreateToolbarStackedButtons(Commands.MoveUp, Commands.MoveDown);
        if (Shown(ToolbarButtons.Reorder))
            CreateToolbarMenu(Commands.ReorderMenu, new MenuProvider()
                .Append(Commands.Interleave)
                .Append(Commands.Deinterleave)
                .Separator()
                .Append(Commands.AltInterleave)
                .Append(Commands.AltDeinterleave)
                .Separator()
                .SubMenu(Commands.ReverseMenu, new MenuProvider()
                    .Append(Commands.ReverseAll)
                    .Append(Commands.ReverseSelected)));
        // Splitting and merging used to live only in the canvas context menu and on two shortcuts,
        // which is where nobody finds the repair for a missed separator sheet.
        if (Shown(ToolbarButtons.DocumentPanel))
            CreateToolbarMenu(Commands.DocumentMenu, new MenuProvider()
                .Append(Commands.SplitDocument)
                .Append(Commands.MergeDocument)
                .Separator()
                .Append(Commands.PreviousDocument)
                .Append(Commands.NextDocument)
                .Separator()
                .Append(Commands.ToggleCollapse)
                .Append(Commands.CollapseAll)
                .Append(Commands.ExpandAll));
        CreateToolbarSeparator();

        // Throw them away
        if (Shown(ToolbarButtons.Delete))
            CreateToolbarButton(Commands.Delete);
        if (Shown(ToolbarButtons.Clear))
            CreateToolbarButton(Commands.ClearAll);

        BeginToolbarUtilityGroup();
        var more = new MenuProvider();
        var moreCount = 0;
        void AddMore(bool shown, Action add)
        {
            if (!shown) return;
            add();
            moreCount++;
        }
        AddMore(Shown(ToolbarButtons.SaveImages), () => more.SubMenu(Commands.SaveImagesMenu, new MenuProvider()
            .Append(Commands.SaveAllImages)
            .Append(Commands.SaveSelectedImages)
            .Separator()
            .Append(Commands.ImageSettings)));
        AddMore(Shown(ToolbarButtons.EmailPdf) && PlatformCompat.System.CanEmail, () => more.SubMenu(
            Commands.EmailPdfMenu, new MenuProvider()
                .Append(Commands.EmailAll)
                .Append(Commands.EmailSelected)
                .Separator()
                .Append(Commands.EmailSettings)
                .Append(Commands.PdfSettings)));
        AddMore(Shown(ToolbarButtons.Print) && PlatformCompat.System.CanPrint, () => more.Append(Commands.Print));
        AddMore(Shown(ToolbarButtons.Ocr), () => more.Append(Commands.Ocr));
        AddMore(Shown(ToolbarButtons.Console), () => more.Separator().Append(Commands.Console));
        if (moreCount > 0)
            CreateToolbarIconMenu(Commands.MoreMenu, more);
        if (Shown(ToolbarButtons.Settings))
            CreateToolbarIconButton(Commands.Settings);
    }

    /// <summary>
    /// Which toolbar menu a submenu of "More" stands in for. SavePdf/SaveImages/EmailPdf can be set to
    /// open their menu instead of acting (SaveButtonDefaultAction), and with Save images and Email PDF
    /// now living in "More", <see cref="ShowToolbarMenu"/> has to open the submenu there instead.
    /// </summary>
    protected DesktopToolbarMenuType? GetSubMenuType(Command command) =>
        command == Commands.SaveImagesMenu ? DesktopToolbarMenuType.SaveImages
        : command == Commands.EmailPdfMenu ? DesktopToolbarMenuType.EmailPdf
        : null;

    public virtual void ShowToolbarMenu(DesktopToolbarMenuType menuType)
    {
    }

    protected MenuProvider GetRotateMenuProvider() =>
        new MenuProvider()
            .Append(Commands.RotateLeft)
            .Append(Commands.RotateRight)
            .Append(Commands.Flip)
            .Append(Commands.Deskew)
            .Append(Commands.CustomRotate);

    /// <summary>The language list for platforms with a menu bar (Mac); Windows offers it in Settings.</summary>
    protected MenuProvider GetLanguageMenuProvider()
    {
        return new MenuProvider().Dynamic(_languageMenuCommands);
    }

    /// <summary>
    /// Switches the UI language by rebuilding this window, as the language menu always did. The
    /// settings dialog calls this once it has closed: the rebuild closes this window, and a modal
    /// child still open on it would go with it.
    /// </summary>
    public void ChangeCulture(string cultureId) => SetCulture(cultureId);

    protected virtual void ConfigureToolbars()
    {
    }

    protected virtual void UpdateProfilesToolbar()
    {
    }

    public virtual void PlaceProfilesToolbar()
    {
    }

    protected virtual void CreateToolbarButton(Command command) => throw new InvalidOperationException();

    protected virtual void CreateToolbarButtonWithMenu(Command command, DesktopToolbarMenuType menuType,
        MenuProvider menu) =>
        throw new InvalidOperationException();

    protected virtual void CreateToolbarMenu(Command command, MenuProvider menu) =>
        throw new InvalidOperationException();

    protected virtual void CreateToolbarStackedButtons(Command command1, Command command2) =>
        throw new InvalidOperationException();

    protected virtual void CreateToolbarSeparator() => throw new InvalidOperationException();

    /// <summary>
    /// A button showing only its icon, with the command's text as tooltip and accessible name: for the
    /// trailing Settings button, which Fluent's CommandBar draws the same way.
    /// </summary>
    protected virtual void CreateToolbarIconButton(Command command) => CreateToolbarButton(command);

    /// <summary>The icon-only counterpart of <see cref="CreateToolbarMenu"/>, for "More".</summary>
    protected virtual void CreateToolbarIconMenu(Command command, MenuProvider menu) =>
        CreateToolbarMenu(command, menu);

    /// <summary>
    /// Marks where the document commands end and the ones about the app itself begin (console,
    /// language, settings, about). Fluent's CommandBar puts that second group at the trailing edge,
    /// which a platform can do by overriding this; the default keeps the separator the group used to
    /// be introduced by.
    /// </summary>
    protected virtual void BeginToolbarUtilityGroup() => CreateToolbarSeparator();

    // TODO: Can we generalize this kind of logic?
    protected SubMenuItem CreateSubMenu(Command menuCommand, MenuProvider menuProvider)
    {
        var menuItem = new SubMenuItem
        {
            Text = menuCommand.MenuText
        };
        EtoPlatform.Current.AttachDpiDependency(this,
            scale => menuItem.Image = ((ActionCommand) menuCommand).GetIconImage(scale));
        menuProvider.Handle(subItems =>
        {
            menuItem.Items.Clear();
            foreach (var subItem in subItems)
            {
                switch (subItem)
                {
                    case MenuProvider.CommandItem { Command: var command }:
                        menuItem.Items.Add(C.ButtonMenuItem(this, (ActionCommand) command));
                        break;
                    case MenuProvider.SeparatorItem:
                        menuItem.Items.Add(new SeparatorMenuItem());
                        break;
                    case MenuProvider.SubMenuItem { Command: var command, MenuProvider: var subMenuProvider }:
                        menuItem.Items.Add(CreateSubMenu(command, subMenuProvider));
                        break;
                }
            }
        });
        return menuItem;
    }

    protected virtual LayoutElement GetControlButtons()
    {
        return L.Row(GetSidebarButton(), GetDocumentPanelButton(), GetZoomButtons(), GetPageNumbersButton());
    }

    private Button? _pageNumbersButton;

    /// <summary>
    /// Page numbers on and off, next to the zoom buttons: both change how the pages are drawn rather
    /// than the pages, and the setting used to be reachable only through the settings dialog -- too far
    /// away for something an operator wants while checking that a stack is complete and puts away again
    /// afterwards. It is the same setting, so the dialog's check box and this button always agree.
    /// </summary>
    protected LayoutElement GetPageNumbersButton()
    {
        if (!PlatformCompat.System.SupportsShowPageNumbers || Config.AppLocked.Has(c => c.ShowPageNumbers))
        {
            // Decided by the administrator; a button that cannot change it would be a dead control.
            return C.None();
        }
        _pageNumbersButton = C.ImageButton(Commands.TogglePageNumbers);
        EtoPlatform.Current.ConfigureZoomButton(_pageNumbersButton, "page_numbers_small");
        _pageNumbersButton.ToolTip = UiStrings.ShowPageNumbers;
        UpdatePageNumbersButton();
        return _pageNumbersButton.AlignTrailing().Padding(left: LeonardoTokens.Space.XS);
    }

    /// <summary>
    /// A checked toggle is drawn as selection: the tint the selected pages have, not the accent fill of
    /// an action.
    /// </summary>
    private void UpdatePageNumbersButton()
    {
        if (_pageNumbersButton == null)
        {
            return;
        }
        bool on = Config.Get(c => c.ShowPageNumbers);
        _pageNumbersButton.BackgroundColor = on ? _colorScheme.HighlightBackgroundColor : _colorScheme.BackgroundColor;
        // A plain button has no checked state for a screen reader to read, so the name carries it.
        EtoPlatform.Current.SetAccessibleName(_pageNumbersButton,
            on ? UiStrings.PageNumbersShown : UiStrings.PageNumbersHidden);
    }

    private Button? _lanesButton;

    /// <summary>
    /// The toggle beside the page-number button that shows each document as one row of pages instead of a
    /// wrapping grid. The same setting as the check box in the settings dialog, so the two always agree.
    /// </summary>
    protected LayoutElement GetLanesButton()
    {
        if (!EtoPlatform.Current.IsWinForms || Config.AppLocked.Has(c => c.ShowDocumentLanes))
        {
            // Only the Windows canvas has the rows view; and a button that cannot change what the
            // administrator decided would be a dead control.
            return C.None();
        }
        _lanesButton = C.ImageButton(Commands.ToggleLanes);
        EtoPlatform.Current.ConfigureZoomButton(_lanesButton, "document_lanes_small");
        _lanesButton.ToolTip = UiStrings.DocumentLanes;
        UpdateLanesButton();
        return _lanesButton.AlignTrailing().Padding(left: LeonardoTokens.Space.XS);
    }

    /// <summary>
    /// Switches the canvas between the wrapping grid and one row per document, in place.
    /// </summary>
    public void ToggleLanes()
    {
        bool on = !Config.Get(c => c.ShowDocumentLanes);
        Config.User.Set(c => c.ShowDocumentLanes, on);
        UpdateLanesButton();
        ScanConsole.App(on
            ? "The canvas now shows each document as one row."
            : "The canvas now wraps the pages of each document into a grid.");
        SwitchCanvas();
    }

    /// <summary>
    /// The setting was changed somewhere else -- the settings dialog, whose check box is the same
    /// setting as the button here.
    /// </summary>
    public void DocumentLanesChanged()
    {
        UpdateLanesButton();
        if (_canvasIsLanes != Config.Get(c => c.ShowDocumentLanes))
        {
            SwitchCanvas();
        }
    }

    private void UpdateLanesButton()
    {
        if (_lanesButton == null)
        {
            return;
        }
        bool on = Config.Get(c => c.ShowDocumentLanes);
        _lanesButton.BackgroundColor = on ? _colorScheme.HighlightBackgroundColor : _colorScheme.BackgroundColor;
        // A plain button has no checked state for a screen reader to read, so the name carries it.
        EtoPlatform.Current.SetAccessibleName(_lanesButton,
            on ? UiStrings.DocumentLanesShown : UiStrings.DocumentLanesHidden);
    }

    public void TogglePageNumbers()
    {
        bool on = !Config.Get(c => c.ShowPageNumbers);
        Config.User.Set(c => c.ShowPageNumbers, on);
        UpdatePageNumbersButton();
        // The list reads the setting every time it draws a page, so repainting is all it takes.
        _listView.Control.Invalidate();
    }

    /// <summary>
    /// The setting was changed somewhere else -- the settings dialog, whose check box is the same
    /// setting as the button here.
    /// </summary>
    public void PageNumbersChanged() => UpdatePageNumbersButton();

    /// <summary>
    /// Steps to the next or the previous document: selects its pages and brings its heading into view.
    /// </summary>
    public void GoToDocument(bool forward)
    {
        var pages = CanvasPages;
        var sections = _sectionBuilder.Build(pages);
        var selection = ImageList.Selection;
        var selected = new List<int>();
        for (int i = 0; i < pages.Count; i++)
        {
            if (selection.Contains(pages[i]))
            {
                selected.Add(i);
            }
        }
        var target = DocumentNavigation.Target(sections, selected, forward);
        if (target == -1)
        {
            // The first document going back or the last one going forward: the step comes to rest
            // there. The view is still brought to it, so the key does something visible when the
            // selection has been scrolled away from.
            if (selected.Count > 0)
            {
                _listView.ScrollTo(forward ? selected.Max() : selected.Min());
            }
            return;
        }
        var section = sections[target];
        ImageList.UpdateSelection(Collapse.ExpandSelection(
            pages.Skip(section.StartIndex).Take(section.Count), ImageList.Images));
        _listView.ScrollTo(section.StartIndex);
    }

    private void ScrollToDocument(Guid documentId)
    {
        var section = _sectionBuilder.Build(CanvasPages).FirstOrDefault(x => x.DocumentId == documentId);
        if (section != null)
        {
            _listView.ScrollTo(section.StartIndex);
        }
    }

    protected LayoutElement GetDocumentPanelButton()
    {
        if (Config.Get(c => c.HiddenButtons).HasFlag(ToolbarButtons.DocumentPanel))
        {
            return C.None();
        }
        var toggle = C.ImageButton(Commands.ToggleDocumentPanel);
        EtoPlatform.Current.ConfigureZoomButton(toggle, "document_small");
        return toggle.AlignTrailing();
    }

    protected LayoutElement GetSidebarButton()
    {
        if (Config.Get(c => c.HiddenButtons).HasFlag(ToolbarButtons.Sidebar))
        {
            return C.None();
        }
        var toggleSidebar = C.ImageButton(Commands.ToggleSidebar);
        EtoPlatform.Current.ConfigureZoomButton(toggleSidebar, "application_side_list_small");
        return toggleSidebar.AlignTrailing();
    }

    protected LayoutElement GetZoomButtons()
    {
        var zoomIn = C.ImageButton(Commands.ZoomIn);
        EtoPlatform.Current.ConfigureZoomButton(zoomIn, "zoom_in_small");
        var zoomOut = C.ImageButton(Commands.ZoomOut);
        EtoPlatform.Current.ConfigureZoomButton(zoomOut, "zoom_out_small");
        return L.Row(zoomOut.AlignTrailing(), zoomIn.AlignTrailing()).Spacing(-1);
    }

    private void InitLanguageDropdown()
    {
        _languageMenuCommands.Value = _cultureHelper.GetAvailableCultures().Select(x =>
            new ActionCommand(() => SetCulture(x.langCode))
            {
                MenuText = x.langName
            }).ToImmutableList<Command>();
    }

    protected virtual void SetCulture(string cultureId)
    {
        // The window is thrown away and built again here, which is the one thing on screen that looks
        // like a crash when it goes wrong; say so, so the console shows which side of it failed.
        ScanConsole.App($"Language set to '{cultureId}'. The window is being rebuilt.");
        _desktopController.Suspend();
        try
        {
            Config.User.Set(c => c.Culture, cultureId);
            _cultureHelper.SetCulturesFromConfig();
            FormStateController.DoSaveFormState();
            var newDesktop = FormFactory.Create<DesktopForm>();
            newDesktop.Show();
            Application.Instance.MainForm = newDesktop;
            Close();
        }
        finally
        {
            _desktopController.Resume();
        }
        // TODO: If we make any other forms non-modal, we will need to refresh them too
    }

    protected virtual void UpdateToolbar()
    {
        // Top-level toolbar items
        Commands.ImageMenu.Enabled =
            Commands.RotateMenu.Enabled = Commands.MoveUp.Enabled = Commands.MoveDown.Enabled =
                Commands.Delete.Enabled = ImageList.Selection.Any();
        Commands.SavePdf.Enabled = Commands.SaveImages.Enabled = Commands.ClearAll.Enabled =
            Commands.ReorderMenu.Enabled =
                Commands.EmailPdf.Enabled = Commands.Print.Enabled = ImageList.Images.Any();
        // Driven by the upload queue rather than the image list: documents stay uploadable even after
        // their pages were cleared from the window.
        Commands.UploadDocuments.Enabled = _documentUploadController.HasPendingDocuments;
        // A disabled upload button has to say why, or "nothing to upload" and "upload is broken" look
        // the same -- and documents held back for a missing identification look like neither.
        Commands.UploadDocuments.Hint = _documentUploadController.HasPendingDocuments ? null
            : _documentUploadController.HasOutstandingDocuments ? UiStrings.UploadWaitingForIdentifierHint
            : UiStrings.UploadNothingPendingHint;
        // Both are about the document the selection sits in, so they are off for a page that is in
        // none, for the first page of a document, and for anything already archived.
        Commands.SplitDocument.Enabled = _documentEditor.CanSplitAt(ImageList.Selection);
        Commands.MergeDocument.Enabled = _documentEditor.CanMergeWithPrevious(ImageList.Selection);
        // Stepping between documents needs documents to step between. Asked of the tracker's sections
        // rather than the queue: a finished document whose pages were cleared has no heading to go to.
        bool hasSections = _sectionBuilder.Build(CanvasPages).Count > 0;
        Commands.PreviousDocument.Enabled = Commands.NextDocument.Enabled = hasSections;
        // One command that says what it will do: collapse while any document in the selection is open.
        var collapsible = Collapse.DocumentsOf(ImageList.Selection).Where(Collapse.CanCollapse).ToList();
        Commands.ToggleCollapse.Enabled = collapsible.Count > 0;
        Commands.ToggleCollapse.Text = collapsible.Count > 0 && collapsible.All(Collapse.IsCollapsed)
            ? UiStrings.ExpandDocument
            : UiStrings.CollapseDocument;
        Commands.CollapseAll.Enabled = Collapse.AnyToCollapse;
        Commands.ExpandAll.Enabled = Collapse.AnyCollapsed;
        Commands.DocumentMenu.Enabled = Commands.SplitDocument.Enabled || Commands.MergeDocument.Enabled ||
                                        hasSections;

        // "All" dropdown items
        Commands.SaveAllPdf.Text = Commands.SaveAllImages.Text = Commands.EmailAll.Text =
            Commands.ReverseAll.Text = string.Format(MiscResources.AllCount, ImageList.Images.Count);
        Commands.SaveAllPdf.Enabled = Commands.SaveAllImages.Enabled = Commands.SaveAll.Enabled =
            Commands.EmailAll.Enabled = Commands.ReverseAll.Enabled = ImageList.Images.Any();

        // "Selected" dropdown items
        Commands.SaveSelectedPdf.Text = Commands.SaveSelectedImages.Text = Commands.EmailSelected.Text =
            Commands.ReverseSelected.Text = string.Format(MiscResources.SelectedCount, ImageList.Selection.Count);
        Commands.SaveSelectedPdf.Enabled = Commands.SaveSelectedImages.Enabled = Commands.SaveSelected.Enabled =
            Commands.EmailSelected.Enabled = Commands.ReverseSelected.Enabled = ImageList.Selection.Any();

        // Other
        Commands.SelectAll.Enabled = ImageList.Images.Any();
        Commands.Undo.Enabled = ImageList.CanUndo;
        Commands.Redo.Enabled = ImageList.CanRedo;
        // TODO: Set undo/redo text here (e.g. "Undo Brightness/Contrast" instead of just "Undo")
        Commands.ZoomIn.Enabled = ImageList.Images.Any() && _thumbnailController.VisibleSize < ThumbnailSizes.MAX_SIZE;
        Commands.ZoomOut.Enabled = ImageList.Images.Any() && _thumbnailController.VisibleSize > ThumbnailSizes.MIN_SIZE;
        Commands.NewProfile.Enabled =
            !(Config.Get(c => c.NoUserProfiles) && _profileManager.Profiles.Any(x => x.IsLocked));
        Commands.Combine.Enabled = ImageList.Images.Count > 1;
    }

    private void UpdateScanButton()
    {
        var defaultProfile = _profileManager.DefaultProfile;
        UpdateTitle(defaultProfile);
        var commandList = _profileManager.Profiles.Select(profile =>
                new ActionCommand(() => _desktopScanController.ScanWithProfile(profile))
                {
                    MenuText = profile.DisplayName.Replace("&", "&&"),
                    IconName = profile == defaultProfile ? "accept_small" : null
                })
            .ToImmutableList<Command>();
        for (int i = 0; i < commandList.Count; i++)
        {
            _keyboardShortcuts.AssignProfileShortcut(i + 1, commandList[i]);
        }
        _scanMenuCommands.Value = commandList;
    }

    public void EditWithAppChanged()
    {
        var appName = Config.Get(c => c.EditWithAppName);
        if (!string.IsNullOrEmpty(appName))
        {
            Commands.EditWithApp.Text = string.Format(UiStrings.EditWithAppName, appName);
            _editWithCommands.Value = ImmutableList.Create((Command) Commands.EditWithApp);
        }
        else
        {
            _editWithCommands.Value = ImmutableList<Command>.Empty;
        }
    }

    protected virtual void UpdateTitle(ScanProfile? defaultProfile)
    {
        // Not a resource string; see AppBranding for why the brand can't come out of UiStrings.
        Title = AppBranding.WindowTitle(defaultProfile?.DisplayName);
    }

    private void ListViewMouseWheel(object? sender, MouseEventArgs e)
    {
        if (e.Modifiers.HasFlag(Keys.Control))
        {
            _thumbnailController.StepSize(e.Delta.Height);
            e.Handled = true;
        }
    }

    private void ListViewMouseMove(object? sender, MouseEventArgs e)
    {
        _notificationManager.StartTimers();
    }

    protected virtual void SetThumbnailSpacing(int thumbnailSize, float scale)
    {
    }

    private void ListViewItemClicked(object? sender, EventArgs e) => _desktopSubFormController.ShowViewerForm();

    private void ListViewSelectionChanged(object? sender, EventArgs e)
    {
        // The tile of a collapsed document stands for all of its pages.
        ImageList.UpdateSelection(Collapse.ExpandSelection(_listView.Selection, ImageList.Images));
        UpdateToolbar();
    }

    private void ListViewDrop(object? sender, DropEventArgs args)
    {
        if (args.CustomData != null)
        {
            var data = _imageTransfer.FromBinaryData(args.CustomData);
            if (data.ProcessId == Process.GetCurrentProcess().Id)
            {
                DragMoveImages(args.Position, args.AnchorIndex);
            }
            else
            {
                _desktopController.ImportDirect(data, false);
            }
        }
        else if (args.FilePaths != null)
        {
            _desktopController.ImportFiles(args.FilePaths);
        }
    }

    private void DragMoveImages(int position, int anchorIndex)
    {
        if (!ImageList.Selection.Any())
        {
            return;
        }
        if (position != -1)
        {
            // The list view counts in what it shows, which is fewer pages than there are once a
            // document is collapsed.
            var canvas = CanvasPages;
            var all = ImageList.Images;
            _imageListActions.MoveTo(
                CanvasProjection.ToInsertIndex(canvas, all, position),
                CanvasProjection.ToItemIndex(canvas, all, anchorIndex));
        }
    }

    public void ToggleSidebar()
    {
        _sidebar.ToggleVisibility();
    }

    public void ToggleDocumentPanel()
    {
        _documentPanel.ToggleVisibility();
    }
}
/// <summary>
/// The panel the canvas sits in. A class of its own rather than a plain <see cref="Panel"/> because the
/// layout engine asks a plain panel for its content's preferred size, and a canvas has none of its own:
/// the native list view's preferred size is its content's, so it claimed more height than the window had
/// and pushed the bottom of every panel off the screen. Asked as a subclass, the host has no preferred
/// size to speak of and is given whatever room the layout has.
/// </summary>
internal sealed class CanvasHost : Panel
{
}
