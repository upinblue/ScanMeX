using System.ComponentModel;
using System.Drawing;
using Eto.Forms;
using Eto.WinForms;
using Eto.WinForms.Forms.ToolBar;
using NAPS2.EtoForms.Desktop;
using NAPS2.EtoForms.Layout;
using NAPS2.EtoForms.Notifications;
using NAPS2.EtoForms.Widgets;
using NAPS2.EtoForms.WinForms;
using NAPS2.Platform.Windows;
using NAPS2.PostScan;
using NAPS2.Scan;
using NAPS2.WinForms;
using WF = System.Windows.Forms;

namespace NAPS2.EtoForms.Ui;

public class WinFormsDesktopForm : DesktopForm
{
    private readonly Dictionary<DesktopToolbarMenuType, WF.ToolStripSplitButton> _menuButtons = new();

    /// <summary>
    /// The submenus of "More" that stand in for a toolbar menu (Save images, Email PDF), with the
    /// button that opens "More". See <see cref="ShowToolbarMenu"/>.
    /// </summary>
    private readonly Dictionary<DesktopToolbarMenuType, (WF.ToolStripDropDownItem owner, WF.ToolStripMenuItem item)>
        _subMenus = new();

    /// <summary>
    /// Where the trailing-aligned utility group starts in the item list, or -1 while the leading
    /// group is still being built. See <see cref="AddToolbarItem"/>.
    /// </summary>
    private int _utilityGroupIndex = -1;

    private readonly ToolbarFormatter _toolbarFormatter = new(new StringWrapper());
    private readonly WF.Form _form;
    private WF.ToolStrip _mainToolStrip = null!;
    private WF.ToolStrip _profilesToolStrip = null!;
    private WF.ToolStripContainer _container = null!;

    public WinFormsDesktopForm(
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
        DocumentEditor documentEditor)
        : base(config, keyboardShortcuts, notificationManager, cultureHelper, colorScheme, profileManager, imageList,
            thumbnailController, thumbnailProvider, desktopController, desktopScanController, imageListActions,
            imageListViewBehavior, desktopFormProvider, desktopSubFormController, commands, sidebar, documentPanel, iconProvider,
            documentUploadController, documentQueue, sectionBuilder, documentEditor)
    {
        _form = this.ToNative();
        _form.FormClosing += OnFormClosing;

        CanvasChanged(_listView);

        Load += (_, _) => colorScheme.ColorSchemeChanged += ColorSchemeChanged;
        UnLoad += (_, _) => colorScheme.ColorSchemeChanged -= ColorSchemeChanged;
    }

    private void ColorSchemeChanged(object? sender, EventArgs e)
    {
        // WinForms dark mode is experimental
#pragma warning disable WFO5001
        WF.Application.SetColorMode(_colorScheme.DarkMode ? WF.SystemColorMode.Dark : WF.SystemColorMode.Classic);
#pragma warning restore WFO5001
        Invoker.Current.Invoke(WinFormsHacks.ClearCachedBrushesAndPens);
        Invoker.Current.InvokeDispatch(() =>
        {
            if (WF.Application.OpenForms.Count == 1)
            {
                // Reload the form as WinForms dark mode doesn't dynamically switch everything
                SetCulture(Config.Get(c => c.Culture) ?? "en");
            }
        });
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        // Don't do anything here as we have a separate FormClosing event handler
        // That allows us to check the close reason (which Eto doesn't provide)
    }

    private void OnFormClosing(object? sender, WF.FormClosingEventArgs e)
    {
        if (!_desktopController.PrepareForClosing(e.CloseReason == WF.CloseReason.UserClosing))
        {
            e.Cancel = true;
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        SaveToolStripLocation();
        base.OnClosed(e);
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);

        LoadToolStripLocation();

        NativeCanvas.Focus();
    }

    protected override void OnShown(EventArgs e)
    {
        EtoPlatform.Current.AttachDpiDependency(this,
            scale => _toolbarFormatter.RelayoutToolbar(_mainToolStrip, scale));
        base.OnShown(e);
    }

    protected override LayoutElement GetControlButtons()
    {
        // Disabled buttons don't prevent click events from being sent to the listview below the button, so without this
        // "mouse catcher" control you could e.g. spam click zoom out until it's maxed and then accidentally keep
        // clicking and change the listview selection.
        var mouseCatcher = new WF.Button
        {
            BackColor = Color.White,
            Size = new Size(45, 23),
            FlatStyle = WF.FlatStyle.Flat
        };
        return L.Row(
            GetSidebarButton(),
            GetDocumentPanelButton(),
            L.Overlay(
                L.Row(mouseCatcher.ToEto().AlignTrailing()),
                GetZoomButtons()
            ),
            GetPageNumbersButton(),
            GetLanesButton()
        );
    }

