namespace NAPS2.EtoForms.Notifications;

/// <summary>
/// "Uploaded", for one document or for a run of them. Only for uploads that worked: a failed one keeps
/// a card of its own, because each of those is a document someone has to do something about.
/// </summary>
public class UploadedNotification : MessageNotification
{
    private UploadedNotification(string title, string detail, int count, string? targets)
        : base(title, detail, NotificationSeverity.Success)
    {
        Count = count;
        Targets = targets;
    }

    /// <summary>How many documents the card stands for.</summary>
    public int Count { get; }

    /// <summary>
    /// Where they went, as long as all of them went to the same place; null once they did not.
    /// </summary>
    public string? Targets { get; }

    /// <summary>
    /// The card to show for a document that has just been uploaded, given the one still on screen (or
    /// null).
    /// </summary>
    public static UploadedNotification Merge(UploadedNotification? existing, string fileName, string targets)
    {
        if (existing == null)
        {
            return new UploadedNotification(
                string.Format(UiStrings.UploadNotificationSucceeded, targets), fileName, 1, targets);
        }
        var count = existing.Count + 1;
        // Two profiles can upload to different places in one sitting. Naming one of the two as where
        // "3 documents" went would be wrong for some of them, so the place is left out instead.
        var same = existing.Targets == targets;
        var title = same
            ? string.Format(UiStrings.UploadNotificationSucceededCount, count, targets)
            : string.Format(UiStrings.UploadNotificationSucceededMixed, count);
        return new UploadedNotification(title, string.Format(UiStrings.UploadNotificationLatest, fileName),
            count, same ? targets : null);
    }
}
