using System.Globalization;
using Sentry;
using Sentry.Extensibility;
using Serilog;
using Serilog.Events;
using TerraformValidation.Application.Configuration;

namespace TerraformValidation.Infrastructure.Observability;

/// <summary>
/// Registers the optional Sentry error tracker as a Serilog sink (Requirements 4.1–4.4).
///
/// Design principle — graceful degradation:
///   * The sink (and therefore the Sentry SDK) is registered ONLY when
///     <see cref="ObservabilityOptions.SentryDsn"/> is set. With no DSN, error reporting is simply
///     disabled and the platform runs unchanged (Requirement 4.2).
///   * Attaching to the Serilog pipeline means both the API and the background workers are covered:
///     every <c>ILogger.LogError</c>/<c>Log.Fatal</c> with an exception (including the API's
///     <c>ExceptionHandlingMiddleware</c> and the host's top-level handler) becomes a Sentry event,
///     and the SDK's own unhandled-exception integration catches what never reaches a logger
///     (Requirement 4.1).
///   * Every event passes through <see cref="PrepareEvent"/>, which tags it with the ambient
///     <c>Correlation_Id</c>/<c>Trace_Id</c> (Requirement 4.1) and then scrubs
///     <c>Managed_Secret</c> material out of every field (Requirement 4.4). Scrubbing is
///     fail-closed: if it cannot complete, the event is dropped rather than transmitted.
///   * A misconfigured or unreachable DSN never interrupts an operation: sink construction is
///     guarded, and transport failures surface through <see cref="SentryDiagnosticLogger"/> as
///     local warnings on the existing structured-logging pipeline (Requirement 4.3).
/// </summary>
public static class SentryRegistration
{
    /// <summary>Sentry tag carrying the platform <c>Correlation_Id</c>.</summary>
    public const string CorrelationIdTag = CorrelationContext.LogPropertyName;

    /// <summary>Sentry tag carrying the distributed-tracing <c>Trace_Id</c>.</summary>
    public const string TraceIdTag = TraceIdEnricher.LogPropertyName;

    /// <summary>
    /// Returns <c>true</c> when error tracking is configured. Absent DSN ⇒ disabled
    /// (Requirement 4.2).
    /// </summary>
    public static bool IsErrorTrackingEnabled(ObservabilityOptions? options)
        => !string.IsNullOrWhiteSpace(options?.SentryDsn);

    /// <summary>
    /// Adds the Sentry sink to the platform logging pipeline when a DSN is configured; otherwise
    /// returns <paramref name="configuration"/> untouched.
    /// </summary>
    public static LoggerConfiguration AddPlatformErrorTracking(
        this LoggerConfiguration configuration, ObservabilityOptions? options)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        if (!IsErrorTrackingEnabled(options))
        {
            return configuration;
        }

        // The DSN is itself credential material: make sure it can never be echoed back out
        // through an error payload or a log message.
        SecretScrubber.RegisterSensitiveValue(options!.SentryDsn);

        try
        {
            configuration.WriteTo.Sentry(sentry => ConfigureSentry(sentry, options));
        }
        catch (Exception ex)
        {
            // Invalid DSN or SDK init failure: log locally and continue without error tracking.
            Log.Logger.Warning(
                ex,
                "Error tracking could not be initialized; continuing without it. ServiceName={ServiceName}",
                options.ServiceName);
        }

