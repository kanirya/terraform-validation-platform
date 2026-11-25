namespace TerraformValidation.Application.Interfaces;

public interface IHmacSigner
{
    string Sign(string payload, string secret);
    bool Verify(string payload, string secret, string signature);
}
