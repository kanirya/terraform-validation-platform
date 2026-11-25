using System.Text.RegularExpressions;

namespace TerraformValidation.Infrastructure.Services;

public static partial class SanitizeHelper
{
    private const string Redacted = "[REDACTED]";

    // AWS Access Key ID: starts with AKIA followed by 16 alphanumeric chars
    [GeneratedRegex(@"AKIA[0-9A-Z]{16}", RegexOptions.Compiled)]
    private static partial Regex AwsAccessKeyPattern();

    // AWS Secret Access Key: 40-char base64-like string
    [GeneratedRegex(@"(?<=[^A-Za-z0-9/+=]|^)[A-Za-z0-9/+=]{40}(?=[^A-Za-z0-9/+=]|$)", RegexOptions.Compiled)]
    private static partial Regex AwsSecretKeyPattern();

    // STS Session Token: long base64 string typically starting with FwoGZX or IQoJ
    [GeneratedRegex(@"(?:FwoGZX|IQoJ)[A-Za-z0-9/+=]{100,}", RegexOptions.Compiled)]
    private static partial Regex StsSessionTokenPattern();

    // Terraform state file contents (JSON with terraform_version key)
    [GeneratedRegex(@"\{[^{}]*""terraform_version""[^{}]*\}", RegexOptions.Compiled | RegexOptions.Singleline)]
    private static partial Regex TerraformStatePattern();

    public static string Sanitize(string input)
    {
        if (string.IsNullOrEmpty(input))
            return input;

        var result = AwsAccessKeyPattern().Replace(input, Redacted);
        result = StsSessionTokenPattern().Replace(result, Redacted);
        result = TerraformStatePattern().Replace(result, Redacted);
        result = AwsSecretKeyPattern().Replace(result, Redacted);

        return result;
    }
}