        return configuration;
    }

    /// <summary>
    /// Applies the platform's Sentry options: error-level events, no PII, local diagnostics, and
    /// the correlate-then-scrub <c>BeforeSend</c> hook.
    /// </summary>
    internal static void ConfigureSentry(Sentry.Serilog.SentrySerilogOptions sentry, ObservabilityOptions options)
    {
        sentry.Dsn = options.SentryDsn;

        // Errors and fatals become events; lower levels become breadcrumbs for context only.
        sentry.MinimumEventLevel = LogEventLevel.Error;
        sentry.MinimumBreadcrumbLevel = LogEventLevel.Information;
        sentry.MaxBreadcrumbs = 20;
        sentry.AttachStacktrace = true;

        // Never send request bodies, headers, cookies, or user identifiers by default; the
        // BeforeSend scrubber is the backstop, this is the first line of defence.
        sentry.SendDefaultPii = false;
        sentry.CaptureFailedRequests = false;
        sentry.AutoSessionTracking = false;

        // Surface SDK/transport problems (including an unreachable DSN) on the local logging
        // pipeline instead of failing the operation (Requirement 4.3).
        sentry.Debug = true;
        sentry.DiagnosticLevel = SentryLevel.Warning;
        sentry.DiagnosticLogger = new SentryDiagnosticLogger();

        sentry.SetBeforeSend(static (@event, _) => PrepareEvent(@event));
    }

    /// <summary>
    /// Annotates an outbound event with correlation/trace identifiers and then removes secret
    /// material from it. Returns <c>null</c> to drop the event when scrubbing cannot complete.
    /// </summary>
    internal static SentryEvent? PrepareEvent(SentryEvent? @event)
    {
        if (@event is null)
        {
            return null;
        }

        Annotate(@event);
        return Scrub(@event);
    }

    /// <summary>
    /// Attaches the ambient <c>Correlation_Id</c> and <c>Trace_Id</c> as tags when available
    /// (Requirement 4.1). Existing tags win, so a value carried on the log event is preserved.
    /// </summary>
    internal static SentryEvent Annotate(SentryEvent @event)
    {
        ArgumentNullException.ThrowIfNull(@event);

        var correlationId = CorrelationContext.Current;
        if (!string.IsNullOrWhiteSpace(correlationId) && !HasTag(@event, CorrelationIdTag))
        {
            @event.SetTag(CorrelationIdTag, correlationId);
        }

        var traceId = TraceIdEnricher.ResolveTraceId();
        if (!string.IsNullOrWhiteSpace(traceId) && !HasTag(@event, TraceIdTag))
        {
            @event.SetTag(TraceIdTag, traceId);
        }

        return @event;
    }

    /// <summary>
    /// Removes <c>Managed_Secret</c> values and connection credentials from every field of
    /// <paramref name="event"/> that the SDK transmits (Requirement 4.4). Returns <c>null</c> when
    /// scrubbing fails, so an unscrubbed payload is never sent.
    /// </summary>
    internal static SentryEvent? Scrub(SentryEvent @event)
    {
        ArgumentNullException.ThrowIfNull(@event);

        try
        {
            ScrubMessage(@event);
            ScrubTags(@event);
            ScrubExtra(@event);
            ScrubExceptions(@event);
            ScrubRequest(@event);
            ScrubUser(@event);
            return @event;
        }
        catch (Exception ex)
        {
            Log.Logger.Warning(ex, "Dropping error-tracker event: secret scrubbing failed.");
            return null;
        }
    }

    private static bool HasTag(SentryEvent @event, string tag)
        => @event.Tags.ContainsKey(tag);

    private static void ScrubMessage(SentryEvent @event)
    {
        var message = @event.Message;
        if (message is null)
        {
            return;
        }

        var original = message.Formatted ?? message.Message;
        if (string.IsNullOrEmpty(original))
        {
            return;
        }

        var scrubbed = SecretScrubber.ScrubText(original);
        if (!string.Equals(scrubbed, original, StringComparison.Ordinal))
        {
            // Assigning a string rebuilds the SentryMessage, which also drops the unscrubbed
            // format parameters — intended, they are a leakage vector of their own.
            @event.Message = scrubbed ?? SecretScrubber.Redacted;
        }
    }

    private static void ScrubTags(SentryEvent @event)
    {
        foreach (var tag in @event.Tags.ToList())
        {
            var scrubbed = SecretScrubber.IsSensitiveName(tag.Key)
                ? SecretScrubber.Redacted
                : SecretScrubber.ScrubText(tag.Value);

            if (!string.Equals(scrubbed, tag.Value, StringComparison.Ordinal))
            {
                @event.SetTag(tag.Key, scrubbed ?? SecretScrubber.Redacted);
            }
        }
    }

    private static void ScrubExtra(SentryEvent @event)
    {
        foreach (var extra in @event.Extra.ToList())
        {
            var scrubbed = SecretScrubber.ScrubValue(extra.Key, extra.Value);
            if (!ReferenceEquals(scrubbed, extra.Value))
            {
                @event.SetExtra(extra.Key, scrubbed);
            }
        }
    }

    private static void ScrubExceptions(SentryEvent @event)
    {
        if (@event.SentryExceptions is null)
        {
            return;
        }

        foreach (var exception in @event.SentryExceptions)
        {
            exception.Value = SecretScrubber.ScrubText(exception.Value);
        }
    }

    private static void ScrubRequest(SentryEvent @event)
    {
        var request = @event.Request;

        request.Url = SecretScrubber.ScrubText(request.Url);
        request.QueryString = SecretScrubber.ScrubText(request.QueryString);
        // Cookies carry session material wholesale; there is nothing worth keeping.
        request.Cookies = request.Cookies is null ? null : SecretScrubber.Redacted;
        request.Data = SecretScrubber.ScrubValue(null, request.Data);

        ScrubStringMap(request.Headers);
        ScrubStringMap(request.Env);
        ScrubStringMap(request.Other);
    }

    private static void ScrubUser(SentryEvent @event)
    {
        var user = @event.User;
        user.Username = SecretScrubber.ScrubText(user.Username);
        user.Email = SecretScrubber.ScrubText(user.Email);
        ScrubStringMap(user.Other);
    }

    private static void ScrubStringMap(IDictionary<string, string> map)
    {
        foreach (var entry in map.ToList())
        {
            var scrubbed = SecretScrubber.IsSensitiveName(entry.Key)
                ? SecretScrubber.Redacted
                : SecretScrubber.ScrubText(entry.Value);

            if (!string.Equals(scrubbed, entry.Value, StringComparison.Ordinal))
            {
                map[entry.Key] = scrubbed ?? SecretScrubber.Redacted;
            }
        }
    }
}

