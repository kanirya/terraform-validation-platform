using System.Text;
using FsCheck;
using FsCheck.Fluent;
using Microsoft.Extensions.Logging.Abstractions;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Infrastructure.Secrets;

namespace TerraformValidation.Tests.Property;

/// <summary>
/// Feature: platform-hardening, Property 11: Envelope encryption round-trip
///
/// For any plaintext secret — empty, whitespace, ASCII, symbol-heavy, unicode (including emoji and
/// combining marks) or very long — unprotecting the result of protecting it yields the original
/// plaintext (<c>Unprotect(Protect(x)) == x</c>), and the persisted representation carries only the
/// ciphertext, the 12-byte AES-GCM nonce, the 16-byte authentication tag and the wrapped DEK with
/// its KEK key id and version. The plaintext bytes never appear anywhere in the persisted material.
///
/// Component under test: <see cref="SecretProtector"/> over <see cref="LocalDevKmsProvider"/>,
/// which supplies a real KEK so the full wrap/unwrap path runs without an external key service.
///
/// Validates: Requirements 12.1, 12.4, 12.5
/// </summary>
[Trait("Feature", PlatformHardeningTags.Feature)]
public class EnvelopeEncryptionRoundTripPropertyTests
{
    private const string KekKeyId = "property-test-kek";
    private const int NonceSize = 12;
    private const int TagSize = 16;

    /// <summary>
    /// Below this many UTF-8 bytes a plaintext could appear inside random ciphertext by pure
    /// coincidence (AES-GCM ciphertext is the same length as the plaintext), so the leak check only
    /// applies at or above it. At 8 bytes a false match has probability ~2^-64.
    /// </summary>
    private const int LeakCheckMinBytes = 8;

    /// <summary>How the plaintext was produced. Carried on the scenario for counterexample labels.</summary>
    private enum PlaintextKind
    {
        Empty,
        Whitespace,
        ShortAscii,
        Credential,
        SymbolHeavy,
        Unicode,
        VeryLong,
        RandomText
    }

    private sealed record Scenario(PlaintextKind Kind, string Plaintext);

    private static SecretProtector NewProtector() => new(
        new LocalDevKmsProvider(
            new TerraformValidation.Application.Configuration.Secrets { KekKeyId = KekKeyId },
            NullLogger<LocalDevKmsProvider>.Instance),
        NullLogger<SecretProtector>.Instance);

    // ---------------------------------------------------------------------------------------
    // Property
    // ---------------------------------------------------------------------------------------

