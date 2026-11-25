using FsCheck;
using FsCheck.Fluent;
using Sentry;
using Sentry.Protocol;
using TerraformValidation.Infrastructure.Observability;

namespace TerraformValidation.Tests.Property;

/// <summary>
/// Feature: platform-hardening, Property 26: No secret leakage in outbound/diagnostic surfaces
///
/// For any payload that embeds known <c>Managed_Secret</c> values, the data emitted to the error
/// tracker after <c>BeforeSend</c> scrubbing contains none of those secret plaintexts or connection
/// credentials.
///
/// Component under test: <see cref="SentryRegistration.PrepareEvent"/> — the <c>BeforeSend</c> hook
/// every outbound error-tracker event passes through — over
/// <see cref="SecretScrubber"/>. Each iteration builds a <see cref="SentryEvent"/> that carries the
/// same registered secret in every field the SDK transmits (message and its format parameters, tag
/// values, extras, exception values, request URL/query/cookies/body/headers/env, and user fields),
/// wrapped in a randomly chosen carrier shape (bare value, free text, connection string, bearer
/// header, URL userinfo, <c>key=value</c> pair, JSON fragment). The prepared event's observable
/// content is then swept for the secret.
///
/// Three further conditions keep the property honest rather than vacuous:
///   * an <em>unregistered</em> connection-string password must still be redacted by shape, and the
///     surrounding connection structure must survive — this is the "connection credentials" half of
///     the requirement;
///   * secret-<em>named</em> fields are redacted whatever their value;
///   * non-secret content passes through byte-for-byte, so the scrubber is not simply blanking
///     everything.
///
/// Scope note: the health/readiness response writer (task 2.7) is not implemented yet, so
/// Requirement 5.4 is covered here at the level of the shared component that surface will use —
/// <see cref="SecretScrubber"/> must redact registered secrets and connection credentials out of the
/// kind of dependency-status text a readiness payload would carry. Once the readiness writer exists,
/// this property should be extended to assert against its real serialized payload.
///
/// Validates: Requirements 4.4, 5.4
/// </summary>
public class SecretLeakagePropertyTests
{
    /// <summary>Number of carrier choices the scenario generator draws, one per secret placement.</summary>
    private const int CarrierCount = 11;

    /// <summary>
    /// Observable strings of the <em>unprepared</em> event that carry the secret: the 11 carrier
    /// slots plus the message format parameter, the cookie header, and the user e-mail. Asserted
    /// before scrubbing so the property can never pass vacuously.
    /// </summary>
    private const int SecretBearingSlotCount = 14;

    /// <summary>
    /// Shapes a secret can arrive in. Every one of these must end up redacted regardless of the
    /// field it lands in.
    /// </summary>
    private static readonly Func<string, string>[] Carriers =
    {
        secret => secret,
        secret => $"failed while calling provider with {secret}",
        secret => $"Host=db;Username=app;Password={secret}",
        secret => $"Bearer {secret}",
        secret => $"https://svc-user:{secret}@collector.example.invalid/7",
        secret => $"apikey={secret}",
        secret => $"{{\"providerKey\":\"{secret}\"}}",
    };

    /// <summary>
    /// Benign vocabulary: ordinary platform nouns only. Deliberately free of <c>key=value</c> pairs,
    /// auth schemes, and provider-key prefixes so non-secret text is expected to survive untouched.
    /// </summary>
    private static readonly string[] BenignWords =
    {
        "workspace", "plan", "apply", "module", "resource", "terraform", "drift", "policy",
        "alpha", "beta", "gamma", "run-42", "stage-3", "us-east-1", "queued", "succeeded",
    };

    private const string Alphanumeric =
        "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789";

