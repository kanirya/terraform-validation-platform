namespace TerraformValidation.Domain.ValueObjects;

public static class PasswordValidator
{
    public static bool IsValid(string? password)
        => !string.IsNullOrEmpty(password)
           && password.Length >= 8
           && password.Any(char.IsUpper)
           && password.Any(char.IsLower)
           && password.Any(char.IsDigit);
}
