using System.Reflection;
using Shoko.Abstractions.Metadata.Image;
using ShokoDenDen.Discord;
using ShokoDenDen.Templates;

namespace ShokoDenDen.Tests.Templates;

public class TemplateRendererTests
{
    [Fact]
    public void RenderNotification_ValidTokensAndMetadata_SubstitutesPlaceholdersAndPreservesArtwork()
    {
        var poster = StubImage("/cache/poster.jpg");
        var backdrop = StubImage("/cache/backdrop.png");
        var template = new NotificationTemplate
        {
            Title = "{series.title} - {episode.code}",
            Description = "{embed.status} ({unknown.token})",
            Color = "#57F287",
            ShowPoster = true,
            ShowBackdrop = true,
            Fields =
            [
                new() { Name = "Group ({release.provider})", Value = "{release.group}", Inline = true },
            ],
        };
        var tokens = new Dictionary<string, string?>
        {
            ["series.title"] = "Frieren",
            ["episode.code"] = "Episode 7",
            ["embed.status"] = "Episode Matched",
            ["embed.url"] = "https://shoko.local/webui/episode/7",
            ["release.provider"] = "AniDB",
            ["release.group"] = "SubsPlease",
        };
        var timestamp = new DateTimeOffset(2026, 12, 2, 12, 0, 0, TimeSpan.Zero);

        var notification = TemplateRenderer.RenderNotification(
            "EpisodeMatched",
            template,
            tokens,
            fallbackColor: 0x5865F2,
            authorName: "Living Room Shoko",
            footerText: "ShokoDenDen",
            posterImage: poster,
            backdropImage: backdrop,
            timestamp: timestamp);

        Assert.Equal("EpisodeMatched", notification.EventType);
        Assert.Equal("Frieren - Episode 7", notification.Title);
        Assert.Equal("Episode Matched ()", notification.Description);
        Assert.Equal(0x57F287, notification.Color);
        Assert.Equal("https://shoko.local/webui/episode/7", notification.Url);
        Assert.Equal("Living Room Shoko", notification.AuthorName);
        Assert.Equal("ShokoDenDen", notification.FooterText);
        Assert.Same(poster, notification.PosterImage);
        Assert.Same(backdrop, notification.BackdropImage);
        Assert.Equal(timestamp, notification.Timestamp);
        Assert.Same(tokens, notification.Tokens);

        var field = Assert.Single(notification.Fields);
        Assert.Equal("Group (AniDB)", field.Name);
        Assert.Equal("SubsPlease", field.Value);
        Assert.True(field.Inline);
    }

    [Theory]
    [InlineData("#E67E22", 0xE67E22)]
    [InlineData("e67e22", 0xE67E22)]
    [InlineData("0xE67E22", 0xE67E22)]
    [InlineData("15105570", 15105570)]
    [InlineData("#FFF", 0xFFFFFF)]
    [InlineData("#F00", 0xFF0000)]
    [InlineData("009900", 0x009900)]
    [InlineData("336699", 0x336699)]
    [InlineData("#1234", 0x5865F2)]
    [InlineData("not-a-color", 0x5865F2)]
    [InlineData(null, 0x5865F2)]
    public void RenderNotification_ColorFormatsAndInvalidFallback_ParsesExpectedIntColor(string? colorInput, int expected)
    {
        var template = new NotificationTemplate { Title = "Test", Color = colorInput };

        var notification = TemplateRenderer.RenderNotification(
            "EpisodeMatched",
            template,
            new Dictionary<string, string?>(),
            fallbackColor: 0x5865F2);

        Assert.Equal(expected, notification.Color);
    }

    [Fact]
    public void RenderNotification_FieldTokensAllEmpty_OmitsEmptyNameOrValueWhileKeepingPartialAndStaticFields()
    {
        var template = new NotificationTemplate
        {
            Title = "Test",
            Fields =
            [
                new() { Name = "Size", Value = "File: {file.size} bytes", Inline = true },
                new() { Name = "WhitespaceToken", Value = "Prefix {missing}", Inline = true },
                new() { Name = "Label {missing}", Value = "Static value", Inline = true },
                new() { Name = "Codecs", Value = "{media.video_codec} / {media.audio_codec}", Inline = true },
                new() { Name = "Notice", Value = "Static label only", Inline = false },
            ],
        };
        var tokens = new Dictionary<string, string?>
        {
            ["file.size"] = "   ",
            ["media.video_codec"] = "h265",
            ["media.audio_codec"] = null,
        };

        var notification = TemplateRenderer.RenderNotification(
            "EpisodeMatched",
            template,
            tokens,
            fallbackColor: 0x57F287);

        Assert.Collection(
            notification.Fields,
            first =>
            {
                Assert.Equal("Codecs", first.Name);
                Assert.Equal("h265 /", first.Value);
                Assert.True(first.Inline);
            },
            second =>
            {
                Assert.Equal("Notice", second.Name);
                Assert.Equal("Static label only", second.Value);
                Assert.False(second.Inline);
            });
    }

