using Eto.Drawing;
using Eto.Forms;
using NAPS2.EtoForms.Layout;
using NAPS2.Scan;

namespace NAPS2.EtoForms.Ui;

/// <summary>
/// The About dialog: what this program is, who publishes it, and what it is built on.
/// </summary>
/// <remarks>
/// It reads as up in blue's product, and credits NAPS2 as the work it is derived from. Both halves are
/// deliberate. It used to show upstream's flatbed-scanner illustration, credit FatCow for icons the app
/// stopped using, and print a copyright line assembled from <c>UiStrings.CopyrightFormat</c> -- a key
/// that exists in 46 inherited translation files, 44 of which still name the NAPS2 Contributors, so the
/// dialog attributed the copyright to the wrong party in every language but English and German.
///
/// The upstream credit is not politeness: ScanMe is a GPL fork, and the licence's condition for
/// distributing it is that the original authors' notices are kept intact. This dialog and the LICENSE
/// files are where they are kept, and the licence line plus the source offer are what a recipient needs
/// in order to exercise the rights the GPL gives them.
///
/// Every label here is <c>NoWrap</c> -- the layout engine does not wrap a label without an explicit
/// <c>DynamicWrap</c> and <c>MaxWidth</c>, so the lines are broken by hand and each one has to stay
/// short enough to survive the German translation.
/// </remarks>
public class AboutForm : EtoDialogBase
{
    private readonly CheckBox _enableDebugLogging = C.CheckBox(UiStrings.EnableDebugLogging);

    public AboutForm(Naps2Config config, ScanningContext scanningContext)
        : base(config)
    {
        Title = UiStrings.AboutFormTitle;
        IconName = "information_small";

        _enableDebugLogging.Checked = config.Get(c => c.EnableDebugLogging);
        _enableDebugLogging.CheckedChanged += (_, _) =>
        {
            config.User.Set(c => c.EnableDebugLogging, _enableDebugLogging.IsChecked());
            NLogConfig.EnvDebugLogging = _enableDebugLogging.IsChecked();
            scanningContext.WorkerFactory?.RecreateSpareWorkers();
        };
    }

    /// <summary>The wordmark's width: as wide as the product icon above it, and above Leonardo's
    /// minimum of 120 px, below which the short form "uib" would have to be used instead.</summary>
    private const int WORDMARK_WIDTH = 128;

    /// <summary>
    /// The up in blue wordmark, under the product icon: the dialog says who publishes ScanMe, and until
    /// now it said so in a line of text only.
    /// </summary>
    /// <remarks>
    /// The three files are Leonardo's own, unchanged, and are only ever scaled as a whole -- the logo is
    /// never redrawn, recoloured or tinted, which is why it does not go through the icon provider.
    /// Which one is shown follows the combinations Leonardo allows: brand on a light surface, white on
    /// a dark one, and in a contrast theme white or depth, whichever the system's background leaves
    /// readable. The clear space the logo asks for (about 6 % of its width) is the spacing around it.
    /// </remarks>
    private Control CreateWordmark()
    {
        var scheme = EtoPlatform.Current.ColorScheme;
        var background = scheme.BackgroundColor;
        var onDark = background.ToHSB().B < 0.5f;
        var data = scheme.HighContrast
            ? (onDark ? Icons.upinblue_wordmark_white : Icons.upinblue_wordmark_depth)
            : (onDark ? Icons.upinblue_wordmark_white : Icons.upinblue_wordmark);

        var view = new ImageView();
        EtoPlatform.Current.SetAccessibleName(view, AppBranding.Company);
        EtoPlatform.Current.AttachDpiDependency(this, scale =>
        {
            using var source = new Bitmap(data);
            int width = (int) Math.Round(WORDMARK_WIDTH * scale);
            int height = (int) Math.Round(width * (source.Height / (double) source.Width));
            var scaled = new Bitmap(width, height, PixelFormat.Format32bppRgba);
            using (var graphics = new Graphics(scaled))
            {
                graphics.Clear(Colors.Transparent);
                graphics.ImageInterpolation = ImageInterpolation.High;
                graphics.DrawImage(source, 0, 0, width, height);
            }
            view.Image = scaled;
        });
        return view;
    }

    protected override void BuildLayout()
    {
        FormStateController.Resizable = false;
        FormStateController.RestoreFormState = false;

        LayoutController.DefaultSpacing = 2;
        LayoutController.Content = L.Row(
            L.Column(
                new ImageView { Image = Icons.scanme_128.ToEtoImage() },
                CreateWordmark().Padding(top: LeonardoTokens.Space.M),
                C.Filler()
            ).Padding(right: 12),
            L.Column(
                C.Subtitle(AppBranding.Name),
                C.NoWrap(string.Format(MiscResources.Version, AssemblyHelper.Version)),
                C.UrlLink(AppBranding.HomepageUrl),
                C.TextSpace(),
                C.NoWrap(AppBranding.Copyright),
                C.Secondary(UiStrings.AboutLicense),
                C.Secondary(UiStrings.AboutSourceAvailable),
                C.TextSpace(),
                C.Secondary(string.Format(
                    UiStrings.AboutBasedOnFormat, AppBranding.UpstreamName, AppBranding.UpstreamCopyright)),
                C.UrlLink(AppBranding.UpstreamUrl),
                C.Secondary(string.Format(UiStrings.AboutIconsFormat, AppBranding.IconsName)),
                C.TextSpace(),
                L.Row(
                    L.Column(
                        C.Filler(),
                        Config.AppLocked.Has(c => c.EnableDebugLogging)
                            ? C.None()
                            : _enableDebugLogging
                    ).Scale(),
                    L.Column(
                        C.Filler(),
                        C.DialogButton(this, UiStrings.OK, true, true)
                    ).Padding(left: 20)
                )
            )
        );
    }
}
