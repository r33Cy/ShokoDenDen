using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Shoko.Abstractions.Config;
using Shoko.Abstractions.Extensions;
using Shoko.Abstractions.Metadata.Enums;
using ShokoDenDen.Configuration;
using ShokoDenDen.Discord;
using ShokoDenDen.Notifications;
using ShokoDenDen.Templates;

namespace ShokoDenDen.Web;

/// <summary>
/// Maps the embedded HTML configuration view and admin-authorised template API endpoints for ShokoDenDen.
/// </summary>
internal static class SettingsPageEndpoints
{
    /// <summary>
    /// Literal route serving the embedded ShokoDenDen Settings page.
    /// </summary>
    internal const string SettingsRoute = "/api/v3/Plugin/ShokoDenDen/Settings";

    /// <summary>
    /// Literal route serving the admin-authorised notification template API.
    /// </summary>
    internal const string TemplatesRoute = "/api/v3/Plugin/ShokoDenDen/Templates";

    /// <summary>
    /// Literal route serving the admin-authorised per-target test notification API.
    /// </summary>
    internal const string TargetTestRoute = "/api/v3/Plugin/ShokoDenDen/Targets/Test";

    /// <summary>
    /// Literal route serving registered notification providers and curated title language options.
    /// </summary>
    internal const string TargetsMetadataRoute = "/api/v3/Plugin/ShokoDenDen/Targets/Metadata";

    /// <summary>
    /// Default timeout applied to per-target test notifications.
    /// </summary>
    internal static readonly TimeSpan TargetTestTimeout = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Maximum accepted <c>PUT</c> body size for the template API.
    /// </summary>
    internal const int MaxTemplatesBodyBytes = 65_536;

    private const int SampleEmbedColor = 0x57F287;
    private const string ResourceName = "ShokoDenDen.Web.settings.html";

