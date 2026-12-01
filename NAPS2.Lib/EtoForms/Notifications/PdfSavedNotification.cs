namespace NAPS2.EtoForms.Notifications;

/// <summary>
/// "PDF saved", for one file or for a run of them: each further file saved while the card is still on
/// screen is counted into it instead of getting a card of its own.
/// </summary>
public class PdfSavedNotification : SaveNotification
{
    private PdfSavedNotification(string title, string path, int count) : base(title, path)
    {
        Count = count;
    }

    /// <summary>How many files the card stands for.</summary>
    public int Count { get; }

    /// <summary>
    /// The card to show for a file that has just been saved, given the one still on screen (or null).
    /// </summary>
    public static PdfSavedNotification Merge(PdfSavedNotification? existing, string path)
    {
        if (existing == null)
        {
            return new PdfSavedNotification(MiscResources.PdfSaved, path, 1);
        }
        var count = existing.Count + 1;
        return new PdfSavedNotification(string.Format(UiStrings.PdfsSavedCount, count), path, count);
    }
}