    protected override void CanvasChanged(IListView<UiImage> view)
    {
        var canvas = view is WinFormsListView<UiImage> grid ? (WF.Control) grid.NativeControl : ((WinFormsLanesView<UiImage>) view).NativeControl;
        // TODO: Remove this if https://github.com/picoe/Eto/issues/2601 is fixed
        canvas.KeyDown += (_, e) => OnKeyDown(new KeyEventArgs(e.KeyData.ToEto(), KeyEventType.KeyDown));
        canvas.TabIndex = 7;
        if (canvas is WF.ListView listView)
        {
            listView.BorderStyle = WF.BorderStyle.None;
        }
    }

    private WF.ListView? NativeListView => (_listView as WinFormsListView<UiImage>)?.NativeControl;

    /// <summary>The canvas, whichever of the two views it is.</summary>
    private WF.Control NativeCanvas =>
        (WF.Control?) NativeListView ?? ((WinFormsLanesView<UiImage>) _listView).NativeControl;

    protected override void SetCulture(string cultureId)
    {
        SaveToolStripLocation();
        base.SetCulture(cultureId);
    }

    protected override void CreateToolbarsAndMenus()
    {
        // The item list is rebuilt from scratch here, so the marker from the last pass is stale.
        _utilityGroupIndex = -1;
        _menuButtons.Clear();
        _subMenus.Clear();
        base.CreateToolbarsAndMenus();
    }

    /// <summary>
    /// Fluent's CommandBar puts the commands about the app itself at the trailing edge, away from
    /// the ones that act on the document. No separator is created: the alignment is the separation,
    /// and a separator would be left floating after the last document button.
    /// </summary>
    protected override void BeginToolbarUtilityGroup()
    {
        _utilityGroupIndex = _mainToolStrip.Items.Count;
    }

    private void AddToolbarItem(WF.ToolStripItem item)
    {
        if (_utilityGroupIndex < 0)
        {
            _mainToolStrip.Items.Add(item);
            return;
        }
        item.Alignment = WF.ToolStripItemAlignment.Right;
        // Trailing-aligned items are laid out from the right in list order, so the first one added
        // ends up furthest right. Inserting each at the group's start flips them back into the order
        // they were created in.
        _mainToolStrip.Items.Insert(_utilityGroupIndex, item);
    }

    protected override void RecreateToolbarsAndMenus()
    {
        base.RecreateToolbarsAndMenus();
        _toolbarFormatter.RelayoutToolbar(_mainToolStrip, EtoPlatform.Current.GetScaleFactor(this));
    }

    protected override void ConfigureToolbars()
    {
        _container = new WF.ToolStripContainer();
        _mainToolStrip = ((ToolBarHandler) ToolBar.Handler).Control;
        _profilesToolStrip = new WF.ToolStrip();

        // Tooltips only where an item sets one: the icon-only buttons, and a command saying why it is
        // disabled. AutoToolTip is turned off per item, so labelled buttons don't repeat their label.
        _mainToolStrip.ShowItemToolTips = true;
        _mainToolStrip.TabStop = true;
        EtoPlatform.Current.AttachDpiDependency(this,
            scale => _mainToolStrip.ImageScalingSize = new Size((int) (32 * scale), (int) (32 * scale)));

        _profilesToolStrip.ShowItemToolTips = false;
        _profilesToolStrip.TabStop = true;
        _profilesToolStrip.Location = new Point(0, 1000);
        EtoPlatform.Current.AttachDpiDependency(this,
            scale => _profilesToolStrip.ImageScalingSize = new Size((int) (16 * scale), (int) (16 * scale)));

        foreach (var panel in _container.Controls.OfType<WF.ToolStripPanel>())
        {
            // Allow tabbing through the toolbar for accessibility
            WinFormsHacks.SetControlStyle(panel, WF.ControlStyles.Selectable, true);
        }

        // We defer this to the Load event because otherwise with RTL languages we get a very weird crash (.NET bug not
        // preset with .NET framework). Ideally I could file an issue but it's very hard to get a minimum reproducible
        // test case.
        // See https://github.com/cyanfish/naps2/issues/586
        Load += (_, _) =>
        {
            _container.TopToolStripPanel.Controls.Add(_mainToolStrip);
            _mainToolStrip.ParentChanged += (_, _) =>
            {
                _toolbarFormatter.RelayoutToolbar(_mainToolStrip, EtoPlatform.Current.GetScaleFactor(this));
                LayoutController.Invalidate();
            };
            PlaceProfilesToolbar();
            _profilesToolStrip.ParentChanged += (_, _) => LayoutController.Invalidate();
        };
    }