    // PascalCase output matches templates.json; every card is required on PUT so a partial body cannot silently reset cards.
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.General)
    {
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() },
        TypeInfoResolver = new DefaultJsonTypeInfoResolver
        {
            Modifiers =
            {
                typeInfo =>
                {
                    if (typeInfo.Type != typeof(NotificationTemplateSet))
                        return;

                    foreach (var property in typeInfo.Properties)
                        property.IsRequired = true;
                },
            },
        },
    };

    private const string ContentSecurityPolicy =
        "default-src 'none'; script-src 'unsafe-inline'; style-src 'unsafe-inline'; connect-src 'self'; img-src 'self' data:; frame-ancestors 'self'";

    private static readonly Lazy<string> CachedHtml = new(LoadEmbeddedHtml);
    private static readonly IReadOnlyList<TitleLanguageOption> TitleLanguageOptions = BuildTitleLanguageOptions();

    private sealed record TitleLanguageOption(string? Value, string Label, bool Pinned);

    /// <summary>
    /// Cached UTF-8 HTML payload for the embedded Settings page.
    /// </summary>
    internal static string HtmlContent => CachedHtml.Value;

    /// <summary>
    /// Registers the embedded Settings page and admin-authorised Templates and Targets API routes on the Shoko Server request pipeline.
    /// </summary>
    /// <param name="application">Application builder supplied by Shoko Server.</param>
    internal static void Map(IApplicationBuilder application)
    {
        ArgumentNullException.ThrowIfNull(application);

        application.UseEndpoints(endpoints =>
        {
            endpoints.MapGet(SettingsRoute, WriteSettingsPageAsync)
                .ExcludeFromDescription();
            endpoints.MapGet(TemplatesRoute, WriteTemplatesAsync)
                .ExcludeFromDescription()
                .RequireAuthorization(policy => policy.RequireRole("admin", "init"));
            endpoints.MapPut(TemplatesRoute, SaveTemplatesAsync)
                .ExcludeFromDescription()
                .RequireAuthorization(policy => policy.RequireRole("admin", "init"));
            endpoints.MapPost(TargetTestRoute, context => TestTargetAsync(context, TargetTestTimeout))
                .ExcludeFromDescription()
                .RequireAuthorization(policy => policy.RequireRole("admin", "init"));
            endpoints.MapGet(TargetsMetadataRoute, WriteTargetsMetadataAsync)
                .ExcludeFromDescription()
                .RequireAuthorization(policy => policy.RequireRole("admin", "init"));
        });
    }

    /// <summary>
    /// Validates and sends a sample notification for a saved or unsaved draft target.
    /// </summary>
    /// <param name="context">HTTP context for the request.</param>
    /// <param name="timeout">Maximum duration allowed for provider dispatch.</param>
    internal static async Task TestTargetAsync(HttpContext context, TimeSpan timeout)
    {
        var bodyBytes = await ReadBoundedBodyAsync(context.Request, context.RequestAborted);
        if (bodyBytes is null)
        {
            await WriteErrorAsync(
                context,
                StatusCodes.Status413PayloadTooLarge,
                "Body",
                $"Request body must not exceed {MaxTemplatesBodyBytes.ToString(CultureInfo.InvariantCulture)} bytes.");
            return;
        }

        NotificationTargetConfiguration? target;
        try
        {
            target = JsonSerializer.Deserialize<NotificationTargetConfiguration>(bodyBytes, JsonOptions);
        }
        catch (JsonException)
        {
            await WriteErrorAsync(context, StatusCodes.Status400BadRequest, "Body", "Invalid notification target JSON payload.");
            return;
        }

        if (target is null)
        {
            await WriteErrorAsync(context, StatusCodes.Status400BadRequest, "Body", "A notification target object is required.");
            return;
        }

        var config = context.RequestServices.GetRequiredService<ConfigurationProvider<ShokoDenDenConfiguration>>().Load();
        var storedTarget = !string.IsNullOrWhiteSpace(target.Id)
            ? config.Targets?.FirstOrDefault(t => string.Equals(t.Id?.Trim(), target.Id.Trim(), StringComparison.Ordinal))
            : null;

        var resolvedWebhookUrl = ConfigurationSecrets.Resolve(target.Discord?.WebhookUrl, storedTarget?.Discord?.WebhookUrl);
        var effectiveTarget = new NotificationTargetConfiguration
        {
            Id = target.Id,
            Name = target.Name,
            Type = target.Type,
            Enabled = true,
            EnabledEvents = target.EnabledEvents ?? new(),
            SeriesTitleLanguageOverride = target.SeriesTitleLanguageOverride,
            EpisodeTitleLanguageOverride = target.EpisodeTitleLanguageOverride,
            InstanceName = target.InstanceName,
            Discord = new DiscordTargetSettings
            {
                WebhookUrl = resolvedWebhookUrl,
            },
        };

        var providersById = ResolveProviders(context.RequestServices);
        if (string.IsNullOrWhiteSpace(effectiveTarget.Type))
        {
            await WriteErrorAsync(context, StatusCodes.Status400BadRequest, nameof(NotificationTargetConfiguration.Type), "A notification target type is required.");
            return;
        }

        var targetType = effectiveTarget.Type.Trim();
        if (!providersById.TryGetValue(targetType, out var provider))
        {
            await WriteErrorAsync(
                context,
                StatusCodes.Status400BadRequest,
                nameof(NotificationTargetConfiguration.Type),
                $"Unsupported notification target type '{targetType}'.");
            return;
        }

        var validationErrors = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        provider.Validate(effectiveTarget, string.Empty, validationErrors);
        if (validationErrors.Count > 0)
        {
            await WriteJsonAsync(context, StatusCodes.Status400BadRequest, new { Errors = validationErrors });
            return;
        }

        var templates = context.RequestServices.GetRequiredService<NotificationTemplateProvider>().GetTemplates();
        var sampleTokens = TokenMapBuilder.CreateSampleTokenMap(
            config.ShokoWebUiBaseUrl,
            effectiveTarget.SeriesTitleLanguageOverride,
            effectiveTarget.EpisodeTitleLanguageOverride);
        var notification = TemplateRenderer.RenderNotification(
            "EpisodeMatched",
            templates.EpisodeMatched,
            sampleTokens,
            SampleEmbedColor,
            RenderedNotification.ResolveAuthorName(effectiveTarget.InstanceName, config.InstanceName));

        using var timeoutCts = new CancellationTokenSource(timeout);
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted, timeoutCts.Token);

        bool sent;
        try
        {
            sent = await provider.SendAsync(effectiveTarget, notification, linkedCts.Token);
        }
        catch (OperationCanceledException) when (timeoutCts.IsCancellationRequested && !context.RequestAborted.IsCancellationRequested)
        {
            await WriteJsonAsync(context, StatusCodes.Status504GatewayTimeout, new
            {
                Success = false,
                Message = "Timed out while sending test notification.",
            });
            return;
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            var logger = context.RequestServices.GetService<ILoggerFactory>()?.CreateLogger(typeof(SettingsPageEndpoints));
            logger?.LogError(ex, "Unexpected error while sending test notification for target {TargetId}.", effectiveTarget.Id);
            await WriteJsonAsync(context, StatusCodes.Status502BadGateway, new
            {
                Success = false,
                Message = "Failed to send test notification. Check the Shoko Server logs for details.",
            });
            return;
        }

        if (sent)
        {
            await WriteJsonAsync(context, StatusCodes.Status200OK, new
            {
                Success = true,
                Message = "Test notification sent successfully.",
            });
            return;
        }

        if (timeoutCts.IsCancellationRequested && !context.RequestAborted.IsCancellationRequested)
        {
            await WriteJsonAsync(context, StatusCodes.Status504GatewayTimeout, new
            {
                Success = false,
                Message = "Timed out while sending test notification.",
            });
            return;
        }

        await WriteJsonAsync(context, StatusCodes.Status502BadGateway, new
        {
            Success = false,
            Message = "Failed to send test notification. Check the Shoko Server logs for details.",
        });
    }

    private static Task WriteTargetsMetadataAsync(HttpContext context)
    {
        var providers = ResolveProviders(context.RequestServices)
            .Values
            .Select(provider => new { provider.Id, provider.DisplayName })
            .ToArray();

        return WriteJsonAsync(context, StatusCodes.Status200OK, new
        {
            Providers = providers,
            TitleLanguages = TitleLanguageOptions,
        });
    }

    private static Dictionary<string, INotificationProvider> ResolveProviders(IServiceProvider services)
    {
        var providersById = new Dictionary<string, INotificationProvider>(StringComparer.OrdinalIgnoreCase);
        foreach (var provider in services.GetServices<INotificationProvider>())
        {
            if (provider is not null && !string.IsNullOrWhiteSpace(provider.Id))
                providersById[provider.Id.Trim()] = provider;
        }

        if (providersById.Count == 0 && services.GetService<DiscordNotificationProvider>() is { } discordProvider)
            providersById[discordProvider.Id] = discordProvider;

        return providersById;
    }

    private static IReadOnlyList<TitleLanguageOption> BuildTitleLanguageOptions()
    {
        var pinned = new List<TitleLanguageOption>
        {
            new(null, "Follow Shoko Server", true),
            new(nameof(TitleLanguage.English), "English", true),
            new(nameof(TitleLanguage.Romaji), "Romaji", true),
            new(nameof(TitleLanguage.Japanese), "Japanese", true),
            new(nameof(TitleLanguage.Main), "Main (Source Default)", true),
        };

        var excluded = new HashSet<TitleLanguage>
        {
            TitleLanguage.None,
            TitleLanguage.Unknown,
            TitleLanguage.English,
            TitleLanguage.Romaji,
            TitleLanguage.Japanese,
            TitleLanguage.Main,
        };

        var remaining = typeof(TitleLanguage)
            .GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(field => !field.IsDefined(typeof(ObsoleteAttribute), inherit: false))
            .Select(field => (field.Name, Value: (TitleLanguage)field.GetValue(null)!))
            .Where(entry => !excluded.Contains(entry.Value))
            .Select(entry => new TitleLanguageOption(entry.Name, entry.Value.GetDescription(), false))
            .OrderBy(option => option.Label, StringComparer.OrdinalIgnoreCase)
            .ThenBy(option => option.Value, StringComparer.Ordinal);

        pinned.AddRange(remaining);
        return pinned;
    }

    private static Task WriteTemplatesAsync(HttpContext context)
    {
        var provider = context.RequestServices.GetRequiredService<NotificationTemplateProvider>();
        var config = context.RequestServices.GetRequiredService<ConfigurationProvider<ShokoDenDenConfiguration>>().Load();

        return WriteJsonAsync(context, StatusCodes.Status200OK, new
        {
            Templates = provider.GetTemplates(),
            Defaults = NotificationTemplateSet.CreateDefaults(),
            SampleTokens = TokenMapBuilder.CreateSampleTokenMaps(config.ShokoWebUiBaseUrl),
        });
    }

    private static async Task SaveTemplatesAsync(HttpContext context)
    {
        var provider = context.RequestServices.GetRequiredService<NotificationTemplateProvider>();

        var bodyBytes = await ReadBoundedBodyAsync(context.Request, context.RequestAborted);
        if (bodyBytes is null)
        {
            await WriteErrorAsync(context, StatusCodes.Status413PayloadTooLarge, "Body", $"Request body must not exceed {MaxTemplatesBodyBytes} bytes.");
            return;
        }

        NotificationTemplateSet? templates;
        try
        {
            templates = JsonSerializer.Deserialize<NotificationTemplateSet>(bodyBytes, JsonOptions);
        }
        catch (JsonException ex)
        {
            await WriteErrorAsync(context, StatusCodes.Status400BadRequest, "Body", ex.Message);
            return;
        }

        if (templates is null)
        {
            await WriteErrorAsync(context, StatusCodes.Status400BadRequest, "Body", "A template set object is required.");
            return;
        }

        var validationErrors = NotificationTemplateProvider.Validate(templates);
        if (validationErrors.Count > 0)
        {
            await WriteJsonAsync(context, StatusCodes.Status400BadRequest, new { Errors = validationErrors });
            return;
        }

        if (!provider.TrySaveTemplates(templates, out var saved))
        {
            await WriteErrorAsync(
                context,
                StatusCodes.Status500InternalServerError,
                "Templates",
                "Failed to write notification templates. Check the Shoko Server logs for details.");
            return;
        }

        await WriteJsonAsync(context, StatusCodes.Status200OK, new { Templates = saved });
    }

    /// <summary>
    /// Reads the request body, returning <c>null</c> if it exceeds <see cref="MaxTemplatesBodyBytes"/>.
    /// Never buffers more than <see cref="MaxTemplatesBodyBytes"/> + 1 bytes.
    /// </summary>
    private static async Task<byte[]?> ReadBoundedBodyAsync(HttpRequest request, CancellationToken cancellationToken)
    {
        if (request.ContentLength > MaxTemplatesBodyBytes)
            return null;

        var buffer = new byte[MaxTemplatesBodyBytes + 1];
        var read = await request.Body.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, cancellationToken);
        return read > MaxTemplatesBodyBytes ? null : buffer[..read];
    }

    private static Task WriteErrorAsync(HttpContext context, int statusCode, string key, string message) =>
        WriteJsonAsync(context, statusCode, new { Errors = new Dictionary<string, string[]> { [key] = [message] } });

    private static Task WriteJsonAsync(HttpContext context, int statusCode, object body)
    {
        var response = context.Response;
        response.StatusCode = statusCode;
        response.Headers.CacheControl = "no-store";
        response.Headers.XContentTypeOptions = "nosniff";

        return response.WriteAsJsonAsync(body, JsonOptions, context.RequestAborted);
    }

    private static Task WriteSettingsPageAsync(HttpContext context)
    {
        var response = context.Response;
        response.StatusCode = StatusCodes.Status200OK;
        response.ContentType = "text/html; charset=utf-8";
        response.Headers.CacheControl = "no-store";
        response.Headers.XContentTypeOptions = "nosniff";
        response.Headers.ContentSecurityPolicy = ContentSecurityPolicy;

        return response.WriteAsync(HtmlContent, context.RequestAborted);
    }

    private static string LoadEmbeddedHtml()
    {
        using var stream = typeof(SettingsPageEndpoints).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException($"Embedded resource '{ResourceName}' was not found.");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }
}