    [PlatformHardeningProperty]
    [Trait(PlatformHardeningTags.TraitName, "Property 11")]
    public FsCheck.Property Protect_Then_Unprotect_RoundTrips_AndPersistsOnlyTheEnvelope()
    {
        return Prop.ForAll(Arb.From(ScenarioGen()), scenario =>
        {
            var protector = NewProtector();
            var plaintextBytes = Encoding.UTF8.GetBytes(scenario.Plaintext);

            ProtectedSecret persisted;
            string recovered;
            try
            {
                persisted = protector.ProtectAsync(scenario.Plaintext, CancellationToken.None)
                    .GetAwaiter().GetResult();
                recovered = protector.UnprotectAsync(persisted, CancellationToken.None)
                    .GetAwaiter().GetResult();
            }
            catch (Exception ex)
            {
                return false.Label(
                    $"kind={scenario.Kind} len={scenario.Plaintext.Length} " +
                    $"plaintext={Describe(scenario.Plaintext)} threw {ex.GetType().Name}: {ex.Message}");
            }

            // Requirement 12.4: the DEK is recovered by unwrapping through the KMS provider and the
            // original plaintext comes back byte-for-byte.
            var roundTrips = string.Equals(scenario.Plaintext, recovered, StringComparison.Ordinal);

            // Requirement 12.5: the persisted representation is exactly ciphertext + nonce + tag +
            // wrapped DEK (with KEK key id / version) — nothing else, and no plaintext field.
            var shapeIsEnvelopeOnly =
                persisted.Nonce is { Length: NonceSize } &&
                persisted.AuthTag is { Length: TagSize } &&
                persisted.Ciphertext is not null &&
                persisted.Ciphertext.Length == plaintextBytes.Length &&
                PersistedMembersAreEnvelopeOnly;

            // Requirement 12.1: the DEK reaches storage only in wrapped form, tagged with the KEK
            // that wrapped it so it can be unwrapped (and later re-wrapped) later on.
            var wrapped = persisted.WrappedDek;
            var dekIsWrappedAndAttributed =
                wrapped is not null &&
                wrapped.CipherBlob is not null &&
                wrapped.CipherBlob.Length > NonceSize + TagSize &&
                string.Equals(wrapped.KekKeyId, KekKeyId, StringComparison.Ordinal) &&
                wrapped.KekVersion >= 1;

            // Requirement 12.5: nothing persisted may contain the plaintext in the clear.
            var leakChecked = plaintextBytes.Length >= LeakCheckMinBytes;
            var noPlaintextLeak = !leakChecked || (
                !Contains(persisted.Ciphertext, plaintextBytes) &&
                !Contains(persisted.Nonce, plaintextBytes) &&
                !Contains(persisted.AuthTag, plaintextBytes) &&
                !Contains(wrapped!.CipherBlob, plaintextBytes));

            return (roundTrips && shapeIsEnvelopeOnly && dekIsWrappedAndAttributed && noPlaintextLeak)
                .Label(
                    $"kind={scenario.Kind} len={scenario.Plaintext.Length} " +
                    $"utf8Bytes={plaintextBytes.Length} plaintext={Describe(scenario.Plaintext)} => " +
                    $"roundTrips={roundTrips} recovered={Describe(recovered)} " +
                    $"nonce={persisted.Nonce?.Length} tag={persisted.AuthTag?.Length} " +
                    $"ciphertext={persisted.Ciphertext?.Length} " +
                    $"membersEnvelopeOnly={PersistedMembersAreEnvelopeOnly} " +
                    $"wrappedDek={wrapped?.CipherBlob?.Length} kek={wrapped?.KekKeyId} " +
                    $"v{wrapped?.KekVersion} leakChecked={leakChecked} noLeak={noPlaintextLeak}")
                .Classify(leakChecked, "leak-checked")
                .Classify(plaintextBytes.Length == 0, "empty")
                .Classify(plaintextBytes.Length > 1024, "very long");
        });
    }

    // ---------------------------------------------------------------------------------------
    // Generators
    // ---------------------------------------------------------------------------------------

    private static Gen<Scenario> ScenarioGen() =>
        Gen.Frequency(
            (1, Tag(PlaintextKind.Empty, Gen.Constant(""))),
            (1, Tag(PlaintextKind.Whitespace, Gen.Elements(" ", "\t", "\n", "\r\n", "  \t \u00a0"))),
            (3, Tag(PlaintextKind.ShortAscii, ShortAsciiGen())),
            (3, Tag(PlaintextKind.Credential, CredentialGen())),
            (3, Tag(PlaintextKind.SymbolHeavy, SymbolHeavyGen())),
            (3, Tag(PlaintextKind.Unicode, UnicodeGen())),
            (2, Tag(PlaintextKind.VeryLong, VeryLongGen())),
            (2, Tag(PlaintextKind.RandomText, RandomTextGen())));

    /// <summary>
    /// Every branch is filtered to well-formed UTF-16. A .NET string containing an unpaired
    /// surrogate is not representable in UTF-8 and is lossily replaced on encoding, so it is
    /// outside the input space of "a plaintext secret" this property speaks about.
    /// </summary>
    private static Gen<Scenario> Tag(PlaintextKind kind, Gen<string> gen) =>
        gen.Where(s => s is not null && IsWellFormedUtf16(s)).Select(s => new Scenario(kind, s));

    private static Gen<string> ShortAsciiGen() =>
        from n in Gen.Choose(1, 48)
        from chars in Gen.ArrayOf(Gen.Elements(AsciiChars), n)
        select new string(chars);

    /// <summary>Shapes that look like the credentials actually stored: tokens, keys, PEM bodies.</summary>
    private static Gen<string> CredentialGen() =>
        from prefix in Gen.Elements("sk-live-", "ghp_", "AKIA", "xoxb-", "hvs.", "Bearer ", "postgres://user:")
        from n in Gen.Choose(16, 64)
        from chars in Gen.ArrayOf(Gen.Elements(Base62Chars), n)
        select prefix + new string(chars);

    private static Gen<string> SymbolHeavyGen() =>
        from n in Gen.Choose(1, 80)
        from chars in Gen.ArrayOf(Gen.Elements(SymbolChars), n)
        select new string(chars);

