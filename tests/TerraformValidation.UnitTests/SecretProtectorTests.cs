using System.Security.Cryptography;
using Microsoft.Extensions.Logging.Abstractions;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Infrastructure.Secrets;

namespace TerraformValidation.UnitTests;

/// <summary>
/// Unit tests for <see cref="SecretProtector"/> envelope encryption (Requirements 12.1, 12.3,
/// 12.4, 12.5). The local development KMS provider supplies a real KEK so the full
/// wrap/unwrap path is exercised without an external key service.
/// </summary>
public class SecretProtectorTests
{
    private static SecretProtector NewProtector() => new(
        new LocalDevKmsProvider(
            new TerraformValidation.Application.Configuration.Secrets { KekKeyId = "unit-test-kek" },
            NullLogger<LocalDevKmsProvider>.Instance),
        NullLogger<SecretProtector>.Instance);

    [Theory]
    [InlineData("hunter2")]
    [InlineData("")]
    [InlineData("sk-live-0123456789abcdef-with-symbols_!@#$%^&*()")]
    [InlineData("клавиатура 🔐 密码")]
    public async Task Protect_Then_Unprotect_RoundTripsPlaintext(string plaintext)
    {
        var protector = NewProtector();

        var protected1 = await protector.ProtectAsync(plaintext, CancellationToken.None);
        var recovered = await protector.UnprotectAsync(protected1, CancellationToken.None);

        Assert.Equal(plaintext, recovered);
    }

    [Fact]
    public async Task Protect_PersistsOnlyCiphertextNonceTagAndWrappedDek()
    {
        var protector = NewProtector();

        var result = await protector.ProtectAsync("api-key-value", CancellationToken.None);

        Assert.Equal(12, result.Nonce.Length);      // 96-bit AES-GCM nonce
        Assert.Equal(16, result.AuthTag.Length);    // 128-bit AES-GCM tag
        Assert.NotEmpty(result.Ciphertext);
        Assert.NotEmpty(result.WrappedDek.CipherBlob);
        Assert.Equal("unit-test-kek", result.WrappedDek.KekKeyId);
        Assert.True(result.WrappedDek.KekVersion >= 1);
        // The ciphertext must not leak the plaintext bytes.
        Assert.NotEqual("api-key-value", System.Text.Encoding.UTF8.GetString(result.Ciphertext));
    }

    [Fact]
    public async Task Protect_UsesFreshDekPerSecret_NoStaticKey()
    {
        var protector = NewProtector();

        var a = await protector.ProtectAsync("same-secret", CancellationToken.None);
        var b = await protector.ProtectAsync("same-secret", CancellationToken.None);

        // Identical plaintext must never produce identical key material or ciphertext.
        Assert.NotEqual(a.WrappedDek.CipherBlob, b.WrappedDek.CipherBlob);
        Assert.NotEqual(a.Nonce, b.Nonce);
        Assert.NotEqual(a.Ciphertext, b.Ciphertext);
    }

    [Fact]
    public async Task Unprotect_RejectsTamperedCiphertext()
    {
        var protector = NewProtector();
        var result = await protector.ProtectAsync("do-not-tamper", CancellationToken.None);

        var tampered = (byte[])result.Ciphertext.Clone();
        tampered[0] ^= 0xFF;

        await Assert.ThrowsAsync<AuthenticationTagMismatchException>(
            () => protector.UnprotectAsync(result with { Ciphertext = tampered }, CancellationToken.None));
    }

    [Fact]
    public async Task Rewrap_LeavesCiphertextUntouched_AndPlaintextRecoverable()
    {
        var protector = NewProtector();
        var original = await protector.ProtectAsync("rotate-me", CancellationToken.None);

        var rewrapped = await protector.RewrapAsync(original, CancellationToken.None);

        Assert.Same(original.Ciphertext, rewrapped.Ciphertext);
        Assert.Same(original.Nonce, rewrapped.Nonce);
        Assert.Same(original.AuthTag, rewrapped.AuthTag);
        Assert.Equal("rotate-me", await protector.UnprotectAsync(rewrapped, CancellationToken.None));
    }
}
