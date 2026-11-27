using System.Text.Json.Nodes;
using TerraformValidation.Application.DTOs;
using TerraformValidation.Infrastructure.Analysis;
using TerraformValidation.Infrastructure.Execution;
using TerraformValidation.Infrastructure.Services;

namespace TerraformValidation.UnitTests.CodeReviewFixes;

/// <summary>Sensitive values must not survive into stored plans, logs or AI prompts.</summary>
public class PlanAndSecretMaskingTests
{
    private const string Plan = """
    {
      "format_version": "1.2",
      "variables": { "db_password": { "value": "hunter2-secret" }, "region": { "value": "us-east-1" } },
      "configuration": { "root_module": { "variables": { "db_password": { "sensitive": true }, "region": {} } } },
      "resource_changes": [
        {
          "address": "aws_db_instance.main",
          "type": "aws_db_instance",
          "change": {
            "actions": ["create"],
            "before": null,
            "after": { "password": "hunter2-secret", "username": "admin", "tags": { "token": "t0ken-value", "env": "dev" }, "list": ["a", "b-secret"] },
            "after_sensitive": { "password": true, "tags": { "token": true }, "list": [false, true] }
          }
        }
      ],
      "output_changes": { "conn": { "before": null, "after": "postgres://u:p@h/db", "after_sensitive": true } },
      "planned_values": {
        "outputs": { "conn": { "sensitive": true, "value": "postgres://u:p@h/db" } },
        "root_module": {
          "resources": [ { "address": "aws_db_instance.main", "values": { "password": "hunter2-secret", "username": "admin" }, "sensitive_values": { "password": true } } ],
          "child_modules": [ { "resources": [ { "values": { "secret": "child-secret" }, "sensitive_values": { "secret": true } } ] } ]
        }
      }
    }
    """;

    [Fact]
    public void Masker_ReplacesEveryMarkedValue_AndKeepsTheRest()
    {
        var masked = PlanSensitiveValueMasker.Mask(Plan)!;

        Assert.DoesNotContain("hunter2-secret", masked);
        Assert.DoesNotContain("t0ken-value", masked);
        Assert.DoesNotContain("b-secret", masked);
        Assert.DoesNotContain("postgres://u:p@h/db", masked);
        Assert.DoesNotContain("child-secret", masked);

        var root = JsonNode.Parse(masked)!;
        var after = root["resource_changes"]![0]!["change"]!["after"]!;
        Assert.Equal("admin", after["username"]!.GetValue<string>());
        Assert.Equal("dev", after["tags"]!["env"]!.GetValue<string>());
        Assert.Equal("a", after["list"]![0]!.GetValue<string>());
        Assert.Equal("us-east-1", root["variables"]!["region"]!["value"]!.GetValue<string>());
        Assert.Equal(PlanSensitiveValueMasker.Placeholder, after["password"]!.GetValue<string>());
    }

    [Fact]
    public void Masker_LeavesAbsentMembersAbsent_AndRejectsNonPlans()
    {
        var masked = PlanSensitiveValueMasker.Mask("""{"resource_changes":[{"change":{"actions":["delete"],"before":{"a":1},"before_sensitive":{}}}]}""")!;
        Assert.False(JsonNode.Parse(masked)!["resource_changes"]![0]!["change"]!.AsObject().ContainsKey("after"));
        Assert.Null(PlanSensitiveValueMasker.Mask("not json"));
        Assert.Null(PlanSensitiveValueMasker.Mask("[1,2]"));
    }

    [Fact]
    public void OutputScrubber_MasksKnownSecretsAndAwsKeyPatterns()
    {
        var scrubber = new OutputScrubber(new[] { "super-secret-value", "abc" /* too short, ignored */ });
        var text = scrubber.Scrub("password=super-secret-value key=AKIAABCDEFGHIJKLMNOP abc");
        Assert.DoesNotContain("super-secret-value", text);
        Assert.DoesNotContain("AKIAABCDEFGHIJKLMNOP", text);
        Assert.EndsWith("abc", text);
    }

