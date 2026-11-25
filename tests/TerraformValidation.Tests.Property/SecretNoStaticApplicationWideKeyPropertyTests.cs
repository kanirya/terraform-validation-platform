using FsCheck;
using FsCheck.Fluent;
using Microsoft.Extensions.Logging.Abstractions;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Infrastructure.Secrets;
using SecretsOptions = TerraformValidation.Application.Configuration.Secrets;

namespace TerraformValidation.Tests.Property;

/// <summary>
/// Feature: platform-hardening, Property 12: No static application-wide key
///
/// For any set of protected secrets — including batches that repeat the exact same plaintext —
/// their per-secret data-encryption keys are pairwise distinct; no single fixed key protects more
/// than one secret. Observable consequences asserted here across the whole generated batch:
/// every unwrapped DEK is distinct, every wrapped DEK blob is distinct, every AES-GCM nonce is
/// distinct, and identical plaintexts never yield identical ciphertext.
///
/// Component under test: <see cref="SecretProtector"/> over a single shared
/// <see cref="LocalDevKmsProvider"/> instance (one long-lived KEK, fresh DEK per secret).
///
/// Validates: Requirements 12.3
/// </summary>
public class SecretNoStaticApplicationWideKeyPropertyTests
{
    /// <summary>
    /// A deliberately small plaintext pool so generated batches repeatedly contain the *same*
    /// plaintext. A static application-wide key would make those collide.
    /// </summary>
    private static readonly string[] PlaintextPool =
    {
        "",
        "a",
        "sk-live-0000000000000000",
        "correct horse battery staple",
        "{\"clientSecret\":\"shhh\"}",
        new string('x', 512)
    };

    /// <summary>
    /// Every <c>ProtectAsync</c> call on one protector instance produces distinct key material,
    /// a distinct nonce, and — for repeated plaintexts — distinct ciphertext.
    /// </summary>
    [PlatformHardeningProperty]
    [Trait(PlatformHardeningTags.TraitName, "Property 12")]
    public FsCheck.Property EveryProtectCall_UsesAFreshPerSecretDek()
    {
        return Prop.ForAll(Arb.From(PlaintextBatchGen()), plaintexts =>
        {
            // One protector, one provider, one KEK — reused for the whole batch, exactly as the
            // application does. Any static application-wide DEK would surface here.
            var provider = new LocalDevKmsProvider(
                new SecretsOptions { KmsProvider = "local-dev", KekKeyId = "prop12-kek", KekVersion = 1 },
                NullLogger<LocalDevKmsProvider>.Instance);
            var protector = new SecretProtector(provider, NullLogger<SecretProtector>.Instance);

            var protectedSecrets = new List<ProtectedSecret>(plaintexts.Length);
            var deks = new List<byte[]>(plaintexts.Length);

            foreach (var plaintext in plaintexts)
            {
                var secret = protector.ProtectAsync(plaintext, CancellationToken.None)
                    .GetAwaiter().GetResult();
                protectedSecrets.Add(secret);

                // The DEK itself is only recoverable by unwrapping through the provider; comparing
                // the unwrapped keys is the direct evidence for "fresh per-secret DEK".
                deks.Add(provider.UnwrapAsync(secret.WrappedDek, CancellationToken.None)
                    .GetAwaiter().GetResult());
            }

            var deksDistinct = AllPairwiseDistinct(deks);
            var wrappedDeksDistinct = AllPairwiseDistinct(protectedSecrets.Select(s => s.WrappedDek.CipherBlob));
            var noncesDistinct = AllPairwiseDistinct(protectedSecrets.Select(s => s.Nonce));
            var repeatedPlaintextsDiverge = RepeatedPlaintextsProduceDistinctCiphertext(plaintexts, protectedSecrets);

            // A shared KEK is expected and fine — only the DEKs must be per-secret.
            var kekIsShared = protectedSecrets.All(s =>
                s.WrappedDek.KekKeyId == "prop12-kek" && s.WrappedDek.KekVersion == 1);

            return (deksDistinct && wrappedDeksDistinct && noncesDistinct
                    && repeatedPlaintextsDiverge && kekIsShared)
                .ToProperty()
                .Label(
                    $"batch={plaintexts.Length} (distinct plaintexts={plaintexts.Distinct().Count()}) => " +
                    $"deksDistinct={deksDistinct}, wrappedDistinct={wrappedDeksDistinct}, " +
                    $"noncesDistinct={noncesDistinct}, repeatedDiverge={repeatedPlaintextsDiverge}, " +
                    $"kekShared={kekIsShared}");
        });
    }

    /// <summary>Pairwise distinctness across the whole batch, compared by exact byte content.</summary>
    private static bool AllPairwiseDistinct(IEnumerable<byte[]> values)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        return values.All(v => seen.Add(Convert.ToHexString(v)));
    }

    /// <summary>
    /// Two secrets carrying the same plaintext must never share an encrypted payload: that would
    /// mean the same key and nonce were reused.
    ///
    /// The comparison is over the authenticated payload (ciphertext ‖ 128-bit auth tag) rather than
    /// the raw ciphertext alone. AES-GCM ciphertext is exactly as long as the plaintext, so for
    /// very short secrets ("" or "a") raw ciphertext collides by chance (1/256 per pair for one
    /// byte) even with perfectly fresh keys — that would be a statistical artifact of the test, not
    /// key reuse. Including the tag makes any collision a 2^-128 event, so a failure here really
    /// does indicate reused key material. The raw ciphertext is additionally compared whenever the
    /// plaintext is long enough (>= 16 bytes) for that comparison to carry the same weight.
    /// </summary>
    private const int MeaningfulCiphertextBytes = 16;

    private static bool RepeatedPlaintextsProduceDistinctCiphertext(
        string[] plaintexts,
        List<ProtectedSecret> protectedSecrets)
    {
        for (var i = 0; i < plaintexts.Length; i++)
        {
            for (var j = i + 1; j < plaintexts.Length; j++)
            {
                if (!string.Equals(plaintexts[i], plaintexts[j], StringComparison.Ordinal))
                    continue;

                if (AuthenticatedPayload(protectedSecrets[i]).AsSpan()
                    .SequenceEqual(AuthenticatedPayload(protectedSecrets[j])))
                    return false;

                if (protectedSecrets[i].Ciphertext.Length >= MeaningfulCiphertextBytes
                    && protectedSecrets[i].Ciphertext.AsSpan()
                        .SequenceEqual(protectedSecrets[j].Ciphertext))
                    return false;
            }
        }

        return true;
    }

    /// <summary>Ciphertext concatenated with its AES-GCM authentication tag.</summary>
    private static byte[] AuthenticatedPayload(ProtectedSecret secret)
    {
        var payload = new byte[secret.Ciphertext.Length + secret.AuthTag.Length];
        secret.Ciphertext.CopyTo(payload, 0);
        secret.AuthTag.CopyTo(payload, secret.Ciphertext.Length);
        return payload;
    }

    /// <summary>
    /// 2..8 plaintexts drawn from a small pool, so batches routinely repeat the identical
    /// plaintext (the case a static key would collapse).
    /// </summary>
    private static Gen<string[]> PlaintextBatchGen() =>
        Gen.Choose(2, 8).SelectMany(count =>
            Gen.ListOf(Gen.Elements(PlaintextPool), count).Select(list => list.ToArray()));
}