    public override void PlaceProfilesToolbar()
    {
        if (Config.Get(c => c.ShowProfilesToolbar) && _profilesToolStrip.Parent == null)
        {
            _container.TopToolStripPanel.Controls.Add(_profilesToolStrip);
        }
        if (!Config.Get(c => c.ShowProfilesToolbar) && _profilesToolStrip.Parent != null)
        {
            _profilesToolStrip.Parent.Controls.Remove(_profilesToolStrip);
        }
    }

    protected override void UpdateProfilesToolbar()
    {
        var toolbarItems = _profilesToolStrip.Items;
        var profiles = _profileManager.Profiles;
        var extra = toolbarItems.Count - profiles.Count;
        var missing = profiles.Count - toolbarItems.Count;
        for (int i = 0; i < extra; i++)
        {
            toolbarItems.RemoveAt(toolbarItems.Count - 1);
        }
        for (int i = 0; i < missing; i++)
        {
            var item = new WF.ToolStripButton
            {
                TextImageRelation = WF.TextImageRelation.ImageBeforeText,
                ImageAlign = ContentAlignment.MiddleLeft,
                TextAlign = ContentAlignment.MiddleLeft
            };
            EtoPlatform.Current.AttachDpiDependency(this,
                scale => item.Image = _iconProvider.GetIcon("control_play_blue_small", scale).ToSD());
            item.Click += (_, _) => _desktopScanController.ScanWithProfile((ScanProfile) item.Tag!);
            toolbarItems.Add(item);
        }
        for (int i = 0; i < profiles.Count; i++)
        {
            var profile = profiles[i];
            var item = toolbarItems[i];
            item.Tag = profile;
            var text = profile.DisplayName.Replace("&", "&&");
            if (item.Text != text)
            {
                item.Text = text;
            }
        }
    }

    protected override void BuildLayout()
    {
        base.BuildLayout();

        var wfContent = LayoutController.Container.ToNative();
        wfContent.Dock = WF.DockStyle.Fill;
        var etoContainer = _container.ToEto();
        Content = etoContainer;
        _container.ContentPanel.Controls.Add(wfContent);

        DrawContentBorders();
    }

    private void DrawContentBorders()
    {
        var pen = new Pen(_colorScheme.SeparatorColor.ToSD());

        var splitter = ((LayoutLeftPanel) LayoutController.Content!).Splitter;
        var panel1 = (WF.Panel) splitter.Panel1.ToNative();
        var panel2 = (WF.Panel) splitter.Panel2.ToNative();
        var split = (WF.SplitContainer) splitter.ToNative();
        // Draw horizontal lines at the top of the content (below the toolbar) and a vertical line at the sidebar split point
        // TODO: Improve this for when the toolbars are in non-standard positions (i.e. not the top)
        // TODO: Consider if it's worth widening the border for high-dpi
        panel1.Paint += (_, args) =>
        {
            args.Graphics.DrawLine(pen, panel1.Left, panel1.Top, panel1.Right, panel1.Top);
        };
        split.Paint += (_, args) =>
        {
            args.Graphics.DrawLine(pen, split.Left, split.Top, split.Right, split.Top);
            args.Graphics.DrawLine(pen, splitter.Position + 2, split.Top, splitter.Position + 2, split.Bottom);
        };
        panel2.Paint += (_, args) =>
        {
            args.Graphics.DrawLine(pen, panel2.Left, panel2.Top, panel2.Right, panel2.Top);
        };
    }

    protected override void SetThumbnailSpacing(int thumbnailSize, float scale)
    {
        const int MIN_PADDING = 6;
        const int MAX_PADDING = 66;
        // Linearly scale the padding with the thumbnail size
        int padding = MIN_PADDING + (MAX_PADDING - MIN_PADDING) * (thumbnailSize - ThumbnailSizes.MIN_SIZE) /
            (ThumbnailSizes.MAX_SIZE - ThumbnailSizes.MIN_SIZE);
        int hSpacing = thumbnailSize + padding;
        int vSpacing = thumbnailSize + padding * 2;
        if (NativeListView == null)
        {
            // The lanes view spaces its own pages.
            return;
        }
        WinFormsHacks.SetListSpacing(NativeListView,
            (int) Math.Round(hSpacing * scale),
            (int) Math.Round(vSpacing * scale));
    }

