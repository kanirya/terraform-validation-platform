using FsCheck;
using FsCheck.Fluent;
using Microsoft.Extensions.Logging.Abstractions;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Infrastructure.Secrets;
using SecretsOptions = TerraformValidation.Application.Configuration.Secrets;

namespace TerraformValidation.Tests.Property;

/// <summary>
/// Feature: platform-hardening, Property 13: Key-rotation re-wrap preserves plaintext
///
/// For any protected secret, re-wrapping under a new KEK version preserves the decrypted plaintext
/// and leaves the secret ciphertext bytes unchanged, while the recorded KEK version becomes the
/// current version; decryption always uses the KEK version recorded on the secret.
///
/// Components under test: <see cref="SecretProtector"/> over <see cref="LocalDevKmsProvider"/>.
/// Rotation is driven by the <c>Secrets:KekVersion</c> option — the provider derives a distinct
/// per-version KEK via HKDF, unwraps with the version recorded on the <see cref="WrappedDek"/>, and
/// <c>RewrapAsync</c> moves the wrapped DEK to the current version.
///
/// Validates: Requirements 13.1, 13.2, 13.3
/// </summary>
public class SecretKeyRotationRewrapPropertyTests
{
    private const string KeyId = "rotation-property-kek";

    [PlatformHardeningProperty]
    [Trait(PlatformHardeningTags.TraitName, "Property 13")]
    public FsCheck.Property Rewrap_PreservesPlaintextAndCiphertext_AndAdvancesRecordedKekVersion()
    {
        return Prop.ForAll(Arb.From(ScenarioGen()), scenario =>
        {
            var (plaintext, oldVersion, newVersion) = scenario;

            var atOldVersion = ProtectorAtVersion(oldVersion);
            var atNewVersion = ProtectorAtVersion(newVersion);

            // Written before rotation: the row records the version that was current at write time.
            var original = Await(atOldVersion.ProtectAsync(plaintext, CancellationToken.None));
            Assert.Equal(oldVersion, original.WrappedDek.KekVersion);
            Assert.Equal(KeyId, original.WrappedDek.KekKeyId);

            // Requirement 13.2: a post-rotation process still reads a row left at the old version,
            // because unwrapping uses the KEK version recorded on the row.
            Assert.Equal(plaintext, Await(atNewVersion.UnprotectAsync(original, CancellationToken.None)));

            // Requirement 13.1: rotation re-wraps the DEK under the current KEK version.
            var rotated = Await(atNewVersion.RewrapAsync(original, CancellationToken.None));

            // (c) The recorded KEK version becomes the current version, under the same key id.
            Assert.Equal(newVersion, rotated.WrappedDek.KekVersion);
            Assert.Equal(KeyId, rotated.WrappedDek.KekKeyId);

            // (b) The secret payload bytes are untouched — nothing was decrypted or re-encrypted.
            Assert.Equal(original.Ciphertext, rotated.Ciphertext);
            Assert.Equal(original.Nonce, rotated.Nonce);
            Assert.Equal(original.AuthTag, rotated.AuthTag);

            // Moving to a different version means the wrapped DEK itself must change.
            Assert.NotEqual(original.WrappedDek.CipherBlob, rotated.WrappedDek.CipherBlob);

            // (a) The plaintext survives rotation, read back through the rotated version.
            Assert.Equal(plaintext, Await(atNewVersion.UnprotectAsync(rotated, CancellationToken.None)));

            // Requirement 13.3: a secret written after rotation records the current version and
            // round-trips, so rotated and post-rotation rows coexist with the un-rotated row.
            var writtenAfterRotation = Await(atNewVersion.ProtectAsync(plaintext, CancellationToken.None));
            Assert.Equal(newVersion, writtenAfterRotation.WrappedDek.KekVersion);
            Assert.Equal(plaintext, Await(atNewVersion.UnprotectAsync(writtenAfterRotation, CancellationToken.None)));

            return true.ToProperty()
                .Label($"plaintext.Length={plaintext.Length}, v{oldVersion} -> v{newVersion}");
        });
    }

    // ---------------------------------------------------------------------------------------
    // Construction
    // ---------------------------------------------------------------------------------------

    private static SecretProtector ProtectorAtVersion(int version) => new(
        new LocalDevKmsProvider(
            new SecretsOptions { KekKeyId = KeyId, KekVersion = version },
            NullLogger<LocalDevKmsProvider>.Instance),
        NullLogger<SecretProtector>.Instance);

    private static T Await<T>(Task<T> task) => task.GetAwaiter().GetResult();

    // ---------------------------------------------------------------------------------------
    // Generators
    // ---------------------------------------------------------------------------------------

    /// <summary>An arbitrary plaintext paired with an ascending KEK version pair (v1 &lt; v2).</summary>
    private static Gen<(string Plaintext, int OldVersion, int NewVersion)> ScenarioGen() =>
        PlaintextGen().SelectMany(plaintext =>
            VersionPairGen().Select(pair => (plaintext, pair.Old, pair.New)));

    /// <summary>
    /// Two distinct, valid KEK versions with the old one strictly lower than the new one, which is
    /// how rotation advances <c>Secrets:KekVersion</c>.
    /// </summary>
    private static Gen<(int Old, int New)> VersionPairGen() =>
        Gen.Choose(1, 50).SelectMany(oldVersion =>
            Gen.Choose(1, 50).Select(delta => (oldVersion, oldVersion + delta)));

    /// <summary>
    /// Secret payloads a caller might store: empty, short tokens, long values, unicode, control
    /// characters, and arbitrary generated strings.
    ///
    /// Unpaired surrogate code units are dropped: the protector stores UTF-8 bytes, and a lone
    /// surrogate is not representable in UTF-8, so such a string could never survive any UTF-8
    /// round-trip regardless of key rotation. Constraining them out keeps the property about
    /// rotation rather than about text encoding.
    /// </summary>
    private static Gen<string> PlaintextGen() =>
        Gen.Choose(0, 4).SelectMany(bucket => bucket switch
        {
            // Arbitrary generated strings.
            0 or 1 => ArbMap.Default.GeneratorFor<string>().Select(Sanitize),

            // Realistic and awkward literal payloads.
            2 => Gen.Elements(
                string.Empty,
                "a",
                "sk-0123456789abcdef",
                "p@ssw0rd with spaces\tand\ttabs",
                "clé-secrète-Ünïcødé-🔐",
                "line1\nline2\r\nline3",
                "\0embedded-null",
                new string('x', 4096)),

            // Long payloads over a wide-but-safe code-point range.
            _ => Gen.Choose(1, 2048).SelectMany(length =>
                Gen.ListOf(Gen.Choose(1, 0x24F).Select(c => (char)c), length)
                   .Select(chars => new string(chars.ToArray()))),
        });

    /// <summary>Drops surrogate code units so the payload is valid, round-trippable UTF-16 text.</summary>
    private static string Sanitize(string? raw)
        => raw is null ? string.Empty : new string(raw.Where(c => !char.IsSurrogate(c)).ToArray());
}
