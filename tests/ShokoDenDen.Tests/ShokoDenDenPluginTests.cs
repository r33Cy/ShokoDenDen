using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Shoko.Abstractions.Plugin;
using ShokoDenDen.Configuration;
using ShokoDenDen.Discord;
using ShokoDenDen.Services;

namespace ShokoDenDen.Tests;

public class ShokoDenDenPluginTests
{
    [Fact]
    public void ActivatorCreateInstance_CreatesPluginWithValidIdentity()
    {
        var instance = Activator.CreateInstance(typeof(ShokoDenDenPlugin));

        var plugin = Assert.IsAssignableFrom<IPlugin<ShokoDenDenConfiguration>>(instance);
        Assert.Equal(new Guid("7e4c8d1b-3f5a-4b92-8e61-2d0a9f3c5b74"), plugin.ID);
        Assert.Equal("ShokoDenDen", plugin.Name);
        Assert.False(string.IsNullOrWhiteSpace(plugin.Description));
    }

    [Fact]
    public void Plugin_ImplementsServiceRegistration()
    {
        Assert.True(typeof(IPluginServiceRegistration).IsAssignableFrom(typeof(ShokoDenDenPlugin)));
    }

    [Fact]
    public void RegisterServices_RegistersEventSubscriberServiceAsHostedService()
    {
        var services = new ServiceCollection();

        ShokoDenDenPlugin.RegisterServices(services, null!);

        Assert.Contains(services, descriptor =>
            descriptor.ServiceType == typeof(IHostedService) &&
            descriptor.ImplementationType == typeof(EventSubscriberService));
    }

    [Fact]
    public void RegisterServices_RegistersDiscordWebhookClient()
    {
        var services = new ServiceCollection();

        ShokoDenDenPlugin.RegisterServices(services, null!);

        Assert.Contains(services, descriptor => descriptor.ServiceType == typeof(DiscordWebhookClient));
        Assert.Contains(services, descriptor => descriptor.ServiceType == typeof(IHttpClientFactory));
    }
}