    protected override void CreateToolbarButton(Command command)
    {
        var item = new WF.ToolStripButton
        {
            TextImageRelation = WF.TextImageRelation.ImageAboveText
        };
        ApplyCommand(item, command);
        AddToolbarItem(item);
    }

    protected override void CreateToolbarIconButton(Command command)
    {
        var item = new WF.ToolStripButton { DisplayStyle = WF.ToolStripItemDisplayStyle.Image };
        ApplyCommand(item, command, iconOnly: true);
        AddToolbarItem(item);
    }

    protected override void CreateToolbarIconMenu(Command command, MenuProvider menu)
    {
        var item = new WF.ToolStripDropDownButton
        {
            DisplayStyle = WF.ToolStripItemDisplayStyle.Image,
            ShowDropDownArrow = false
        };
        ApplyCommand(item, command, iconOnly: true);
        AddToolbarItem(item);
        menu.Handle(subItems => SetUpMenu(item, subItems));
    }

    protected override void CreateToolbarButtonWithMenu(Command command, DesktopToolbarMenuType menuType,
        MenuProvider menu)
    {
        var item = new WF.ToolStripSplitButton
        {
            TextImageRelation = WF.TextImageRelation.ImageAboveText
        };
        EtoPlatform.Current.AttachDpiDependency(this, scale => item.DropDownButtonWidth = (int) (scale * 15));
        ApplyCommand(item, command);
        AddToolbarItem(item);
        menu.Handle(subItems => SetUpMenu(item, subItems));
        _menuButtons[menuType] = item;
    }

    private void SetUpMenu(WF.ToolStripDropDownItem item, List<MenuProvider.Item> subItems)
    {
        // Pop-up windows are not rounded by the system, so a drop-down would otherwise keep square
        // corners while the window it belongs to has round ones. The handle is recreated each time
        // the menu opens, hence Opened rather than a one-off at construction.
        item.DropDown.Opened -= RoundDropDown;
        item.DropDown.Opened += RoundDropDown;

        item.DropDownItems.Clear();
        foreach (var subItem in subItems)
        {
            switch (subItem)
            {
                case MenuProvider.SeparatorItem:
                    item.DropDownItems.Add(new WF.ToolStripSeparator());
                    break;
                case MenuProvider.CommandItem commandSubItem:
                    item.DropDownItems.Add(ApplyCommand(new WF.ToolStripMenuItem
                    {
                        ImageScaling = WF.ToolStripItemImageScaling.None
                    }, commandSubItem.Command));
                    break;
                case MenuProvider.SubMenuItem subMenuSubItem:
                    var subMenu = new WF.ToolStripMenuItem { ImageScaling = WF.ToolStripItemImageScaling.None };
                    ApplyCommand(subMenu, subMenuSubItem.Command);
                    if (GetSubMenuType(subMenuSubItem.Command) is { } subMenuType)
                    {
                        _subMenus[subMenuType] = (item, subMenu);
                    }
                    // TODO: If submenus are dynamic this will memory leak or something
                    subMenuSubItem.MenuProvider.Handle(subSubItems => SetUpMenu(subMenu, subSubItems));
                    item.DropDownItems.Add(subMenu);
                    break;
            }
        }
    }

    private static void RoundDropDown(object? sender, EventArgs e)
    {
        if (sender is WF.ToolStripDropDown { IsHandleCreated: true } dropDown)
        {
            DwmWindowStyle.UseSmallRoundedCorners(dropDown.Handle);
        }
    }

    protected override void CreateToolbarMenu(Command command, MenuProvider menu)
    {
        var item = new WF.ToolStripDropDownButton
        {
            TextImageRelation = WF.TextImageRelation.ImageAboveText,
            ShowDropDownArrow = false
        };
        ApplyCommand(item, command);
        AddToolbarItem(item);
        menu.Handle(subItems => SetUpMenu(item, subItems));
    }

    protected override void CreateToolbarStackedButtons(Command command1, Command command2)
    {
        var item = new ToolStripDoubleButton
        {
            FirstText = command1.ToolBarText,
            SecondText = command2.ToolBarText
        };
        item.AccessibleName = string.Join(" ", command1.ToolBarText, command2.ToolBarText);
        EtoPlatform.Current.AttachDpiDependency(this, scale =>
        {
            item.FirstImage = ((ActionCommand) command1).GetIconImage(scale).ToSD();
            item.SecondImage = ((ActionCommand) command2).GetIconImage(scale).ToSD();
        });
        command1.EnabledChanged += (_, _) => item.Enabled = command1.Enabled;
        item.FirstClick += (_, _) => command1.Execute();
        item.SecondClick += (_, _) => command2.Execute();
        AddToolbarItem(item);
    }