    /// <summary>1..10 unicode fragments: emoji (surrogate pairs), CJK, Cyrillic, RTL, combining marks.</summary>
    private static Gen<string> UnicodeGen() =>
        from n in Gen.Choose(1, 10)
        from parts in Gen.ArrayOf(Gen.Elements(UnicodeFragments), n)
        select string.Concat(parts);

    /// <summary>4 KiB..64 KiB of mixed content, well past a single AES block or buffer boundary.</summary>
    private static Gen<string> VeryLongGen() =>
        from targetLength in Gen.Choose(4 * 1024, 64 * 1024)
        from seed in Gen.Elements(LongSeeds)
        select Repeat(seed, targetLength);

    /// <summary>Free-form strings from the default generator, keeping only encodable ones.</summary>
    private static Gen<string> RandomTextGen() =>
        ArbMap.Default.GeneratorFor<string>().Where(s => s is not null);

    private static readonly char[] AsciiChars =
        Enumerable.Range(0x20, 0x7f - 0x20).Select(c => (char)c).ToArray();

    private static readonly char[] Base62Chars =
        "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789".ToCharArray();

    private static readonly char[] SymbolChars =
        "!\"#$%&'()*+,-./:;<=>?@[\\]^_`{|}~\t\n\r\0\u0001\u007f".ToCharArray();

    private static readonly string[] UnicodeFragments =
    {
        "клавиатура",
        "密码",
        "パスワード",
        "🔐",
        "🙈🙉🙊",
        "👨‍👩‍👧‍👦",       // ZWJ sequence
        "e\u0301",           // combining acute accent
        "\u0627\u0644\u0633\u0631",  // Arabic (RTL)
        "\u05e1\u05d5\u05d3", // Hebrew (RTL)
        "\ud83c\udff4\udb40\udc67", // tag-sequence fragment (valid surrogate pairs)
        "ß",
        "\u200b",            // zero-width space
        "\ufeff",            // BOM as content
        "Ω≈ç√",
        "🇸🇪"
    };

    private static readonly string[] LongSeeds =
    {
        "-----BEGIN RSA PRIVATE KEY-----\nMIIEowIBAAKCAQEA",
        "aA1!",
        "0",
        "клавиатура🔐密码 ",
        " \t\n"
    };

    private static string Repeat(string seed, int targetLength)
    {
        var sb = new StringBuilder(targetLength + seed.Length);
        while (sb.Length < targetLength)
            sb.Append(seed);
        return sb.ToString();
    }

    // ---------------------------------------------------------------------------------------
    // Helpers
    // ---------------------------------------------------------------------------------------

    /// <summary>
    /// True when <see cref="ProtectedSecret"/> exposes exactly the envelope members, i.e. there is
    /// no additional member that could carry the plaintext into storage (Requirement 12.5).
    /// </summary>
    private static readonly bool PersistedMembersAreEnvelopeOnly =
        typeof(ProtectedSecret)
            .GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance)
            .Select(p => p.Name)
            .OrderBy(n => n, StringComparer.Ordinal)
            .SequenceEqual(new[] { "AuthTag", "Ciphertext", "Nonce", "WrappedDek" });

    /// <summary>True when <paramref name="needle"/> occurs as a contiguous run in <paramref name="haystack"/>.</summary>
    private static bool Contains(byte[]? haystack, byte[] needle)
    {
        if (haystack is null || needle.Length == 0 || needle.Length > haystack.Length)
            return false;

        return haystack.AsSpan().IndexOf(needle.AsSpan()) >= 0;
    }

    private static bool IsWellFormedUtf16(string value)
    {
        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            if (char.IsHighSurrogate(c))
            {
                if (i + 1 >= value.Length || !char.IsLowSurrogate(value[i + 1]))
                    return false;
                i++;
            }
            else if (char.IsLowSurrogate(c))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Renders control characters and truncates so counterexample labels stay readable.</summary>
    private static string Describe(string value)
    {
        const int max = 96;
        var sb = new StringBuilder("\"");
        foreach (var c in value.Length <= max ? value : value[..max])
            sb.Append(char.IsControl(c) ? $"\\u{(int)c:X4}" : c.ToString());

        if (value.Length > max)
            sb.Append($"...(+{value.Length - max})");

        return sb.Append('"').ToString();
    }
}
