namespace NAPS2.EtoForms.Notifications;

public class NotificationManager
{
    public NotificationManager(ColorScheme colorScheme, Naps2Config config)
    {
        ColorScheme = colorScheme;
        Config = config;
    }

    public List<NotificationModel> Notifications { get; } = [];

    public ColorScheme ColorScheme { get; }

    public Naps2Config Config { get; }

    public event EventHandler? Updated;

    public event EventHandler? TimersStarting;

    public void Show(NotificationModel notification)
    {
        Invoker.Current.Invoke(() =>
        {
            Notifications.Add(notification);
            Updated?.Invoke(this, EventArgs.Empty);
            DropIfAlreadyFinished(notification);
        });
    }

    /// <summary>
    /// A progress card for an operation that finished before its view existed has nothing left to say, and
    /// nothing else would ever remove it: the view hides itself from <c>Finished</c>, which already fired,
    /// and in its constructor it has no manager yet to hide itself from. Writing a document to a local
    /// folder is quick enough to hit this on every scan, which left a "Saving..." card on screen for good
    /// beside documents that read "Filed locally". Checked after <see cref="Updated"/>, so a view that
    /// subscribed to <c>Finished</c> during it either hears it or is seen to have missed it here.
    /// </summary>
    private void DropIfAlreadyFinished(NotificationModel notification)
    {
        if (notification is ProgressNotification { Op.IsFinished: true } && Notifications.Remove(notification))
        {
            Updated?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>
    /// Shows a notification that stands for itself and for the one of its kind still on screen, which
    /// it replaces. <paramref name="merge"/> is given that earlier notification, or null when there is
    /// none, and returns the one to show.
    /// </summary>
    /// <remarks>
    /// A batch files one document after the other, and a notification per document buried the window:
    /// sixteen "PDF saved" cards are taller than the window, and the column they stand in shares its
    /// row with the zoom buttons, which they pushed off the bottom edge. One card that counts says the
    /// same thing. Done here rather than by the caller so that finding the earlier card and replacing
    /// it happen in one step on the UI thread -- documents finish on background threads.
    /// </remarks>
    public void ShowMerged<T>(Func<T?, T> merge) where T : NotificationModel
    {
        Invoker.Current.Invoke(() =>
        {
            var existing = Notifications.OfType<T>().LastOrDefault();
            var merged = merge(existing);
            if (existing != null)
            {
                Notifications.Remove(existing);
            }
            Notifications.Add(merged);
            Updated?.Invoke(this, EventArgs.Empty);
        });
    }

    public void Hide(NotificationModel notification)
    {
        Invoker.Current.Invoke(() =>
        {
            if (Notifications.Remove(notification))
            {
                Updated?.Invoke(this, EventArgs.Empty);
            }
        });
    }

    public void StartTimers()
    {
        Invoker.Current.Invoke(() => TimersStarting?.Invoke(this, EventArgs.Empty));
    }

    public void InvokeUpdated()
    {
        Invoker.Current.Invoke(() => Updated?.Invoke(this, EventArgs.Empty));
    }
}