    [PlatformHardeningProperty]
    [Trait(PlatformHardeningTags.TraitName, "Property 26")]
    public FsCheck.Property PreparedDiagnosticPayloadNeverCarriesASecret()
    {
        return Prop.ForAll(Arb.From(ScenarioGen()), scenario =>
        {
            var (secret, connectionPassword, benign, namedFieldValue, carriers) = scenario;

            // Model startup registration: the process's own Managed_Secret material is registered
            // once, then every outbound payload is scrubbed against it.
            SecretScrubber.ResetTrackedValues();
            SecretScrubber.RegisterSensitiveValue(secret);

            // Guard against a vacuous property: the unprepared event must actually carry the secret
            // in every slot, so a passing run means scrubbing removed it rather than that it was
            // never there. PrepareEvent mutates in place, hence a separate instance.
            var raw = BuildEvent(secret, connectionPassword, benign, namedFieldValue, carriers);
            Assert.Equal(
                SecretBearingSlotCount,
                ObservableStrings(raw).Count(text => text.Contains(secret, StringComparison.Ordinal)));

            var prepared = SentryRegistration.PrepareEvent(
                BuildEvent(secret, connectionPassword, benign, namedFieldValue, carriers));

            // Requirement 4.4: the event is either scrubbed or dropped, never sent unscrubbed.
            Assert.NotNull(prepared);

            // ---- Requirement 4.4: the secret appears nowhere in the transmitted content ----
            foreach (var text in ObservableStrings(prepared!))
            {
                Assert.DoesNotContain(secret, text, StringComparison.Ordinal);
            }

            // ---- Connection credentials, even unregistered ones, are redacted by shape ----
            var connectionTag = prepared!.Tags["db.connection"];
            Assert.DoesNotContain(connectionPassword, connectionTag, StringComparison.Ordinal);
            // ...while the non-credential structure survives, so the diagnostic stays useful.
            Assert.Contains("Host=db", connectionTag, StringComparison.Ordinal);

            // ---- Secret-named fields are redacted regardless of their value ----
            AssertNameBasedRedaction(prepared.Tags["Authorization"], namedFieldValue);
            Assert.Equal(SecretScrubber.Redacted, prepared.Extra["Jwt:Secret"]);
            AssertNameBasedRedaction(prepared.Request.Headers["Authorization"], namedFieldValue);
            AssertNameBasedRedaction(prepared.Request.Env["JWT_SECRET"], namedFieldValue);
            // Cookies carry session material wholesale and are dropped outright.
            Assert.Equal(SecretScrubber.Redacted, prepared.Request.Cookies);

            // ---- Non-vacuity: non-secret content is preserved byte-for-byte ----
            Assert.Equal(benign, prepared.Tags["workspace.name"]);
            Assert.Equal(benign, prepared.Extra["run.stage"]?.ToString());
            Assert.Equal(benign, prepared.Request.Headers["X-Request-Stage"]);

            var benignOnly = SentryRegistration.PrepareEvent(new SentryEvent { Message = benign });
            Assert.NotNull(benignOnly);
            Assert.Equal(benign, benignOnly!.Message!.Formatted ?? benignOnly.Message.Message);

            // ---- Requirement 5.4 (shared component; readiness writer pending task 2.7) ----
            // Dependency-status text of the kind a readiness payload would carry must lose both the
            // registered secret and the connection credential before it can be emitted.
            var readinessish = SecretScrubber.ScrubText(
                $"postgresql: unavailable Host=db;Username=app;Password={connectionPassword} " +
                $"redis: unavailable via redis://app:{secret}@cache:6379");
            Assert.NotNull(readinessish);
            Assert.DoesNotContain(secret, readinessish!, StringComparison.Ordinal);
            Assert.DoesNotContain(connectionPassword, readinessish, StringComparison.Ordinal);
            Assert.Contains("postgresql", readinessish, StringComparison.Ordinal);
            Assert.Contains("redis", readinessish, StringComparison.Ordinal);

            return true.ToProperty().Label(
                $"secretLength={secret.Length}, carriers=[{string.Join(",", carriers)}]");
        });
    }

    private static void AssertNameBasedRedaction(string? actual, string originalValue)
    {
        Assert.NotNull(actual);
        Assert.NotEqual(originalValue, actual);
        Assert.DoesNotContain(originalValue, actual!, StringComparison.Ordinal);
    }

    // ---------------------------------------------------------------------------------------
    // Event under test
    // ---------------------------------------------------------------------------------------

    /// <summary>
    /// Builds an event carrying <paramref name="secret"/> in every field the SDK transmits, plus the
    /// benign and secret-named controls the property asserts against.
    /// </summary>
    private static SentryEvent BuildEvent(
        string secret,
        string connectionPassword,
        string benign,
        string namedFieldValue,
        int[] carriers)
    {
        string Carry(int slot) => Carriers[carriers[slot]](secret);

        var @event = new SentryEvent
        {
            // Serilog-shaped message: the rendered form and the raw format parameters both carry
            // the secret, so scrubbing has to deal with the parameters too.
            Message = new SentryMessage
            {
                Message = "failed for {ProviderKey}",
                Params = new object[] { secret },
                Formatted = Carry(0),
            },
            SentryExceptions = new[]
            {
                new SentryException
                {
                    Type = "InvalidOperationException",
                    Value = Carry(1),
                },
            },
        };

        @event.SetTag("run.detail", Carry(2));
        @event.SetTag("db.connection", $"Host=db;Username=app;Password={connectionPassword}");
        @event.SetTag("workspace.name", benign);
        @event.SetTag("Authorization", namedFieldValue);

        @event.SetExtra("plan.summary", Carry(3));
        @event.SetExtra("run.stage", benign);
        @event.SetExtra("Jwt:Secret", namedFieldValue);

        var request = @event.Request;
        request.Url = Carry(4);
        request.QueryString = Carry(5);
        request.Data = Carry(6);
        request.Cookies = $"session={secret}";
        request.Headers["X-Forwarded-Detail"] = Carry(7);
        request.Headers["X-Request-Stage"] = benign;
        request.Headers["Authorization"] = namedFieldValue;
        request.Env["PLATFORM_DETAIL"] = Carry(8);
        request.Env["JWT_SECRET"] = namedFieldValue;

        var user = @event.User;
        user.Username = Carry(9);
        user.Email = $"{secret}@example.invalid";
        user.Other["note"] = Carry(10);

        return @event;
    }

