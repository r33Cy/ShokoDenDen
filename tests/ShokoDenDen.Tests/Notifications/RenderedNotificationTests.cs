using ShokoDenDen.Notifications;

namespace ShokoDenDen.Tests.Notifications;

public class RenderedNotificationTests
{
    [Theory]
    [InlineData("  Target Bot  ", "Global Bot", "Target Bot")]
    [InlineData("", "  Global Bot  ", "Global Bot")]
    [InlineData("   ", "Global Bot", "Global Bot")]
    [InlineData(null, "Global Bot", "Global Bot")]
    [InlineData(null, null, "ShokoDenDen")]
    [InlineData("   ", "   ", "ShokoDenDen")]
    [InlineData("", "", "ShokoDenDen")]
    public void ResolveAuthorName_AppliesTargetGlobalThenDefaultFallback(
        string? targetInstanceName,
        string? globalInstanceName,
        string expected)
    {
        var resolved = RenderedNotification.ResolveAuthorName(targetInstanceName, globalInstanceName);

        Assert.Equal(expected, resolved);
    }

    [Fact]
    public void RenderedNotification_DefaultsOptionalCollectionsToEmpty()
    {
        var notification = new RenderedNotification
        {
            EventType = "ReleaseSaved",
            Title = "Episode Matched",
        };

        Assert.Empty(notification.Fields);
        Assert.Empty(notification.Tokens);
        Assert.Null(notification.PosterImage);
        Assert.Null(notification.BackdropImage);
    }
}
