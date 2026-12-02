using System.ComponentModel.DataAnnotations;
using System.Reflection;
using Shoko.Abstractions.Config;

namespace ShokoDenDen.Tests;

public class ShokoDenDenConfigurationTests
{
    [Fact]
    public void NewInstance_HasNoiseFreeDefaults()
    {
        var config = new ShokoDenDenConfiguration();

        Assert.Null(config.DiscordWebhookUrl);
        Assert.NotNull(config.EnabledEvents);
        Assert.True(config.EnabledEvents.ReleaseSaved);
        Assert.True(config.EnabledEvents.MappingFailed);
        Assert.False(config.EnabledEvents.VideoFileDetected);
        Assert.False(config.EnabledEvents.VideoFileHashed);
        Assert.False(config.EnabledEvents.VideoFileRelocated);
        Assert.False(config.EnabledEvents.VideoFileDeleted);
        Assert.False(config.EnabledEvents.SeriesAdded);
    }

    [Fact]
    public void Configuration_ImplementsRequiredInterfacesAndDisplayName()
    {
        var type = typeof(ShokoDenDenConfiguration);

        Assert.True(type.IsPublic);
        Assert.True(typeof(IPluginConfiguration).IsAssignableFrom(type));
        Assert.True(typeof(IVisibleConfiguration).IsAssignableFrom(type));

        var display = type.GetCustomAttribute<DisplayAttribute>();
        Assert.NotNull(display);
        Assert.Equal("ShokoDenDen", display.Name);
    }

    [Fact]
    public void DiscordWebhookUrl_IsMaskedAsPasswordAndNotRequired()
    {
        var property = typeof(ShokoDenDenConfiguration).GetProperty(nameof(ShokoDenDenConfiguration.DiscordWebhookUrl));
        Assert.NotNull(property);

        var dataType = property.GetCustomAttribute<DataTypeAttribute>();
        Assert.NotNull(dataType);
        Assert.Equal(DataType.Password, dataType.DataType);

        Assert.Null(property.GetCustomAttribute<RequiredAttribute>());
    }
}
