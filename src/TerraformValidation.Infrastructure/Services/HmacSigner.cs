using System.Security.Cryptography;
using System.Text;
using TerraformValidation.Application.Interfaces;

namespace TerraformValidation.Infrastructure.Services;

public class HmacSigner : IHmacSigner
{
    public string Sign(string payload, string secret)
    {
        var keyBytes = Encoding.UTF8.GetBytes(secret);
        var payloadBytes = Encoding.UTF8.GetBytes(payload);
        using var hmac = new HMACSHA256(keyBytes);
        var hash = hmac.ComputeHash(payloadBytes);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    public bool Verify(string payload, string secret, string signature)
    {
        var computed = Sign(payload, secret);
        return string.Equals(computed, signature, StringComparison.OrdinalIgnoreCase);
    }
}