    [Fact]
    public void RenderNotification_ShowPosterAndShowBackdropFlags_ControlArtworkPreservation()
    {
        var poster = StubImage("/cache/poster.jpg");
        var backdrop = StubImage("/cache/backdrop.png");
        var suppressedTemplate = new NotificationTemplate
        {
            Title = "Manual interaction needed",
            ShowPoster = false,
            ShowBackdrop = false,
        };

        var suppressed = TemplateRenderer.RenderNotification(
            "ManualInteractionNeeded",
            suppressedTemplate,
            new Dictionary<string, string?>(),
            fallbackColor: 0xE67E22,
            posterImage: poster,
            backdropImage: backdrop);

        Assert.Null(suppressed.PosterImage);
        Assert.Null(suppressed.BackdropImage);

        var enabledTemplate = new NotificationTemplate
        {
            Title = "Episode matched",
            ShowPoster = true,
            ShowBackdrop = true,
        };

        var enabled = TemplateRenderer.RenderNotification(
            "EpisodeMatched",
            enabledTemplate,
            new Dictionary<string, string?>(),
            fallbackColor: 0x57F287,
            posterImage: poster,
            backdropImage: backdrop);

        Assert.Same(poster, enabled.PosterImage);
        Assert.Same(backdrop, enabled.BackdropImage);
    }

    [Fact]
    public void RenderNotification_NullFieldEntryInTemplate_SkipsNullEntryWithoutThrowing()
    {
        var template = new NotificationTemplate
        {
            Title = "Test",
            Fields =
            [
                null!,
                new() { Name = "Valid", Value = "Ok", Inline = true },
            ],
        };

        var notification = TemplateRenderer.RenderNotification(
            "EpisodeMatched",
            template,
            new Dictionary<string, string?>(),
            fallbackColor: 0x57F287);

        var field = Assert.Single(notification.Fields);
        Assert.Equal("Valid", field.Name);
        Assert.Equal("Ok", field.Value);
    }

    [Fact]
    public void FromRenderedNotification_OversizedIndividualPropertiesAndFieldCount_ClampsToDiscordFieldLimits()
    {
        var templateWithMaxDescription = new NotificationTemplate
        {
            Title = new string('T', 300),
            Description = new string('D', 5000),
        };
        var embedDesc = RenderToDiscordEmbed(
            templateWithMaxDescription,
            authorName: new string('A', 300),
            footerText: new string('F', 50));

        Assert.Equal(256, embedDesc.Title!.Length);
        Assert.Equal(256, embedDesc.Author!.Name.Length);
        Assert.Equal(4096, embedDesc.Description!.Length);

        var templateWithManyFields = new NotificationTemplate
        {
            Title = "Title",
            Description = "Desc",
            Fields = Enumerable.Range(1, 30)
                .Select(i => new NotificationTemplateField
                {
                    Name = $"Field{i}-" + new string('N', 300),
                    Value = new string('V', 1200),
                    Inline = true,
                })
                .ToList(),
        };

        var embedFields = RenderToDiscordEmbed(
            templateWithManyFields,
            footerText: new string('F', 2500));

        Assert.Equal(2048, embedFields.Footer!.Text.Length);
        Assert.NotNull(embedFields.Fields);
        Assert.True(embedFields.Fields.Count <= 25);
        Assert.All(embedFields.Fields, f =>
        {
            Assert.InRange(f.Name.Length, 1, 256);
            Assert.InRange(f.Value.Length, 1, 1024);
        });
        Assert.InRange(CalculateTotalEmbedChars(embedFields), 1, 6000);

        var templateWith30ShortFields = new NotificationTemplate
        {
            Title = "Title",
            Fields = Enumerable.Range(1, 30)
                .Select(i => new NotificationTemplateField { Name = $"F{i}", Value = "Val", Inline = true })
                .ToList(),
        };
        var embedMaxCount = RenderToDiscordEmbed(templateWith30ShortFields);
        Assert.NotNull(embedMaxCount.Fields);
        Assert.Equal(25, embedMaxCount.Fields.Count);
    }

