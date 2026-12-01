using System.Drawing.Imaging;
using System.Globalization;
using Eto.Drawing;
using Eto.Forms;
using Eto.WinForms;
using Eto.WinForms.Forms;
using Eto.WinForms.Forms.Controls;
using Eto.WinForms.Forms.Menu;
using Eto.WinForms.Forms.ToolBar;
using NAPS2.EtoForms.Layout;
using NAPS2.EtoForms.Widgets;
using NAPS2.Images.Gdi;
using NAPS2.Platform.Windows;
using NAPS2.WinForms;
using SD = System.Drawing;
using WF = System.Windows.Forms;

namespace NAPS2.EtoForms.WinForms;

public class WinFormsEtoPlatform : EtoPlatform
{
    private static readonly Size MinImageOnlyButtonSize = new(20, 20);
    private static readonly Size MinImageButtonSize = new(75, 32);
    private const int IMAGE_PADDING = 5;

    public override bool IsWinForms => true;

    public override IIconProvider IconProvider { get; } = new DefaultIconProvider();
    public override IDarkModeProvider DarkModeProvider { get; } = new WinFormsDarkModeProvider();

    public override Application CreateApplicationCore()
    {
        WF.Application.EnableVisualStyles();
        WF.Application.SetCompatibleTextRenderingDefault(false);
        WF.Application.SetHighDpiMode(WF.HighDpiMode.PerMonitorV2);
        // WinForms dark mode is experimental
#pragma warning disable WFO5001
        WF.Application.SetColorMode(ColorScheme.DarkMode ? WF.SystemColorMode.Dark : WF.SystemColorMode.Classic);
#pragma warning restore WFO5001

        // Draws toolbars and menus in the Windows 11 style. It reads the colour scheme on every
        // paint, so a theme change is picked up without replacing the renderer.
        WF.ToolStripManager.Renderer = new FluentToolStripRenderer(ColorScheme);

        return new Application(Eto.Platforms.WinForms);
    }

    public override IListView<T> CreateListView<T>(ListViewBehavior<T> behavior) =>
        behavior.Lanes ? new WinFormsLanesView<T>(behavior) : new WinFormsListView<T>(behavior);

    public override void ConfigureImageButton(Button button, ButtonFlags flags)
    {
        ConfigureImageButtonCore(button, flags);
        if (flags.HasFlag(ButtonFlags.Accent))
        {
            // Applied last: the layout paths above set BackColor to the window colour, which is
            // exactly what an accent button must not have.
            ApplyAccentStyle(button);
        }
    }

    /// <summary>
    /// Fluent's accent button: filled, borderless and rounded, for the one primary action.
    /// </summary>
    private void ApplyAccentStyle(Button button)
    {
        var native = (WF.Button) button.ToNative();
        native.FlatStyle = WF.FlatStyle.Flat;
        native.UseVisualStyleBackColor = false;
        native.FlatAppearance.BorderSize = 0;
        native.BackColor = ColorScheme.AccentColor.ToSD();
        native.ForeColor = ColorScheme.AccentForegroundColor.ToSD();
        native.FlatAppearance.MouseOverBackColor = ColorScheme.AccentHoverColor.ToSD();
        native.FlatAppearance.MouseDownBackColor = ColorScheme.AccentPressedColor.ToSD();

        // WinForms buttons have square corners, so the rounding is done by clipping the control to a
        // rounded path. The region has to be rebuilt whenever the control is resized -- Eto's layout
        // assigns the size after this runs -- and whenever the DPI changes the radius.
        float radius = FluentShapes.CONTROL_CORNER_RADIUS;
        void ApplyRegion()
        {
            if (native.Width <= 0 || native.Height <= 0)
            {
                return;
            }
            var bounds = new SD.Rectangle(0, 0, native.Width, native.Height);
            using var path = FluentShapes.RoundedRect(bounds, radius);
            native.Region?.Dispose();
            native.Region = new SD.Region(path);
        }
        AttachDpiDependency(button, scale =>
        {
            radius = FluentShapes.CONTROL_CORNER_RADIUS * scale;
            ApplyRegion();
        });
        native.Resize += (_, _) => ApplyRegion();
        ApplyRegion();
    }

