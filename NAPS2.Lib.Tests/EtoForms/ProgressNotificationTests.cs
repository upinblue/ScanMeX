using NAPS2.EtoForms.Notifications;
using NAPS2.Operation;
using NSubstitute;
using Xunit;

namespace NAPS2.Lib.Tests.EtoForms;

/// <summary>
/// A progress card that is shown for an operation that has already finished must not stay on screen.
/// </summary>
public class ProgressNotificationTests
{
    private static NotificationManager CreateManager() => new(null!, null!);

    private static IOperation Operation(bool finished)
    {
        var op = Substitute.For<IOperation>();
        op.IsFinished.Returns(finished);
        return op;
    }

    [Fact]
    public void AnOperationThatFinishedBeforeItsCardWasShown_LeavesNoCard()
    {
        var manager = CreateManager();

        manager.Show(new ProgressNotification(new StubOperationProgress(), Operation(finished: true)));

        Assert.Empty(manager.Notifications);
    }

    [Fact]
    public void ARunningOperation_KeepsItsCard()
    {
        var manager = CreateManager();

        manager.Show(new ProgressNotification(new StubOperationProgress(), Operation(finished: false)));

        Assert.Single(manager.Notifications);
    }

    [Fact]
    public void TheViewsAreToldTheCardIsGone()
    {
        var manager = CreateManager();
        var snapshots = new List<int>();
        manager.Updated += (_, _) => snapshots.Add(manager.Notifications.Count);

        manager.Show(new ProgressNotification(new StubOperationProgress(), Operation(finished: true)));

        // Once with the card, so a view that subscribed gets to build and unsubscribe it, and once without.
        Assert.Equal([1, 0], snapshots);
    }

    [Fact]
    public void OtherNotifications_AreNotAffected()
    {
        var manager = CreateManager();

        manager.Show(new MessageNotification("done", "", NotificationSeverity.Neutral));

        Assert.Single(manager.Notifications);
    }
}