    [Fact]
    public void FromRenderedNotification_CombinedTextExceeds6000Chars_ClampsTotalEmbedLengthTo6000WithoutEmptyFields()
    {
        var template = new NotificationTemplate
        {
            Title = new string('T', 200),
            Description = new string('D', 3500),
            Fields = Enumerable.Range(1, 10)
                .Select(i => new NotificationTemplateField
                {
                    Name = $"Name{i}",
                    Value = new string('V', 500),
                    Inline = false,
                })
                .ToList(),
        };

        var embed = RenderToDiscordEmbed(
            template,
            authorName: new string('A', 100),
            footerText: new string('F', 200));

        var totalChars = CalculateTotalEmbedChars(embed);
        Assert.InRange(totalChars, 5990, 6000);
        Assert.NotNull(embed.Fields);
        Assert.All(embed.Fields, f =>
        {
            Assert.False(string.IsNullOrWhiteSpace(f.Name));
            Assert.False(string.IsNullOrWhiteSpace(f.Value));
        });
    }

    [Fact]
    public void FromRenderedNotification_AndTakeFromBudget_AtBudgetEdge_NeverEmitWhitespaceOnlyField()
    {
        var tightNotification = new ShokoDenDen.Notifications.RenderedNotification
        {
            EventType = "EpisodeMatched",
            Title = new string('T', 250),
            Description = new string('D', 3700),
            AuthorName = new string('A', 10),
            FooterText = new string('F', 10),
            Fields =
            [
                new("F1", new string('A', 1011)), // 1013
                new("F2", new string('B', 1011)), // 1013 -> total: 250 + 3700 + 20 + 2026 = 5996 (4 left)
                new("Edge", "   abc"), // "Edge" (4) leaves 0 chars -> omitted
            ],
        };

        var tightEmbed = Assert.Single(DiscordEmbedFormatter.FromRenderedNotification(tightNotification).Payload.Embeds!);

        Assert.Equal(2, tightEmbed.Fields!.Count);
        Assert.All(tightEmbed.Fields, f => Assert.False(string.IsNullOrWhiteSpace(f.Value)));

        var remaining = 2;
        Assert.Null(TemplateRenderer.TakeFromBudget("   abc", TemplateRenderer.MaxFieldValueLength, ref remaining));
        Assert.Equal(2, remaining);
    }

    [Fact]
    public void Truncate_SurrogatePairAtBoundary_DoesNotEmitUnpairedHighSurrogate()
    {
        // 6 ASCII chars + 2-char emoji ("🔥" at indices 6..7) + trailing chars = 11 chars; maxLength=10 -> cut=7 hits mid-emoji.
        var input = "abcdef\U0001F525xyz";

        var result = TemplateRenderer.Truncate(input, 10);

        Assert.Equal("abcdef...", result);
        Assert.True(result.Length <= 10);
        Assert.False(char.IsHighSurrogate(result[^4]));
    }

    private static DiscordEmbed RenderToDiscordEmbed(
        NotificationTemplate template,
        string? authorName = null,
        string? footerText = null)
    {
        var notification = TemplateRenderer.RenderNotification(
            "EpisodeMatched",
            template,
            new Dictionary<string, string?>(),
            fallbackColor: 0x57F287,
            authorName: authorName,
            footerText: footerText);
        return Assert.Single(DiscordEmbedFormatter.FromRenderedNotification(notification).Payload.Embeds!);
    }

    private static int CalculateTotalEmbedChars(DiscordEmbed embed)
    {
        var total = (embed.Title?.Length ?? 0)
            + (embed.Description?.Length ?? 0)
            + (embed.Author?.Name.Length ?? 0)
            + (embed.Footer?.Text.Length ?? 0);

        if (embed.Fields is not null)
        {
            foreach (var field in embed.Fields)
                total += field.Name.Length + field.Value.Length;
        }

        return total;
    }

    private static IImage StubImage(string localPath)
    {
        var proxy = DispatchProxy.Create<IImage, ImageProxy>();
        ((ImageProxy)(object)proxy).LocalPath = localPath;
        return proxy;
    }

    private class ImageProxy : DispatchProxy
    {
        public string LocalPath { get; set; } = string.Empty;

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
            targetMethod?.Name switch
            {
                $"get_{nameof(IImage.LocalPath)}" => LocalPath,
                $"get_{nameof(IImage.IsAvailable)}" => true,
                _ => targetMethod?.ReturnType.IsValueType == true
                    ? Activator.CreateInstance(targetMethod.ReturnType)
                    : null,
            };
    }
}
