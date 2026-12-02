using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Shoko.Abstractions.Metadata.Services;
using Shoko.Abstractions.Plugin;
using Shoko.Abstractions.Web.Services;
using ShokoDenDen.Configuration;
using ShokoDenDen.Discord;
using ShokoDenDen.Services;
using ShokoDenDen.Templates;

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
    public void Plugin_EmbedsThumbnailAndIconResource()
    {
        IPlugin plugin = new ShokoDenDenPlugin();

        Assert.Equal("ShokoDenDen.assets.logo.png", plugin.EmbeddedThumbnailResourceName);
        Assert.Equal("ShokoDenDen.assets.logo.png", plugin.EmbeddedIconResourceName);

        using var stream = typeof(ShokoDenDenPlugin).Assembly
            .GetManifestResourceStream(plugin.EmbeddedThumbnailResourceName!);
        Assert.NotNull(stream);
        Assert.True(stream.Length > 0);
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

    [Fact]
    public void RegisterServices_RegistersTemplateProviderAndTokenMapBuilderAsSingletons()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(DispatchProxy.Create<IApplicationPaths, StubProxy>());
        services.AddSingleton(DispatchProxy.Create<IMetadataService, StubProxy>());
        services.AddSingleton(DispatchProxy.Create<IWebUIService, StubProxy>());

        ShokoDenDenPlugin.RegisterServices(services, null!);

        Assert.Contains(services, d =>
            d.ServiceType == typeof(NotificationTemplateProvider) &&
            d.Lifetime == ServiceLifetime.Singleton);
        Assert.Contains(services, d =>
            d.ServiceType == typeof(TokenMapBuilder) &&
            d.Lifetime == ServiceLifetime.Singleton);

        using var provider = services.BuildServiceProvider();
        var templateProvider1 = provider.GetRequiredService<NotificationTemplateProvider>();
        var templateProvider2 = provider.GetRequiredService<NotificationTemplateProvider>();
        var tokenMapBuilder1 = provider.GetRequiredService<TokenMapBuilder>();
        var tokenMapBuilder2 = provider.GetRequiredService<TokenMapBuilder>();

        Assert.Same(templateProvider1, templateProvider2);
        Assert.Same(tokenMapBuilder1, tokenMapBuilder2);
    }

    private class StubProxy : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
            targetMethod?.ReturnType == typeof(string) ? Path.GetTempPath() : null;
    }
}
