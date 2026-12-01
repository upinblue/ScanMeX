#nullable enable
using NAPS2.Sdk.Tests;
using Xunit;

namespace NAPS2.Lib.Tests.Config;

/// <summary>
/// The canvas view (<see cref="CommonConfig.ShowDocumentLanes"/>) is an operator's choice that an
/// administrator can make for them like any other, through the lock in the application config file (an element with <c>mode="override"</c>).
/// The lock needs nothing written for this setting in <c>ConfigSerializer</c> -- the entries there for
/// <c>ShowPageNumbers</c> only convert the pre-XML settings file, which never had this one -- and these
/// tests are what says so.
/// </summary>
public class DocumentLanesConfigTests : ContextualTests
{
    private Naps2Config ConfigWith(string appConfig, string? userConfig = null)
    {
        var appPath = Path.Combine(FolderPath, "appsettings.xml");
        var userPath = Path.Combine(FolderPath, "config.xml");
        File.WriteAllText(appPath, appConfig);
        if (userConfig != null)
        {
            File.WriteAllText(userPath, userConfig);
        }
        return new Naps2Config(appPath, userPath);
    }

    [Fact]
    public void ItIsOffUnlessSomeoneTurnsItOn()
    {
        var config = ConfigWith("<AppConfig><Version>3</Version></AppConfig>");

        Assert.False(config.Get(c => c.ShowDocumentLanes));
        Assert.False(config.AppLocked.Has(c => c.ShowDocumentLanes));
    }

    [Fact]
    public void AnAdministratorCanLockItOn()
    {
        var config = ConfigWith("<AppConfig><Version>3</Version><ShowDocumentLanes mode=\"override\">true</ShowDocumentLanes></AppConfig>",
            "<UserConfig><Version>3</Version><ShowDocumentLanes>false</ShowDocumentLanes></UserConfig>");

        Assert.True(config.AppLocked.Has(c => c.ShowDocumentLanes));
        // The operator's own value loses to the lock.
        Assert.True(config.Get(c => c.ShowDocumentLanes));
    }

    [Fact]
    public void AnAdministratorCanLockItOff()
    {
        var config = ConfigWith("<AppConfig><Version>3</Version><ShowDocumentLanes mode=\"override\">false</ShowDocumentLanes></AppConfig>",
            "<UserConfig><Version>3</Version><ShowDocumentLanes>true</ShowDocumentLanes></UserConfig>");

        Assert.True(config.AppLocked.Has(c => c.ShowDocumentLanes));
        Assert.False(config.Get(c => c.ShowDocumentLanes));
    }

    [Fact]
    public void ADefaultIsNotALockAndTheOperatorMayChangeIt()
    {
        var config = ConfigWith("<AppConfig><Version>3</Version><ShowDocumentLanes mode=\"default\">true</ShowDocumentLanes></AppConfig>");

        Assert.False(config.AppLocked.Has(c => c.ShowDocumentLanes));
        Assert.True(config.Get(c => c.ShowDocumentLanes));

        config.User.Set(c => c.ShowDocumentLanes, false);

        Assert.False(config.Get(c => c.ShowDocumentLanes));
    }
}
