#nullable enable
using NAPS2.EtoForms.Notifications;
using Xunit;

namespace NAPS2.Lib.Tests.PostScan;

/// <summary>
/// One card for a run of documents instead of one card each. A batch of sixteen used to leave sixteen
/// "PDF saved" cards, taller than the window, which pushed the zoom buttons they share a row with off
/// its bottom edge. What needs pinning down is what the one card says: how many, and where they went --
/// and that it stops naming a place the moment that would be wrong for some of them.
/// </summary>
public class MergedNotificationTests
{
    [Fact]
    public void TheFirstSavedFileIsNamedAsBefore()
    {
        var card = PdfSavedNotification.Merge(null, @"C:\Scans\4711.pdf");

        Assert.Equal(1, card.Count);
        Assert.Equal(MiscResources.PdfSaved, card.Title);
        Assert.Equal(@"C:\Scans\4711.pdf", card.Path);
    }

    [Fact]
    public void FurtherSavedFilesAreCountedIntoTheSameCard()
    {
        var card = PdfSavedNotification.Merge(null, @"C:\Scans\4711.pdf");
        card = PdfSavedNotification.Merge(card, @"C:\Scans\4712.pdf");
        card = PdfSavedNotification.Merge(card, @"C:\Scans\4713.pdf");

        Assert.Equal(3, card.Count);
        Assert.Equal(string.Format(UiStrings.PdfsSavedCount, 3), card.Title);
        // The most recent file: its folder is what the card links to.
        Assert.Equal(@"C:\Scans\4713.pdf", card.Path);
    }

    [Fact]
    public void TheFirstUploadedDocumentIsNamedAsBefore()
    {
        var card = UploadedNotification.Merge(null, "4711.pdf", "SharePoint");

        Assert.Equal(string.Format(UiStrings.UploadNotificationSucceeded, "SharePoint"), card.Title);
        Assert.Equal("4711.pdf", card.Detail);
        Assert.Equal(NotificationSeverity.Success, card.Severity);
    }

    [Fact]
    public void FurtherUploadsToTheSamePlaceAreCountedAndStillSayWhere()
    {
        var card = UploadedNotification.Merge(null, "4711.pdf", "SharePoint");
        card = UploadedNotification.Merge(card, "4712.pdf", "SharePoint");

        Assert.Equal(2, card.Count);
        Assert.Equal(string.Format(UiStrings.UploadNotificationSucceededCount, 2, "SharePoint"), card.Title);
        Assert.Equal(string.Format(UiStrings.UploadNotificationLatest, "4712.pdf"), card.Detail);
    }

    [Fact]
    public void UploadsToDifferentPlacesStopNamingOne()
    {
        // Two profiles in one sitting. "3 documents uploaded to SharePoint" would be wrong for the one
        // that went to SAP, and nothing afterwards would show it.
        var card = UploadedNotification.Merge(null, "4711.pdf", "SharePoint");
        card = UploadedNotification.Merge(card, "4712.pdf", "SAP ArchiveLink");
        Assert.Equal(string.Format(UiStrings.UploadNotificationSucceededMixed, 2), card.Title);

        // And it stays that way: a third one to SharePoint does not make the card name SharePoint again.
        card = UploadedNotification.Merge(card, "4713.pdf", "SharePoint");
        Assert.Equal(string.Format(UiStrings.UploadNotificationSucceededMixed, 3), card.Title);
    }
}
