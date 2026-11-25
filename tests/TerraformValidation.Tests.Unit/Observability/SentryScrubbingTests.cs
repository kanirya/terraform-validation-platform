using Microsoft.Extensions.Configuration;
using Sentry;
using TerraformValidation.Application.Configuration;
using TerraformValidation.Infrastructure.Observability;

namespace TerraformValidation.Tests.Unit.Observability;

/// <summary>
/// Unit coverage for the optional Sentry error tracker's registration gate and its
/// secret-scrubbing <c>BeforeSend</c> hook (Requirements 4.1, 4.2, 4.4).
/// </summary>
public class SentryScrubbingTests
{
    // Registered known secret: an opaque value no pattern could recognise on its own.
    private const string ManagedSecretValue = "Zx8Q2rL5tPvN9wKb4mJc7HsY";

    public SentryScrubbingTests()
    {
        SecretScrubber.RegisterSensitiveValue(ManagedSecretValue);
    }

    [Fact]
    public void IsErrorTrackingEnabled_FalseWhenDsnAbsent()
    {
        // Requirement 4.2: no DSN => error tracking disabled, platform continues.
        Assert.False(SentryRegistration.IsErrorTrackingEnabled(null));
        Assert.False(SentryRegistration.IsErrorTrackingEnabled(new ObservabilityOptions()));
        Assert.False(SentryRegistration.IsErrorTrackingEnabled(new ObservabilityOptions { SentryDsn = "   " }));
    }

    [Fact]
    public void IsErrorTrackingEnabled_TrueWhenDsnConfigured()
    {
        var options = new ObservabilityOptions { SentryDsn = "https://key@example.invalid/1" };

        Assert.True(SentryRegistration.IsErrorTrackingEnabled(options));
    }

    [Fact]
    public void PrepareEvent_RedactsRegisteredManagedSecretFromMessageAndExtra()
    {
        var @event = new SentryEvent
        {
            Message = $"Failed to call provider with key {ManagedSecretValue}",
        };
        @event.SetExtra("providerKey", ManagedSecretValue);

        var prepared = SentryRegistration.PrepareEvent(@event);

        Assert.NotNull(prepared);
        var message = prepared!.Message!.Formatted ?? prepared.Message.Message;
        Assert.DoesNotContain(ManagedSecretValue, message, StringComparison.Ordinal);
        Assert.Contains(SecretScrubber.Redacted, message, StringComparison.Ordinal);
        Assert.DoesNotContain(ManagedSecretValue, prepared.Extra["providerKey"]?.ToString() ?? "", StringComparison.Ordinal);
    }

    [Fact]
    public void PrepareEvent_RedactsSecretBearingFieldNamesOutright()
    {
        var @event = new SentryEvent();
        @event.SetTag("db.connectionString", "Host=db;Username=app;Password=hunter2-super-secret");
        @event.SetExtra("Jwt:Secret", "not-a-recognisable-shape-but-named-secret");
        @event.Request.Headers["Authorization"] = "Bearer abcdefghijklmnop";
        @event.Request.Cookies = "session=abcdefghijklmnop";

        var prepared = SentryRegistration.PrepareEvent(@event);

        Assert.NotNull(prepared);
        // The tag is redacted by the scrubber (the SDK additionally filters secret-named tags with
        // its own marker, so assert on the absence of the secret rather than on one exact marker).
        AssertRedacted(prepared!.Tags["db.connectionString"], "hunter2-super-secret");
        Assert.Equal(SecretScrubber.Redacted, prepared.Extra["Jwt:Secret"]);
        AssertRedacted(prepared.Request.Headers["Authorization"], "abcdefghijklmnop");
        Assert.Equal(SecretScrubber.Redacted, prepared.Request.Cookies);
    }

    private static void AssertRedacted(string? actual, string secretFragment)
    {
        Assert.NotNull(actual);
        Assert.DoesNotContain(secretFragment, actual!, StringComparison.Ordinal);
        Assert.NotEqual(secretFragment, actual);
    }

    [Fact]
    public void PrepareEvent_RedactsSecretShapesInExceptionMessages()
    {
        var @event = new SentryEvent
        {
            SentryExceptions = new[]
            {
                new Sentry.Protocol.SentryException
                {
                    Type = "InvalidOperationException",
                    Value = "npgsql failure for Host=db;Username=app;Password=p4ssw0rd-value "
                            + "using key sk-abcd1234efgh5678",
                },
            },
        };

        var prepared = SentryRegistration.PrepareEvent(@event);

        Assert.NotNull(prepared);
        var values = string.Join("\n", prepared!.SentryExceptions!.Select(e => e.Value));
        Assert.DoesNotContain("p4ssw0rd-value", values, StringComparison.Ordinal);
        Assert.DoesNotContain("sk-abcd1234efgh5678", values, StringComparison.Ordinal);
    }

    [Fact]
    public void PrepareEvent_TagsCorrelationIdWhenAmbientScopeExists()
    {
        // Requirement 4.1: reported exceptions carry the Correlation_Id when available.
        using (CorrelationContext.BeginScope("corr-abc-123"))
        {
            var prepared = SentryRegistration.PrepareEvent(new SentryEvent { Message = "boom" });

            Assert.NotNull(prepared);
            Assert.Equal("corr-abc-123", prepared!.Tags[SentryRegistration.CorrelationIdTag]);
        }
    }

    [Fact]
    public void PrepareEvent_OmitsCorrelationTagWhenNoScope()
    {
        using (CorrelationContext.BeginScope(null))
        {
            var prepared = SentryRegistration.PrepareEvent(new SentryEvent { Message = "boom" });

            Assert.NotNull(prepared);
            Assert.False(prepared!.Tags.ContainsKey(SentryRegistration.CorrelationIdTag));
        }
    }

    [Fact]
    public void RegisterSensitiveConfiguration_TracksSecretBearingKeysOnly()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Jwt:Secret"] = "config-jwt-signing-key-value",
                ["Ai:OpenAiApiKey"] = "config-openai-key-value",
                ["Platform:DeploymentMode"] = "local",
            })
            .Build();

        SecretScrubber.RegisterSensitiveConfiguration(configuration);

        var scrubbed = SecretScrubber.ScrubText(
            "jwt=config-jwt-signing-key-value ai=config-openai-key-value mode=local");

        Assert.NotNull(scrubbed);
        Assert.DoesNotContain("config-jwt-signing-key-value", scrubbed!, StringComparison.Ordinal);
        Assert.DoesNotContain("config-openai-key-value", scrubbed, StringComparison.Ordinal);
        // Non-secret configuration values are untouched.
        Assert.Contains("mode=local", scrubbed, StringComparison.Ordinal);
    }
}
