using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Configuration;

namespace TerraformValidation.Infrastructure.Secrets;

/// <summary>
/// The platform's pre-envelope ("legacy") secret cipher: AES-CBC under a single static
/// application-wide key derived from <c>Platform:Security:EncryptionKey</c>, with the IV prefixed to
/// the ciphertext and the whole blob base64-encoded.
///
/// <para>
/// This type exists so the one remaining legacy scheme lives in exactly one place. It is the read
/// path that <see cref="SecretMigrationRunner"/> uses to recover plaintext from rows that predate
/// envelope encryption (Requirement 14.1) and that legacy callers keep using until their row is
/// migrated (Requirement 14.2). It is deliberately <em>not</em> a replacement for
/// <see cref="Application.Interfaces.ISecretProtector"/>: a static application-wide key is exactly
/// what Requirement 12.3 forbids for newly written secrets.
/// </para>
/// </summary>
public sealed class LegacySecretCipher
{
    /// <summary>Configuration path holding the static key material.</summary>
    public const string EncryptionKeyConfigPath = "Platform:Security:EncryptionKey";

    /// <summary>Development fallback, matching the platform's historical default.</summary>
    private const string DefaultDevKeyMaterial = "default-dev-key-change-in-prod!!";

    private const int IvSize = 16;

    private readonly byte[] _key;

    public LegacySecretCipher(IConfiguration configuration)
        : this(configuration[EncryptionKeyConfigPath] ?? DefaultDevKeyMaterial)
    {
    }

    public LegacySecretCipher(string keyMaterial)
    {
        ArgumentNullException.ThrowIfNull(keyMaterial);
        _key = SHA256.HashData(Encoding.UTF8.GetBytes(keyMaterial));
    }

    /// <summary>
    /// Encrypts <paramref name="plaintext"/> in the legacy format. Retained only so existing legacy
    /// write paths (and tests that seed legacy rows) keep producing values this type can read.
    /// </summary>
    public string Encrypt(string plaintext)
    {
        ArgumentNullException.ThrowIfNull(plaintext);

        using var aes = Aes.Create();
        aes.Key = _key;
        aes.GenerateIV();
        using var encryptor = aes.CreateEncryptor();
        var plainBytes = Encoding.UTF8.GetBytes(plaintext);
        var cipherBytes = encryptor.TransformFinalBlock(plainBytes, 0, plainBytes.Length);
        var result = new byte[aes.IV.Length + cipherBytes.Length];
        aes.IV.CopyTo(result, 0);
        cipherBytes.CopyTo(result, aes.IV.Length);
        return Convert.ToBase64String(result);
    }

    /// <summary>
    /// Recovers the plaintext from a legacy blob. Throws when the value is not a well-formed legacy
    /// blob or was written under different key material — the migration treats that as a per-secret
    /// failure and moves on (Requirement 14.3).
    /// </summary>
    public string Decrypt(string ciphertext)
    {
        if (string.IsNullOrEmpty(ciphertext))
            throw new CryptographicException("Legacy secret value is empty.");

        var data = Convert.FromBase64String(ciphertext);
        if (data.Length <= IvSize)
            throw new CryptographicException("Legacy secret blob is too short to contain an IV and ciphertext.");

        using var aes = Aes.Create();
        aes.Key = _key;
        aes.IV = data[..IvSize];
        using var decryptor = aes.CreateDecryptor();
        var plainBytes = decryptor.TransformFinalBlock(data, IvSize, data.Length - IvSize);
        return Encoding.UTF8.GetString(plainBytes);
    }
}
