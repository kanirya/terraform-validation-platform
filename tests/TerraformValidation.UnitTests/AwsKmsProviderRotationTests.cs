using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Amazon.KeyManagementService;
using Amazon.KeyManagementService.Model;
using Microsoft.Extensions.Logging.Abstractions;
using TerraformValidation.Infrastructure.Secrets;
using SecretsOptions = TerraformValidation.Application.Configuration.Secrets;

namespace TerraformValidation.UnitTests;

/// <summary>
/// A minimal <see cref="DispatchProxy"/> used to stand in for the very large AWS SDK KMS client
/// interface. Only the members a test exercises are handled; everything else returns a default.
/// </summary>
public class KmsInterceptProxy : DispatchProxy
{
    private Func<MethodInfo, object?[]?, object?> _handler = (_, _) => null;

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        => targetMethod is null ? null : _handler(targetMethod, args);

    public static IAmazonKeyManagementService Create(Func<MethodInfo, object?[]?, object?> handler)
    {
        object proxy = Create<IAmazonKeyManagementService, KmsInterceptProxy>()!;
        ((KmsInterceptProxy)proxy)._handler = handler;
        return (IAmazonKeyManagementService)proxy;
    }
}

/// <summary>
/// Unit tests for AWS KMS key rotation semantics (Requirements 13.1, 13.2, 13.3). A fake KMS
/// service records which operations the provider calls, so the tests can assert that
/// <c>RewrapAsync</c> moves the wrapped DEK to the current KEK version using KMS
/// <c>ReEncrypt</c> (the plaintext DEK never leaves KMS and the secret payload is never touched),
/// while unwrap always targets the key recorded on the row so versions coexist.
/// </summary>
public class AwsKmsProviderRotationTests
{
    private const string KeyId = "arn:aws:kms:eu-west-1:111122223333:key/rotation-test";

    /// <summary>
    /// An in-memory stand-in for KMS. Ciphertext blobs are opaque handles; the plaintext they
    /// protect is only ever resolvable inside this fake, mirroring the real service where the DEK
    /// plaintext is never exposed by <c>ReEncrypt</c>.
    /// </summary>
    private sealed class FakeKms
    {
        private readonly Dictionary<string, (byte[] Plaintext, string KeyId)> _blobs = new(StringComparer.Ordinal);
        private int _next;

        public List<string> Calls { get; } = new();

        public IAmazonKeyManagementService Client => KmsInterceptProxy.Create(Handle);

        private object? Handle(MethodInfo method, object?[]? args)
        {
            switch (method.Name)
            {
                case nameof(IAmazonKeyManagementService.EncryptAsync):
                {
                    Calls.Add("Encrypt");
                    var request = (EncryptRequest)args![0]!;
                    var blob = Store(ToArray(request.Plaintext), request.KeyId);
                    return Task.FromResult(new EncryptResponse
                    {
                        CiphertextBlob = new MemoryStream(blob),
                        KeyId = request.KeyId
                    });
                }

                case nameof(IAmazonKeyManagementService.DecryptAsync):
                {
                    Calls.Add("Decrypt");
                    var request = (DecryptRequest)args![0]!;
                    var entry = Lookup(ToArray(request.CiphertextBlob));
                    if (request.KeyId is not null && !string.Equals(request.KeyId, entry.KeyId, StringComparison.Ordinal))
                        throw new IncorrectKeyException("Ciphertext was produced under a different key.");
                    return Task.FromResult(new DecryptResponse
                    {
                        Plaintext = new MemoryStream(entry.Plaintext),
                        KeyId = entry.KeyId
                    });
                }

                case nameof(IAmazonKeyManagementService.ReEncryptAsync):
                {
                    Calls.Add("ReEncrypt");
                    var request = (ReEncryptRequest)args![0]!;
                    var entry = Lookup(ToArray(request.CiphertextBlob));
                    if (request.SourceKeyId is not null && !string.Equals(request.SourceKeyId, entry.KeyId, StringComparison.Ordinal))
                        throw new IncorrectKeyException("Source key does not match the ciphertext.");
                    // The plaintext DEK is re-wrapped entirely inside the service.
                    var blob = Store(entry.Plaintext, request.DestinationKeyId);
                    return Task.FromResult(new ReEncryptResponse
                    {
                        CiphertextBlob = new MemoryStream(blob),
                        SourceKeyId = entry.KeyId,
                        KeyId = request.DestinationKeyId
                    });
                }

                default:
                    return method.ReturnType == typeof(Task) ? Task.CompletedTask : null;
            }
        }