/// <summary>
/// Bridges the Sentry SDK's internal diagnostics onto the platform's Serilog pipeline so a failed
/// send — including a DSN that cannot be reached — is recorded locally while the current operation
/// continues (Requirement 4.3).
///
/// Everything is written at Warning or below on purpose: the Sentry sink only captures events at
/// Error and above, so SDK diagnostics can never feed back into Sentry and cause a report loop.
/// </summary>
internal sealed class SentryDiagnosticLogger : IDiagnosticLogger
{
    public bool IsEnabled(SentryLevel level) => level >= SentryLevel.Warning;

    public void Log(SentryLevel logLevel, string message, Exception? exception = null, params object?[] args)
    {
        if (!IsEnabled(logLevel))
        {
            return;
        }

        var rendered = Render(message, args);
        var level = logLevel >= SentryLevel.Warning ? LogEventLevel.Warning : LogEventLevel.Debug;

        // Fully qualified: this type declares its own Log method, which would otherwise shadow the
        // Serilog static logger.
        Serilog.Log.Logger.Write(level, exception, "Error tracker: {SentryDiagnostic}", rendered);
    }

    private static string Render(string message, object?[] args)
    {
        if (args.Length == 0)
        {
            return SecretScrubber.ScrubText(message) ?? string.Empty;
        }

        string rendered;
        try
        {
            rendered = string.Format(CultureInfo.InvariantCulture, message, args);
        }
        catch (FormatException)
        {
            rendered = message;
        }

        return SecretScrubber.ScrubText(rendered) ?? string.Empty;
    }
}
