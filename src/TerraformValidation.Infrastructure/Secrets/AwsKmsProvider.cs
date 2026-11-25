using Amazon.KeyManagementService;
using Amazon.KeyManagementService.Model;
using Microsoft.Extensions.Logging;
using TerraformValidation.Application.Interfaces;

namespace TerraformValidation.Infrastructure.Secrets;

/// <summary>
/// An <see cref="IKmsProvider"/> backed by AWS KMS. The per-secret DEK is wrapped by calling KMS
/// <c>Encrypt</c> under the configured customer master key (KEK) and unwrapped with <c>Decrypt</c>
/// (Requirement 12.2). AWS KMS ciphertext is self-describing (it records the CMK and key version
/// internally), so unwrap does not need the numeric version; the recorded <see cref="WrappedDek.KekVersion"/>
/// is a platform-side rotation marker used by <see cref="RewrapAsync"/>.
/// </summary>
public sealed class AwsKmsProvider : IKmsProvider
{
    private readonly IAmazonKeyManagementService _kms;
    private readonly string _keyId;
    private readonly int _currentVersion;
    private readonly ILogger<AwsKmsProvider> _logger;

    public AwsKmsProvider(
        IAmazonKeyManagementService kms,
        Application.Configuration.Secrets options,
        ILogger<AwsKmsProvider> logger)
    {
        _kms = kms;
        _logger = logger;
        if (string.IsNullOrWhiteSpace(options.KekKeyId))
            throw new InvalidOperationException("Secrets:KekKeyId must be set (KMS key id/ARN/alias) when KmsProvider is 'aws-kms'.");
        _keyId = options.KekKeyId!;
        // Rotation marker advanced via Secrets:KekVersion; new writes record the current version
        // (Requirement 13.3) while reads honour the version recorded on each row (Requirement 13.2).
        _currentVersion = options.KekVersion > 0 ? options.KekVersion : 1;
    }

    public string ProviderId => "aws-kms";

    public string CurrentKeyId => $"{_keyId}:v{_currentVersion}";

    public async Task<WrappedDek> WrapAsync(byte[] plaintextDek, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(plaintextDek);
        return await WrapWithVersion(plaintextDek, _currentVersion, ct);
    }

    public async Task<byte[]> UnwrapAsync(WrappedDek wrapped, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(wrapped);
        if (string.IsNullOrWhiteSpace(wrapped.KekKeyId))
            throw new InvalidOperationException("Wrapped DEK does not record the KMS key it was wrapped under.");
        // Decrypt under the key recorded on the row rather than the currently-configured key, so
        // DEKs wrapped before a rotation still unwrap and versions coexist (Requirement 13.2).
        using var input = new MemoryStream(wrapped.CipherBlob);
        var response = await _kms.DecryptAsync(new DecryptRequest
        {
            CiphertextBlob = input,
            // KeyId disambiguates asymmetric keys and guards against cross-key decryption.
            KeyId = wrapped.KekKeyId
        }, ct);
        return response.Plaintext.ToArray();
    }

    public async Task<WrappedDek> RewrapAsync(WrappedDek wrapped, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(wrapped);

        // Already recorded against the current key and version: nothing to move.
        if (wrapped.KekVersion == _currentVersion && string.Equals(wrapped.KekKeyId, _keyId, StringComparison.Ordinal))
            return wrapped;

        // Re-wrap the DEK under the current KEK without touching the secret payload (Requirement 13.1).
        // KMS ReEncrypt performs the decrypt+encrypt inside the service so plaintext never leaves KMS.
        using var input = new MemoryStream(wrapped.CipherBlob);
        var response = await _kms.ReEncryptAsync(new ReEncryptRequest
        {
            CiphertextBlob = input,
            SourceKeyId = wrapped.KekKeyId,
            DestinationKeyId = _keyId
        }, ct);
        _logger.LogDebug(
            "Re-encrypted wrapped DEK from KEK {OldKeyId} v{OldVersion} to {NewKeyId} v{NewVersion}.",
            wrapped.KekKeyId, wrapped.KekVersion, _keyId, _currentVersion);
        return new WrappedDek(response.CiphertextBlob.ToArray(), _keyId, _currentVersion);
    }

    private async Task<WrappedDek> WrapWithVersion(byte[] plaintextDek, int version, CancellationToken ct)
    {
        using var input = new MemoryStream(plaintextDek);
        var response = await _kms.EncryptAsync(new EncryptRequest
        {
            KeyId = _keyId,
            Plaintext = input
        }, ct);
        return new WrappedDek(response.CiphertextBlob.ToArray(), _keyId, version);
    }
}
