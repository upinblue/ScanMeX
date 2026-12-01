namespace NAPS2.EtoForms.Notifications;

public class SaveNotificationView : LinkNotificationView
{
    public SaveNotificationView(SaveNotification model)
        : base(model, model.Title, LinkLabel(model), model.Path, Path.GetDirectoryName(model.Path))
    {
        _opensFolder = StandsForSeveralFiles(model);
        HideTimeout = HIDE_SHORT;
    }

    private readonly bool _opensFolder;

    private static bool StandsForSeveralFiles(SaveNotification model) =>
        model is PdfSavedNotification { Count: > 1 } && Path.GetDirectoryName(model.Path) != null;

    /// <summary>
    /// One file is named and opened. A card that stands for several names the folder instead: the last
    /// file written is an arbitrary one of them, and the folder is where all of them are.
    /// </summary>
    private static string LinkLabel(SaveNotification model) =>
        StandsForSeveralFiles(model)
            ? Path.GetFileName(Path.GetDirectoryName(model.Path)!.TrimEnd(Path.DirectorySeparatorChar))
            : Path.GetFileName(model.Path);

    protected override void LinkClick()
    {
        if (_opensFolder)
        {
            OpenFolder();
        }
        else
        {
            base.LinkClick();
        }
    }
}