    private void ConfigureImageButtonCore(Button button, ButtonFlags flags)
    {
        if (string.IsNullOrEmpty(button.Text))
        {
            AttachDpiDependency(button, scale => button.MinimumSize = Size.Round(MinImageOnlyButtonSize * scale));
            var native = (WF.Button) button.ToNative();
            native.TextImageRelation = WF.TextImageRelation.Overlay;
            native.ImageAlign = SD.ContentAlignment.MiddleCenter;
            native.FlatStyle = WF.FlatStyle.Flat;
            native.BackColor = ColorScheme.BackgroundColor.ToSD();
            return;
        }

        bool largeText = flags.HasFlag(ButtonFlags.LargeText);
        bool largeIcon = flags.HasFlag(ButtonFlags.LargeIcon);
        AttachDpiDependency(button, scale => button.MinimumSize = Size.Round(MinImageButtonSize * scale));
        if (button.ImagePosition == ButtonImagePosition.Left)
        {
            var native = (WF.Button) button.ToNative()!;
            native.TextImageRelation = largeText ? WF.TextImageRelation.ImageBeforeText : WF.TextImageRelation.Overlay;
            native.ImageAlign = SD.ContentAlignment.MiddleLeft;
            native.TextAlign = largeText ? SD.ContentAlignment.MiddleLeft : SD.ContentAlignment.MiddleRight;
            native.FlatStyle = WF.FlatStyle.Flat;
            native.BackColor = ColorScheme.BackgroundColor.ToSD();

            if (largeText)
            {
                native.Text = @"  " + native.Text;
            }

            var imageWidth = largeIcon ? 32 : 16;
            native.AutoSize = false;

            AttachDpiDependency(button, scale =>
            {
                var textWidth = WF.TextRenderer.MeasureText(native.Text, native.Font).Width;
                int p = (int) Math.Round(IMAGE_PADDING * scale);
                if (largeText)
                {
                    native.Padding = native.Padding with { Left = p, Right = p };
                }
                else
                {
                    var widthWithoutRightPadding = p + textWidth + (int) Math.Round((imageWidth + 15) * scale);
                    var width = Math.Max(widthWithoutRightPadding + p,
                        (int) Math.Round(ButtonHandler.DefaultMinimumSize.Width * scale));
                    button.Width = width;
                    var rightPadding = p + (width - widthWithoutRightPadding - p) / 2;
                    native.Padding = native.Padding with { Left = p, Right = rightPadding };
                }
            });
        }
    }