    [Fact]
    public void EnvironmentBuilder_LogsKeysOnly_UsesPrivateConfigDir_AndCleansUp()
    {
        var vars = new ExecutionVariables(
            new Dictionary<string, string> { ["db_password"] = "pw-123456" },
            new Dictionary<string, string> { ["AWS_ACCESS_KEY_ID"] = "AKIAABCDEFGHIJKLMNOP", ["AWS_SECRET_ACCESS_KEY"] = "secret-key-value-123", ["AWS_DEFAULT_REGION"] = "eu-west-1" },
            new HashSet<string> { "db_password" });

        using var a = ExecutionEnvironmentBuilder.Build(vars, Domain.ValueObjects.ExecutionMode.PlanOnly,
            new() { EnableLocalstack = false }, new(), Guid.NewGuid().ToString("N"));
        using var b = ExecutionEnvironmentBuilder.Build(vars, Domain.ValueObjects.ExecutionMode.PlanOnly,
            new() { EnableLocalstack = false }, new(), Guid.NewGuid().ToString("N"));

        Assert.NotEqual(a.AwsConfigDirectory, b.AwsConfigDirectory);
        Assert.All(a.LogLines, line => Assert.DoesNotContain("secret-key-value-123", line));
        Assert.All(a.LogLines, line => Assert.DoesNotContain("pw-123456", line));
        Assert.Equal("eu-west-1", a.Variables["TF_VAR_region"]);
        Assert.Equal("secret-key-value-123", a.Variables["TF_VAR_secret_key"]);
        Assert.DoesNotContain("secret-key-value-123", a.Scrubber.Scrub("leak secret-key-value-123"));

        var dir = a.AwsConfigDirectory!;
        Assert.True(Directory.Exists(dir));
        a.Dispose();
        Assert.False(Directory.Exists(dir));
    }

    [Fact]
    public void EnvironmentBuilder_LocalStackMode_NeverPassesRealCredentials()
    {
        var vars = new ExecutionVariables(
            new Dictionary<string, string>(),
            new Dictionary<string, string> { ["AWS_ACCESS_KEY_ID"] = "AKIAREALKEY000000000", ["AWS_SECRET_ACCESS_KEY"] = "real-secret" },
            new HashSet<string>());

        using var env = ExecutionEnvironmentBuilder.Build(vars, Domain.ValueObjects.ExecutionMode.LocalApply,
            new() { EnableLocalstack = true }, new() { Endpoint = "http://localhost:4566", Region = "us-east-1" }, Guid.NewGuid().ToString("N"));

        Assert.True(env.UsesLocalStack);
        Assert.Equal("test", env.Variables["AWS_ACCESS_KEY_ID"]);
        Assert.Equal("test", env.Variables["TF_VAR_secret_key"]);
        Assert.Equal("http://localhost:4566", env.Variables["AWS_ENDPOINT_URL"]);
        Assert.DoesNotContain(env.Variables.Values, v => v.Contains("real-secret"));
    }

    [Fact]
    public void AiRedactor_RemovesSensitiveStateValues()
    {
        const string state = """
        {
          "version": 4,
          "outputs": { "db_password": { "value": "out-secret", "sensitive": true }, "endpoint": { "value": "db.example.com" } },
          "resources": [ {
            "mode": "managed", "type": "aws_db_instance", "name": "main",
            "instances": [ {
              "attributes": { "id": "db-1", "password": "attr-secret", "nested": { "value": "path-secret" }, "engine": "postgres" },
              "sensitive_attributes": [ [ { "type": "get_attr", "value": "nested" }, { "type": "get_attr", "value": "value" } ] ],
              "private": "cHJpdmF0ZS1kYXRh"
            } ]
          } ]
        }
        """;

        var redacted = AiContextRedactor.RedactState(state)!;
        Assert.DoesNotContain("out-secret", redacted);
        Assert.DoesNotContain("attr-secret", redacted);
        Assert.DoesNotContain("path-secret", redacted);
        Assert.DoesNotContain("cHJpdmF0ZS1kYXRh", redacted);
        Assert.Contains("db.example.com", redacted);
        Assert.Contains("postgres", redacted);
        Assert.Null(AiContextRedactor.RedactState("{broken"));
    }

    [Fact]
    public void AiRedactor_MasksSecretLookingTfvars()
    {
        var hcl = AiContextRedactor.RedactTfvars("region = \"us-east-1\"\ndb_password = \"tfvars-secret\"\n", "prod.tfvars");
        Assert.DoesNotContain("tfvars-secret", hcl);
        Assert.Contains("us-east-1", hcl);

        var json = AiContextRedactor.RedactTfvars("""{"api_token":"json-secret","size":"small"}""", "x.tfvars.json");
        Assert.DoesNotContain("json-secret", json);
        Assert.Contains("small", json);
    }

    [Fact]
    public void PolicyResult_IncludesEveryFailedRule()
    {
        var evaluation = new PolicyEvaluationResult("hard_mandatory_failed",
            new List<PolicyRuleEvaluation>
            {
                new(Guid.NewGuid(), "set", Guid.NewGuid(), "no-public-s3", "attribute_check", "hard-mandatory", false, "aws_s3_bucket.logs", "Bucket is public"),
                new(Guid.NewGuid(), "set", Guid.NewGuid(), "tags", "required_tags", "advisory", true, null, null),
            }, 2, 1, 0, 0, 1);

        var result = ReportPersistence.ToPolicyResult(evaluation)!;
        Assert.False(result.Compliant);
        var violation = Assert.Single(result.Violations);
        Assert.Equal("no-public-s3", violation.RuleName);
        Assert.Equal("aws_s3_bucket.logs", violation.Resource);
        Assert.Equal("hard-mandatory", violation.Severity);
    }
}