    /// <summary>
    /// Every string the SDK would serialize out of the prepared event. Breadcrumbs are deliberately
    /// absent: none are attached, so there is nothing to sweep.
    /// </summary>
    private static IEnumerable<string> ObservableStrings(SentryEvent @event)
    {
        var message = @event.Message;
        if (message is not null)
        {
            if (message.Message is not null)
            {
                yield return message.Message;
            }

            if (message.Formatted is not null)
            {
                yield return message.Formatted;
            }

            foreach (var parameter in message.Params ?? Enumerable.Empty<object>())
            {
                if (parameter?.ToString() is { } rendered)
                {
                    yield return rendered;
                }
            }
        }

        foreach (var tag in @event.Tags)
        {
            yield return tag.Key;
            yield return tag.Value;
        }

        foreach (var extra in @event.Extra)
        {
            yield return extra.Key;
            if (extra.Value?.ToString() is { } rendered)
            {
                yield return rendered;
            }
        }

        foreach (var exception in @event.SentryExceptions ?? Enumerable.Empty<SentryException>())
        {
            if (exception.Type is not null)
            {
                yield return exception.Type;
            }

            if (exception.Value is not null)
            {
                yield return exception.Value;
            }
        }

        var request = @event.Request;
        foreach (var value in new[] { request.Url, request.QueryString, request.Cookies, request.Method })
        {
            if (value is not null)
            {
                yield return value;
            }
        }

        if (request.Data?.ToString() is { } body)
        {
            yield return body;
        }

        foreach (var map in new[] { request.Headers, request.Env, request.Other })
        {
            foreach (var entry in map)
            {
                yield return entry.Key;
                yield return entry.Value;
            }
        }

        var user = @event.User;
        foreach (var value in new[] { user.Username, user.Email, user.Id, user.IpAddress })
        {
            if (value is not null)
            {
                yield return value;
            }
        }

        foreach (var entry in user.Other)
        {
            yield return entry.Key;
            yield return entry.Value;
        }
    }

    // ---------------------------------------------------------------------------------------
    // Generators
    // ---------------------------------------------------------------------------------------

    private static Gen<(string Secret, string ConnectionPassword, string Benign, string NamedFieldValue, int[] Carriers)>
        ScenarioGen() =>
        SecretGen().SelectMany(secret =>
            ConnectionPasswordGen().SelectMany(password =>
                BenignGen().SelectMany(benign =>
                    OpaqueValueGen().SelectMany(namedFieldValue =>
                        Gen.ListOf(Gen.Choose(0, Carriers.Length - 1), CarrierCount)
                            .Select(indices =>
                                (secret, password, benign, namedFieldValue, indices.ToArray()))))));

    /// <summary>
    /// Opaque secret material: long enough for <see cref="SecretScrubber"/> to track, and prefixed
    /// so it can never collide with the benign vocabulary or with the redaction marker itself.
    /// </summary>
    private static Gen<string> SecretGen() =>
        Gen.Choose(12, 40).SelectMany(length =>
            Gen.ListOf(Gen.Elements(Alphanumeric.ToCharArray()), length)
                .Select(chars => "Zq" + new string(chars.ToArray())));

    /// <summary>
    /// A connection-string password the scrubber has never seen, so only the value-shape layer can
    /// catch it. Restricted to characters a connection string would not terminate on.
    /// </summary>
    private static Gen<string> ConnectionPasswordGen() =>
        Gen.Choose(10, 24).SelectMany(length =>
            Gen.ListOf(Gen.Elements((Alphanumeric + "-_").ToCharArray()), length)
                .Select(chars => "Pw" + new string(chars.ToArray())));

    /// <summary>Ordinary non-secret diagnostic text, expected to survive scrubbing unchanged.</summary>
    private static Gen<string> BenignGen() =>
        Gen.Choose(2, 6).SelectMany(count =>
            Gen.ListOf(Gen.Elements(BenignWords), count)
                .Select(words => string.Join(" ", words)));

    /// <summary>
    /// An arbitrary value placed in secret-<em>named</em> fields: no recognisable secret shape, so
    /// only the name-based layer can redact it. Long enough that it cannot be a substring of the
    /// redaction marker.
    /// </summary>
    private static Gen<string> OpaqueValueGen() =>
        Gen.Choose(12, 30).SelectMany(length =>
            Gen.ListOf(Gen.Elements(Alphanumeric.ToCharArray()), length)
                .Select(chars => new string(chars.ToArray())));
}