    private WF.ToolStripItem ApplyCommand(WF.ToolStripItem item, Command command, bool iconOnly = false)
    {
        void SetItemText() => item.Text = item is WF.ToolStripMenuItem ? command.MenuText : command.ToolBarText;
        void SetToolTip()
        {
            var hint = (command as ActionCommand)?.Hint;
            item.ToolTipText = hint ?? (iconOnly ? command.ToolBarText : null);
        }
        EtoPlatform.Current.AttachDpiDependency(this,
            scale => item.Image = GetItemIcon(item, (ActionCommand) command, scale));
        SetItemText();
        item.AutoToolTip = false;
        if (iconOnly)
        {
            // The text stays set -- it carries the Alt access key -- but only the icon is drawn, so
            // the accessible name and the tooltip are what name the button.
            item.AccessibleName = command.ToolBarText;
        }
        SetToolTip();
        if (command is ActionCommand actionCommand)
        {
            actionCommand.TextChanged += (_, _) =>
            {
                SetItemText();
                SetToolTip();
            };
            actionCommand.HintChanged += (_, _) => SetToolTip();
        }
        // TODO: We want a better way of determining which keyboard shortcuts are worth showing
        // Ideally we could show them all, but it can be really distracting. So only showing F2/F3 etc. right now.
        if (item is WF.ToolStripMenuItem menuItem && !command.Shortcut.ToString().Contains(","))
        {
            var swfKeys = command.Shortcut.ToSWF();
            if (WF.ToolStripManager.IsValidShortcut(swfKeys))
            {
                menuItem.ShortcutKeys = swfKeys;
            }
        }
        command.EnabledChanged += (_, _) => item.Enabled = command.Enabled;
        if (item is WF.ToolStripSplitButton button)
        {
            button.ButtonClick += (_, _) => command.Execute();
        }
        else
        {
            item.Click += (_, _) => command.Execute();
        }
        return item;
    }

    protected override void CreateToolbarSeparator()
    {
        AddToolbarItem(new WF.ToolStripSeparator());
    }

    public override void ShowToolbarMenu(DesktopToolbarMenuType menuType)
    {
        if (_menuButtons.Get(menuType) is { } button)
        {
            button.ShowDropDown();
        }
        else if (_subMenus.TryGetValue(menuType, out var subMenu))
        {
            // Save images and Email PDF live in "More" now; asking for their menu opens it there.
            subMenu.owner.ShowDropDown();
            subMenu.item.ShowDropDown();
        }
        else
        {
            // The button is hidden (HiddenButtons) and so is its menu. Saying nothing here is how a
            // keyboard shortcut ends up doing nothing at all.
            Log.Info($"No toolbar menu for {menuType} to show; its button is hidden.");
        }
    }

    /// <summary>
    /// A toolbar button gets the command's own icon. A menu item gets the 16px variant: a command
    /// that is a button elsewhere carries its 32px name (Print, OCR, Console in "More"), and drawn
    /// at that size in a menu it makes its row twice as tall as the rest.
    /// </summary>
    private static Image? GetItemIcon(WF.ToolStripItem item, ActionCommand command, float scale)
    {
        if (item is WF.ToolStripMenuItem && command.IconName is { } name && !name.EndsWith("_small"))
        {
            return EtoPlatform.Current.IconProvider.GetIcon(name + "_small", scale)?.ToSD();
        }
        return command.GetIconImage(scale)?.ToSD();
    }

    private void SaveToolStripLocation()
    {
        Config.User.Set(c => c.DesktopToolStripDock, _mainToolStrip.Parent!.Dock.ToConfig());
        Config.User.Set(c => c.ProfilesToolStripDock, _profilesToolStrip.Parent?.Dock.ToConfig() ?? DockStyle.Top);
    }

    private void LoadToolStripLocation()
    {
        SetDock(_mainToolStrip, Config.Get(c => c.DesktopToolStripDock));
        if (_profilesToolStrip.Parent != null)
        {
            SetDock(_profilesToolStrip, Config.Get(c => c.ProfilesToolStripDock));
        }
    }

    private void SetDock(WF.ToolStrip toolStrip, DockStyle dock)
    {
        var wfDock = dock.ToWinForms();
        var panel = _container.Controls.OfType<WF.ToolStripPanel>().FirstOrDefault(x => x.Dock == wfDock);
        if (panel != null)
        {
            toolStrip.Parent = panel;
        }
        toolStrip.Parent!.TabStop = true;
    }
}