        private byte[] Store(byte[] plaintext, string keyId)
        {
            var handle = $"kms-blob-{Interlocked.Increment(ref _next)}";
            _blobs[handle] = (plaintext.ToArray(), keyId);
            return Encoding.UTF8.GetBytes(handle);
        }

        private (byte[] Plaintext, string KeyId) Lookup(byte[] blob)
        {
            var handle = Encoding.UTF8.GetString(blob);
            if (!_blobs.TryGetValue(handle, out var entry))
                throw new InvalidCiphertextException($"Unknown ciphertext blob '{handle}'.");
            return entry;
        }

        private static byte[] ToArray(Stream stream)
        {
            if (stream is MemoryStream ms) return ms.ToArray();
            using var copy = new MemoryStream();
            stream.CopyTo(copy);
            return copy.ToArray();
        }
    }

    private static AwsKmsProvider ProviderAtVersion(FakeKms kms, int version) => new(
        kms.Client,
        new SecretsOptions { KmsProvider = "aws-kms", KekKeyId = KeyId, KekVersion = version },
        NullLogger<AwsKmsProvider>.Instance);

    [Fact]
    public async Task Wrap_RecordsCurrentKekVersionAndKeyId()
    {
        // Requirement 13.3: writes after rotation wrap under the current KEK version.
        var kms = new FakeKms();
        var provider = ProviderAtVersion(kms, 4);

        var wrapped = await provider.WrapAsync(RandomNumberGenerator.GetBytes(32), CancellationToken.None);

        Assert.Equal(4, wrapped.KekVersion);
        Assert.Equal(KeyId, wrapped.KekKeyId);
        Assert.Equal(new[] { "Encrypt" }, kms.Calls);
    }

    [Fact]
    public async Task Unwrap_TargetsKeyRecordedOnTheRow_SoVersionsCoexist()
    {
        // Requirement 13.2: reads decrypt with the key/version recorded on the row.
        var kms = new FakeKms();
        var dek = RandomNumberGenerator.GetBytes(32);
        var wrappedAtV1 = await ProviderAtVersion(kms, 1).WrapAsync(dek, CancellationToken.None);

        // The process has since rotated to version 2; the old row must still unwrap.
        var recovered = await ProviderAtVersion(kms, 2).UnwrapAsync(wrappedAtV1, CancellationToken.None);

        Assert.Equal(1, wrappedAtV1.KekVersion);
        Assert.Equal(dek, recovered);
    }

    [Fact]
    public async Task Rewrap_ReEncryptsUnderCurrentVersion_WithoutDecryptingTheDek()
    {
        // Requirement 13.1: rotation re-wraps the DEK; no decrypt happens on the platform side.
        var kms = new FakeKms();
        var dek = RandomNumberGenerator.GetBytes(32);
        var wrappedAtV1 = await ProviderAtVersion(kms, 1).WrapAsync(dek, CancellationToken.None);
        kms.Calls.Clear();

        var atV2 = ProviderAtVersion(kms, 2);
        var rotated = await atV2.RewrapAsync(wrappedAtV1, CancellationToken.None);

        Assert.Equal(new[] { "ReEncrypt" }, kms.Calls);
        Assert.DoesNotContain("Decrypt", kms.Calls);
        Assert.Equal(2, rotated.KekVersion);
        Assert.Equal(KeyId, rotated.KekKeyId);
        Assert.NotEqual(wrappedAtV1.CipherBlob, rotated.CipherBlob);
        // The same DEK is recovered from the rotated wrapper.
        Assert.Equal(dek, await atV2.UnwrapAsync(rotated, CancellationToken.None));
    }

    [Fact]
    public async Task Rewrap_WhenAlreadyAtCurrentVersion_MakesNoKmsCalls()
    {
        var kms = new FakeKms();
        var provider = ProviderAtVersion(kms, 2);
        var wrapped = await provider.WrapAsync(RandomNumberGenerator.GetBytes(32), CancellationToken.None);
        kms.Calls.Clear();

        var rotated = await provider.RewrapAsync(wrapped, CancellationToken.None);

        Assert.Empty(kms.Calls);
        Assert.Same(wrapped, rotated);
    }

    [Fact]
    public async Task Unwrap_RejectsWrappedDekWithoutRecordedKeyId()
    {
        var kms = new FakeKms();
        var provider = ProviderAtVersion(kms, 1);
        var wrapped = await provider.WrapAsync(RandomNumberGenerator.GetBytes(32), CancellationToken.None);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => provider.UnwrapAsync(wrapped with { KekKeyId = "" }, CancellationToken.None));
    }
}
