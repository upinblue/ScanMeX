using NAPS2.PostScan;

namespace NAPS2.EtoForms.Desktop;

/// <summary>
/// The one line that says what the batch is doing right now: which document is being worked on, where
/// it is in the list, and which step it is in.
/// </summary>
/// <remarks>
/// After the last page left the scanner there used to be nothing that answered "what is it doing, and
/// how much is left?". Each document had a progress notification of its own that came and went, and
/// the document list said "Working..." for whichever one it was. This reads the answer off the queue,
/// which already holds it: the position of the document being worked on is how far the batch has got.
///
/// A sentence rather than a bar on purpose. How long a document takes depends on its size and on the
/// archive behind it, so a bar over the number of documents would promise an even pace it cannot keep;
/// "document 4 of 16" is exact, and the upload's own notification still shows the progress of the step.
///
/// Pure -- documents in, a sentence out -- so the wording can be pinned down without a window.
/// </remarks>
public static class DocumentBatchStatus
{
    /// <summary>
    /// The sentence for the document list, or null while nothing is being worked on.
    /// </summary>
    public static string? Describe(IReadOnlyList<ScannedDocument> documents)
    {
        for (int i = 0; i < documents.Count; i++)
        {
            var document = documents[i];
            if (document.Status != DocumentStatus.Working)
            {
                continue;
            }
            // The first one in list order. Documents are advanced one after the other, so there is
            // normally only one; when a second scan overlaps an upload still running, the earlier
            // document is the one the operator has been waiting on longer.
            var name = DocumentInspector.ResolveName(document) ?? UiStrings.DocumentNameMissingShort;
            var format = document.Activity switch
            {
                DocumentActivity.Writing => UiStrings.BatchWriting,
                DocumentActivity.UploadingToSharePoint => UiStrings.BatchSharePoint,
                DocumentActivity.UploadingToSap => UiStrings.BatchSap,
                _ => UiStrings.BatchWorking
            };
            return string.Format(format, i + 1, documents.Count, name);
        }
        return null;
    }
}
