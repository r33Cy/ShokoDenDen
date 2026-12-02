using System.Text.Json;
using Microsoft.Extensions.Logging;
using Shoko.Abstractions.Plugin;
using ShokoDenDen;

namespace ShokoDenDen.Templates;

/// <summary>
/// Loads, caches, auto-seeds, and resets declarative notification templates in <c>templates.json</c>.
/// </summary>
public sealed class NotificationTemplateProvider
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    private readonly object _sync = new();
    private readonly ILogger<NotificationTemplateProvider> _logger;
    private NotificationTemplateSet? _cachedTemplates;
    private DateTime? _cachedLastWriteUtc;

    /// <summary>
    /// Initializes a new instance of the <see cref="NotificationTemplateProvider"/> class using Shoko's application paths.
    /// </summary>
    /// <param name="applicationPaths">Shoko Server application paths.</param>
    /// <param name="logger">Logger instance.</param>
    public NotificationTemplateProvider(IApplicationPaths applicationPaths, ILogger<NotificationTemplateProvider> logger)
        : this(
            Path.Combine(
                (applicationPaths ?? throw new ArgumentNullException(nameof(applicationPaths))).ConfigurationsPath,
                ShokoDenDenPlugin.PluginId.ToString(),
                "templates.json"),
            logger)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="NotificationTemplateProvider"/> class targeting an explicit file path.
    /// </summary>
    /// <param name="templatesFilePath">Full path to <c>templates.json</c>.</param>
    /// <param name="logger">Logger instance.</param>
    public NotificationTemplateProvider(string templatesFilePath, ILogger<NotificationTemplateProvider> logger)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(templatesFilePath);
        ArgumentNullException.ThrowIfNull(logger);

        TemplatesFilePath = templatesFilePath;
        _logger = logger;
    }

    /// <summary>
    /// Full path to the managed <c>templates.json</c> file.
    /// </summary>
    public string TemplatesFilePath { get; }

    /// <summary>
    /// Returns the active <see cref="NotificationTemplateSet"/>, auto-seeding or live-reloading as needed.
    /// </summary>
    public NotificationTemplateSet GetTemplates()
    {
        lock (_sync)
        {
            if (!File.Exists(TemplatesFilePath))
                return WriteDefaultsAndCache(preserveExistingCacheOnFailure: false);

            var lastWriteUtc = File.GetLastWriteTimeUtc(TemplatesFilePath);
            if (_cachedTemplates is not null && _cachedLastWriteUtc == lastWriteUtc)
                return _cachedTemplates;

            try
            {
                using var stream = new FileStream(
                    TemplatesFilePath,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.ReadWrite);

                var loaded = Normalize(
                    JsonSerializer.Deserialize<NotificationTemplateSet>(stream, SerializerOptions));
                _cachedTemplates = loaded;
                _cachedLastWriteUtc = lastWriteUtc;
                return loaded;
            }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
            {
                _logger.LogWarning(
                    ex,
                    "Failed to load notification templates from {TemplatesFilePath}; using fallback templates.",
                    TemplatesFilePath);
                return _cachedTemplates ?? NotificationTemplateSet.CreateDefaults();
            }
        }
    }

    /// <summary>
    /// Overwrites <c>templates.json</c> with the built-in default template set and refreshes the cache.
    /// </summary>
    public NotificationTemplateSet ResetToDefaults()
    {
        TryResetToDefaults(out var templates);
        return templates;
    }

    /// <summary>
    /// Attempts to overwrite <c>templates.json</c> with the built-in default template set and refresh the cache.
    /// </summary>
    /// <param name="templates">Resulting active template set (defaults on success, or cached/default fallback on failure).</param>
    /// <returns><c>true</c> if <c>templates.json</c> was written successfully; otherwise <c>false</c>.</returns>
    public bool TryResetToDefaults(out NotificationTemplateSet templates)
    {
        lock (_sync)
        {
            templates = WriteDefaultsAndCache(preserveExistingCacheOnFailure: true, out var wrote);
            return wrote;
        }
    }

    private NotificationTemplateSet WriteDefaultsAndCache(bool preserveExistingCacheOnFailure) =>
        WriteDefaultsAndCache(preserveExistingCacheOnFailure, out _);

    private NotificationTemplateSet WriteDefaultsAndCache(bool preserveExistingCacheOnFailure, out bool wrote)
    {
        var defaults = NotificationTemplateSet.CreateDefaults();
        if (TryWriteTemplatesAtomically(defaults))
        {
            _cachedTemplates = defaults;
            _cachedLastWriteUtc = File.Exists(TemplatesFilePath) ? File.GetLastWriteTimeUtc(TemplatesFilePath) : null;
            wrote = true;
            return defaults;
        }

        wrote = false;
        return preserveExistingCacheOnFailure && _cachedTemplates is not null
            ? _cachedTemplates
            : defaults;
    }

    private static NotificationTemplateSet Normalize(NotificationTemplateSet? loaded)
    {
        var defaults = NotificationTemplateSet.CreateDefaults();
        if (loaded is null)
            return defaults;

        loaded.EpisodeMatched ??= defaults.EpisodeMatched;
        loaded.MovieMatched ??= defaults.MovieMatched;
        loaded.SeriesAdded ??= defaults.SeriesAdded;
        loaded.ManualInteractionNeeded ??= defaults.ManualInteractionNeeded;

        loaded.EpisodeMatched.Fields ??= [];
        loaded.MovieMatched.Fields ??= [];
        loaded.SeriesAdded.Fields ??= [];
        loaded.ManualInteractionNeeded.Fields ??= [];

        return loaded;
    }

    private bool TryWriteTemplatesAtomically(NotificationTemplateSet templates)
    {
        string? tempPath = null;
        try
        {
            var directory = Path.GetDirectoryName(TemplatesFilePath);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);

            tempPath = Path.Combine(
                directory ?? ".",
                $"{Path.GetFileName(TemplatesFilePath)}.{Guid.NewGuid():N}.tmp");

            var json = JsonSerializer.Serialize(templates, SerializerOptions);
            File.WriteAllText(tempPath, json);
            File.Move(tempPath, TemplatesFilePath, overwrite: true);
            tempPath = null;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Failed to write notification templates to {TemplatesFilePath}.", TemplatesFilePath);
            return false;
        }
        finally
        {
            if (tempPath is not null && File.Exists(tempPath))
            {
                try
                {
                    File.Delete(tempPath);
                }
                catch (IOException ex)
                {
                    _logger.LogDebug(ex, "Failed to delete temporary template file {TempPath}.", tempPath);
                }
            }
        }
    }
}
