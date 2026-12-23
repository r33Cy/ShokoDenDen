using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Shoko.Abstractions.Plugin;
using Shoko.Abstractions.Plugin.Enums;
using Shoko.Abstractions.Plugin.Models;
using ShokoDenDen.Configuration;
using ShokoDenDen.Discord;
using ShokoDenDen.Notifications;
using ShokoDenDen.Services;
using ShokoDenDen.Templates;
using ShokoDenDen.Web;

namespace ShokoDenDen;

/// <summary>
/// Entry point and v6 service registration for the ShokoDenDen notification plugin.
/// </summary>
public class ShokoDenDenPlugin : IPlugin<ShokoDenDenConfiguration>, IPluginServiceRegistration, IPluginApplicationRegistration
{
    /// <summary>
    /// Stable plugin identifier used for Shoko configuration and template storage paths.
    /// </summary>
    public static readonly Guid PluginId = new("7e4c8d1b-3f5a-4b92-8e61-2d0a9f3c5b74");

    /// <inheritdoc />
    public Guid ID => PluginId;

    /// <inheritdoc />
    public string Name => "ShokoDenDen";

    /// <inheritdoc />
    public string? Description => "Sends real-time Discord Webhook notifications for Shoko Server events.";

    /// <inheritdoc />
    public string? EmbeddedThumbnailResourceName => "ShokoDenDen.assets.logo.png";

    /// <inheritdoc />
    public string? EmbeddedIconResourceName => "ShokoDenDen.assets.logo.png";

    /// <inheritdoc />
    public IReadOnlyList<PluginPage> GetPages() =>
    [
        new PluginPage
        {
            Name = "Settings",
            Url = SettingsPageEndpoints.SettingsRoute,
            CanEmbed = true,
            Visibility = PluginPageVisibility.Admin,
        },
    ];

    /// <inheritdoc />
    public static void RegisterServices(IApplicationBuilder application, IApplicationPaths applicationPaths) =>
        SettingsPageEndpoints.Map(application);

    /// <inheritdoc />
    public static void RegisterServices(IServiceCollection serviceCollection, IApplicationPaths applicationPaths)
    {
        serviceCollection.AddHttpClient<DiscordWebhookClient>()
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
            {
                AllowAutoRedirect = false,
                PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            })
            .SetHandlerLifetime(Timeout.InfiniteTimeSpan);
        serviceCollection.TryAddSingleton(TimeProvider.System);
        serviceCollection.AddSingleton<NotificationTemplateProvider>();
        serviceCollection.AddSingleton<TokenMapBuilder>();
        serviceCollection.AddSingleton<DiscordNotificationProvider>();
        serviceCollection.AddSingleton<INotificationProvider>(sp => sp.GetRequiredService<DiscordNotificationProvider>());
        serviceCollection.AddSingleton<NotificationDispatcher>();
        serviceCollection.AddHostedService<EventSubscriberService>();
    }
}