    public override void SetAccessibleName(Control control, string name)
    {
        control.ToNative().AccessibleName = name;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool SystemParametersInfo(uint action, uint param, out bool value, uint winIni);

    private const uint SPI_GETCLIENTAREAANIMATION = 0x1042;

    /// <summary>
    /// "Animation effects" in Windows Settings. Read each time rather than cached: it is a cheap call, and
    /// the setting can change while the app runs.
    /// </summary>
    public override bool AnimationsEnabled =>
        !SystemParametersInfo(SPI_GETCLIENTAREAANIMATION, 0, out var enabled, 0) || enabled;

    public override void SetRowMarker(GridView grid, Func<int, float> opacity)
    {
        var native = (WF.DataGridView) grid.ToNative();
        float scale = 1f;
        // The bar gets a column of its own: the row header, narrowed to the bar plus a gap. The cell
        // draws its image at the left edge whatever its padding says, so a bar painted over the row
        // landed on the status icon.
        native.RowHeadersVisible = true;
        native.RowHeadersWidthSizeMode = WF.DataGridViewRowHeadersWidthSizeMode.DisableResizing;
        native.RowHeadersBorderStyle = WF.DataGridViewHeaderBorderStyle.None;
        AttachDpiDependency(grid, s =>
        {
            scale = s;
            native.RowHeadersWidth = Math.Max(4, (int) Math.Round((3 + LeonardoTokens.Space.XS) * s));
        });
        // The header's own drawing (a raised cell with a selection triangle) is replaced by the surface.
        native.CellPainting += (_, e) =>
        {
            if (e.ColumnIndex != -1 || e.RowIndex < 0 || e.Graphics == null) return;
            using (var background = new SD.SolidBrush(native.BackgroundColor))
            {
                e.Graphics.FillRectangle(background, e.CellBounds);
            }
            e.Handled = true;
        };
        native.RowPostPaint += (_, e) =>
        {
            var value = opacity(e.RowIndex);
            if (value <= 0) return;
            int width = Math.Max(2, (int) Math.Round(3 * scale));
            int inset = (int) Math.Round(LeonardoTokens.Space.XS * scale);
            var bar = new SD.Rectangle(e.RowBounds.Left, e.RowBounds.Top + inset,
                width, Math.Max(1, e.RowBounds.Height - 2 * inset));
            var oldSmoothing = e.Graphics.SmoothingMode;
            e.Graphics.SmoothingMode = SD.Drawing2D.SmoothingMode.AntiAlias;
            using (var path = FluentShapes.RoundedRect(bar, width / 2f))
            using (var brush = new SD.SolidBrush(SD.Color.FromArgb((int) (Math.Clamp(value, 0, 1) * 255),
                       ColorScheme.AccentColor.ToSD())))
            {
                e.Graphics.FillPath(brush, path);
            }
            e.Graphics.SmoothingMode = oldSmoothing;
        };
    }

    public override void Announce(Control control, string message)
    {
        var native = control.ToNative();
        if (native.IsHandleCreated)
        {
            native.AccessibilityObject.RaiseAutomationNotification(
                WF.Automation.AutomationNotificationKind.ItemAdded,
                WF.Automation.AutomationNotificationProcessing.All, message);
        }
    }

    public override void ConfigureDonateButton(Button button)
    {
        var native = (WF.Button) button.ToNative();
        native.FlatStyle = WF.FlatStyle.Flat;
        native.FlatAppearance.BorderColor = Color.FromRgb(0xfbad5f).ToSD();
        native.FlatAppearance.BorderSize = 2;
    }

    public override Bitmap ToBitmap(IMemoryImage image)
    {
        var gdiImage = (GdiImage) image;
        var bitmap = (SD.Bitmap) gdiImage.Bitmap.Clone();
        return bitmap.ToEto();
    }

    public override IMemoryImage FromBitmap(Bitmap bitmap)
    {
        return new GdiImage((SD.Bitmap) bitmap.ToSD());
    }

    public override IMemoryImage DrawHourglass(IMemoryImage image)
    {
        var bitmap = new System.Drawing.Bitmap(image.Width, image.Height);
        using (var g = SD.Graphics.FromImage(bitmap))
        {
            var attrs = new ImageAttributes();
            attrs.SetColorMatrix(new ColorMatrix
            {
                Matrix33 = 0.3f
            });
            g.DrawImage(image.AsBitmap(),
                new SD.Rectangle(0, 0, bitmap.Width, bitmap.Height),
                0,
                0,
                image.Width,
                image.Height,
                SD.GraphicsUnit.Pixel,
                attrs);
            using var hourglass = new SD.Bitmap(new MemoryStream(Icons.hourglass_grey));
            g.DrawImage(hourglass, new SD.Rectangle((bitmap.Width - 32) / 2, (bitmap.Height - 32) / 2, 32, 32));
        }
        image.Dispose();
        return new GdiImage(bitmap);
    }

    public override void SetFrame(Control container, Control control, Point location, Size size, bool inOverlay)
    {
        var native = control.ToNative();
        var x = location.X;
        var y = location.Y;
        if (CultureInfo.CurrentCulture.TextInfo.IsRightToLeft)
        {
            x = container.ToNative().Width - x - size.Width;
        }
        native.Location = new SD.Point(x, y);
        native.AutoSize = false;
        native.Size = new SD.Size(size.Width, size.Height);
        if (inOverlay)
        {
            native.BringToFront();
        }
    }

    public override SizeF GetPreferredSize(Control control, SizeF availableSpace)
    {
        if (control.GetType() == typeof(Panel))
        {
            var content = ((Panel) control).Content;
            if (content != null)
            {
                return GetPreferredSize(content, availableSpace);
            }
        }
        var native = control.ToNative();
        if (control.GetType() == typeof(Slider))
        {
            var size = (SizeF) native.PreferredSize.ToEto();
            // Work around a WinForms bug where the preferred size of a Slider/WF.TrackBar is based on the primary
            // screen DPI, not the DPI of the screen it's actually on
            var scaleDelta = (native.FindForm()!.DeviceDpi / 96f) / (Screen.PrimaryScreen.RealDPI / 72f);
            size *= scaleDelta;
            // We also want to correct for the idea that sliders should be fully scalable in orthogonal directions
            // depending on the orientation
            return ((Slider) control).Orientation == Orientation.Horizontal
                ? new SizeF(size.Height * scaleDelta, size.Height * scaleDelta)
                : new SizeF(size.Width * scaleDelta, size.Width * scaleDelta);
        }
        var preferredSize = SizeF.Max(
            base.GetPreferredSize(control, availableSpace),
            native.PreferredSize.ToEto());
        if (control.GetType() == typeof(DropDown) && control.Height > 0)
        {
            // Work around a WinForms bug where the preferred height of a DropDown is incorrect
            preferredSize.Height = control.Height;
        }
        return preferredSize;
    }

    public override SizeF GetWrappedSize(Control control, int defaultWidth)
    {
        if (control.ControlObject is WF.Label label)
        {
            return WF.TextRenderer.MeasureText(label.Text, label.Font, new SD.Size(defaultWidth, int.MaxValue),
                WF.TextFormatFlags.WordBreak).ToEto();
        }
        return base.GetWrappedSize(control, defaultWidth);
    }

    public override Size GetClientSize(Window window, bool excludeToolbars = false)
    {
        var size = window.ToNative().ClientSize.ToEto();
        if (excludeToolbars && window.Content is { ControlObject: WF.ToolStripContainer container })
        {
            var top = container.TopToolStripPanel.Controls.Cast<WF.ToolStrip>();
            var bottom = container.BottomToolStripPanel.Controls.Cast<WF.ToolStrip>();
            var left = container.LeftToolStripPanel.Controls.Cast<WF.ToolStrip>();
            var right = container.RightToolStripPanel.Controls.Cast<WF.ToolStrip>();
            size -= new Size(
                left.Concat(right).Sum(x => x.Width),
                top.Concat(bottom).Sum(x => x.Height));
        }
        else if (excludeToolbars && window.ToolBar is { ControlObject: ToolStripEx toolStripEx })
        {
            size.Height -= toolStripEx.Height;
        }
        return size;
    }

    public override void SetClientSize(Window window, Size clientSize)
    {
        window.ToNative().ClientSize = clientSize.ToSD();
        if (window is IFormBase { FormStateController.Loaded: false } form)
        {
            Invoker.Current.InvokeDispatch(() => form.LayoutController.Invalidate());
        }
    }

    public override Control CreateContainer()
    {
        return new WF.Panel().ToEto();
    }

    public override void AddToContainer(Control container, Control control, bool inOverlay)
    {
        if (control.ToNative() is WF.TextBox textBox)
        {
            // WinForms textboxes behave weirdly when resized during load and can push text offscreen. This fixes that.
            control.Load += (_, _) =>
            {
                textBox.Select(0, 0);
                textBox.ScrollToCaret();
            };
        }
        container.ToNative().Controls.Add(control.ToNative());
    }

    public override void RemoveFromContainer(Control container, Control control)
    {
        container.ToNative().Controls.Remove(control.ToNative());
    }

    public override void InitForm(Window window)
    {
        var form = window.ToNative();

        bool isRtl = CultureInfo.CurrentCulture.TextInfo.IsRightToLeft;
        form.RightToLeft = isRtl ? WF.RightToLeft.Yes : WF.RightToLeft.No;
        form.RightToLeftLayout = isRtl;

        form.DpiChanged += (_, _) => (window as IFormBase)?.LayoutController.Invalidate();

        // Set background color to scheme to reduce classic gray
        form.BackColor = ColorScheme.BackgroundColor.ToSD();

        ApplyWindowStyle(form);
    }

    /// <summary>
    /// Applies the Windows 11 frame once the window has a handle. Touching Form.Handle directly
    /// would force the handle to be created early, so this waits for HandleCreated instead.
    /// </summary>
    private void ApplyWindowStyle(WF.Form form)
    {
        void Apply()
        {
            DwmWindowStyle.UseDarkTitleBar(form.Handle, ColorScheme.DarkMode);
            DwmWindowStyle.UseRoundedCorners(form.Handle);
        }
        if (form.IsHandleCreated)
        {
            Apply();
        }
        else
        {
            form.HandleCreated += (_, _) => Apply();
        }
    }

    public override float GetScaleFactor(Window window)
    {
        var form = window.ToNative();
        return form.DeviceDpi / 96f;
    }

    public override bool ScaleLayout => true;

    public override void SetImageSize(ButtonMenuItem menuItem, int size)
    {
        var handler = (ButtonMenuItemHandler) menuItem.Handler;
        handler.ImageSize = size;
    }

    public override void SetImageSize(ToolItem menuItem, int size)
    {
        if (menuItem.Handler is ButtonToolItemHandler buttonHandler)
        {
            buttonHandler.ImageSize = size;
        }
        if (menuItem.Handler is DropDownToolItemHandler dropDownHandler)
        {
            dropDownHandler.ImageSize = size;
        }
    }

    public override void ConfigureZoomButton(Button button, string icon)
    {
        AttachDpiDependency(button, scale =>
        {
            button.Size = new Size((int) (25 * scale), (int) (25 * scale));
            button.Image = IconProvider.GetIcon(icon, scale);
        });
        var wfButton = (WF.Button) button.ToNative();
        wfButton.AccessibleName = button.Text;
        wfButton.Text = "";
        wfButton.BackColor = ColorScheme.BackgroundColor.ToSD();
        wfButton.FlatStyle = WF.FlatStyle.Flat;
    }

    private void AttachDpiDependency(WF.Control control, Action<float> callback)
    {
        void DpiChanged(object? sender, EventArgs eventArgs)
        {
            // A control taken out of a right-to-left window gets a new handle on its way out: its
            // inherited RightToLeft changes, and WinForms recreates the handle for that -- with no parent,
            // so in no form and at no scale. Asking for the form's scale then killed the app whenever the
            // layout removed a drawn control in Hebrew. It is given its scale when it is in a window
            // again, because going back in recreates the handle once more.
            if (control.FindForm() is not { } form)
            {
                return;
            }
            callback(GetScaleFactor(form.ToEtoWindow()));
        }
        void Register()
        {
            if (control is WF.Form form)
            {
                form.DpiChanged += DpiChanged;
            }
            else
            {
                control.DpiChangedAfterParent += DpiChanged;
            }
            DpiChanged(null, EventArgs.Empty);
        }
        void Unregister()
        {
            if (control is WF.Form form)
            {
                form.DpiChanged -= DpiChanged;
            }
            else
            {
                control.DpiChangedAfterParent -= DpiChanged;
            }
        }

        if (control.IsHandleCreated)
        {
            Register();
        }
        else
        {
            control.HandleCreated += (_, _) => Register();
        }
        control.HandleDestroyed += (_, _) => Unregister();
    }

    public override void AttachDpiDependency(Control control, Action<float> callback) =>
        AttachDpiDependency(control.ToNative(), callback);

    public override void SetClipboardImage(Clipboard clipboard, ProcessedImage processedImage, IMemoryImage memoryImage)
    {
        // We also add the JPEG/PNG format to the clipboard as some applications care about the actual format
        // https://github.com/cyanfish/naps2/issues/264
        var jpegOrPng = ImageExportHelper.SaveSmallestFormatToMemoryStream(memoryImage,
            processedImage.Metadata.Lossless, -1, out var fileFormat);
        var handler = (ClipboardHandler) clipboard.Handler;
        // Note this only updates the DataObject, it doesn't set the clipboard, that's done below
        handler.Control.SetData(fileFormat == ImageFileFormat.Jpeg ? "JFIF" : "PNG", jpegOrPng);

        if (memoryImage.PixelFormat is ImagePixelFormat.BW1 or ImagePixelFormat.Gray8)
        {
            // Storing 1bit/8bit images to the clipboard doesn't work, so we copy to 24bit if needed
            using var memoryImage2 = memoryImage.CopyWithPixelFormat(ImagePixelFormat.RGB24);
            handler.Control.SetImage(memoryImage2.AsBitmap());
        }
        else
        {
            handler.Control.SetImage(memoryImage.AsBitmap());
        }
        WF.Clipboard.SetDataObject(handler.Control, true);
    }

    public override void ConfigureDropDown(DropDown dropDown, bool scale)
    {
        ((WF.ComboBox) dropDown.ControlObject).DrawMode = WF.DrawMode.Normal;
    }

    public override void ShowIcon(Dialog dialog)
    {
        ((WF.Form) dialog.ControlObject).ShowIcon = true;
    }

    public override void ConfigureEllipsis(Label label)
    {
        var handler = (LabelHandler) label.Handler;
        handler.Control.AutoEllipsis = true;
    }

    public override Bitmap? ExtractAssociatedIcon(string exePath)
    {
        return SD.Icon.ExtractAssociatedIcon(exePath)?.ToBitmap().ToEto();
    }

    public override void HandleKeyDown(Control control, Func<Keys, bool> handle)
    {
        control.ToNative().KeyDown += (_, args) => args.Handled = handle(args.KeyData.ToEto());
    }

    public override void AttachMouseWheelEvent(Control control, EventHandler<MouseEventArgs> eventHandler)
    {
        if (control is Scrollable scrollable)
        {
            var content = scrollable.Content;
            var border = scrollable.Border;
            var wfControl = new ScrollableWithMouseWheelEvents((ScrollableHandler) scrollable.Handler, eventHandler);
            ((ScrollableHandler) control.Handler).Control = wfControl;
            scrollable.Content = content;
            scrollable.Border = border;
        }
        else
        {
            var wfControl = control.ToNative();
            wfControl.MouseWheel += (sender, e) => eventHandler(sender, e.ToEto(wfControl));
        }
    }

    public override void AttachMouseMoveEvent(Control control, EventHandler<MouseEventArgs> eventHandler)
    {
        var wfControl = control.ToNative();
        wfControl.MouseMove += (sender, e) => eventHandler(sender, e.ToEto(wfControl));
    }

    private class ScrollableWithMouseWheelEvents : ScrollableHandler.CustomScrollable
    {
        private readonly EventHandler<MouseEventArgs> _mouseWheelHandler;

        public ScrollableWithMouseWheelEvents(ScrollableHandler handler, EventHandler<MouseEventArgs> mouseWheelHandler)
        {
            _mouseWheelHandler = mouseWheelHandler;

            // TODO: Fix this in Eto so we don't need a custom class
            Handler = handler;
            Size = SD.Size.Empty;
            MinimumSize = SD.Size.Empty;
            BorderStyle = WF.BorderStyle.Fixed3D;
            AutoScroll = true;
            AutoSize = true;
            AutoSizeMode = WF.AutoSizeMode.GrowAndShrink;
            VerticalScroll.SmallChange = 5;
            VerticalScroll.LargeChange = 10;
            HorizontalScroll.SmallChange = 5;
            HorizontalScroll.LargeChange = 10;
            Controls.Add(handler.ContainerContentControl);
        }

        protected override void OnMouseWheel(WF.MouseEventArgs e)
        {
            var etoArgs = e.ToEto(this);
            _mouseWheelHandler.Invoke(this, etoArgs);
            if (e is WF.HandledMouseEventArgs handledArgs)
            {
                handledArgs.Handled |= etoArgs.Handled;
            }
            if (!etoArgs.Handled)
            {
                base.OnMouseWheel(e);
            }
        }
    }
}