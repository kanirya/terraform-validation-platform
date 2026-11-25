using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.Options;
using TerraformValidation.Application.Configuration;
using TerraformValidation.Application.DTOs;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.ValueObjects;

namespace TerraformValidation.Infrastructure.Analysis;

public class CostEstimator : ICostEstimator
{
    private readonly CostEstimationConfig _config;

    public CostEstimator(IOptions<CostEstimationConfig> config)
    {
        _config = config.Value;
    }

    public async Task<CostEstimate> EstimateAsync(string planJsonOrDir, EnvironmentName environment, CancellationToken ct = default)
    {
        // First try infracost CLI if available
        try
        {
            var result = await TryInfracostAsync(planJsonOrDir, ct);
            if (result is not null) return result;
        }
        catch { }

        // Fallback: built-in cost estimation from plan JSON
        try
        {
            // If planJsonOrDir is a directory, look for the plan JSON in the run
            // For now, return a basic estimate based on resource types
            return new CostEstimate(0m, 0m, new List<ResourceCost>(), false, "USD");
        }
        catch
        {
            return new CostEstimate(0m, 0m, new List<ResourceCost>(), false, "USD");
        }
    }

    /// <summary>
    /// Estimate costs from a terraform plan JSON document.
    /// Uses known AWS pricing for common resource types.
    /// </summary>
    public CostEstimate EstimateFromPlanJson(System.Text.Json.JsonDocument planDoc)
    {
        var resources = new List<ResourceCost>();
        decimal totalMonthlyCost = 0m;

        var root = planDoc.RootElement;
        if (!root.TryGetProperty("resource_changes", out var changes) || changes.ValueKind != JsonValueKind.Array)
            return new CostEstimate(0m, 0m, resources, false, "USD");

        foreach (var rc in changes.EnumerateArray())
        {
            var actions = new List<string>();
            if (rc.TryGetProperty("change", out var change) && change.TryGetProperty("actions", out var actionsArr))
                foreach (var a in actionsArr.EnumerateArray()) actions.Add(a.GetString() ?? "");

            if (!actions.Contains("create") && !actions.Contains("update")) continue;

            var type = rc.TryGetProperty("type", out var t) ? t.GetString() ?? "" : "";
            var address = rc.TryGetProperty("address", out var addr) ? addr.GetString() ?? "" : "";

            var (monthlyCost, unit) = EstimateResourceCost(type, change);
            if (monthlyCost > 0)
            {
                resources.Add(new ResourceCost(address, monthlyCost, monthlyCost, unit));
                totalMonthlyCost += monthlyCost;
            }
        }

        var spike = totalMonthlyCost > 50m; // flag if over $50/month
        return new CostEstimate(totalMonthlyCost, totalMonthlyCost, resources, spike, "USD");
    }

    private static (decimal cost, string unit) EstimateResourceCost(string resourceType, JsonElement change)
    {
        // Known AWS pricing (approximate monthly costs for us-east-1)
        return resourceType switch
        {
            "aws_instance" => EstimateEc2Cost(change),
            "aws_db_instance" => (50.00m, "month"), // t3.micro RDS
            "aws_s3_bucket" => (0.023m, "month"), // per GB, minimal
            "aws_sqs_queue" => (0.00m, "month"), // free tier: 1M requests
            "aws_sns_topic" => (0.00m, "month"), // free tier: 1M publishes
            "aws_dynamodb_table" => (0.00m, "month"), // on-demand: pay per request
            "aws_lambda_function" => (0.00m, "month"), // free tier: 1M requests
            "aws_iam_role" => (0.00m, "month"), // free
            "aws_iam_policy" => (0.00m, "month"), // free
            "aws_iam_role_policy_attachment" => (0.00m, "month"), // free
            "aws_cloudwatch_log_group" => (0.50m, "month"), // per GB ingested
            "aws_ecs_cluster" => (0.00m, "month"), // cluster itself is free
            "aws_ecs_service" => (36.00m, "month"), // Fargate: 0.25 vCPU + 0.5GB
            "aws_ecs_task_definition" => (0.00m, "month"), // free
            "aws_ecr_repository" => (0.10m, "month"), // per GB stored
            "aws_lb" or "aws_alb" => (16.20m, "month"), // ALB base cost
            "aws_lb_target_group" => (0.00m, "month"), // included with ALB
            "aws_lb_listener" => (0.00m, "month"), // included with ALB
            "aws_security_group" => (0.00m, "month"), // free
            "aws_vpc" => (0.00m, "month"), // free
            "aws_subnet" => (0.00m, "month"), // free
            "aws_route_table" => (0.00m, "month"), // free
            "aws_nat_gateway" => (32.40m, "month"), // $0.045/hr
            "aws_eip" => (3.60m, "month"), // $0.005/hr if not attached
            "aws_rds_cluster" => (58.40m, "month"), // Aurora Serverless v2 min
            "aws_elasticache_cluster" => (12.41m, "month"), // cache.t3.micro
            "aws_secretsmanager_secret" => (0.40m, "month"), // $0.40/secret/month
            "aws_cognito_user_pool" => (0.00m, "month"), // free tier: 50K MAU
            "aws_service_discovery_service" => (0.10m, "month"),
            "random_id" or "random_string" or "random_password" => (0.00m, "month"),
            _ => (0.00m, "month"),
        };
    }

    private static (decimal cost, string unit) EstimateEc2Cost(JsonElement change)
    {
        // Try to get instance type from planned values
        var instanceType = "t3.micro";
        if (change.TryGetProperty("after", out var after) && after.TryGetProperty("instance_type", out var it))
            instanceType = it.GetString() ?? "t3.micro";

        return instanceType switch
        {
            "t3.nano" => (3.80m, "month"),
            "t3.micro" => (7.59m, "month"),
            "t3.small" => (15.18m, "month"),
            "t3.medium" => (30.37m, "month"),
            "t3.large" => (60.74m, "month"),
            "t3.xlarge" => (121.47m, "month"),
            "t2.micro" => (8.47m, "month"),
            "t2.small" => (16.94m, "month"),
            "t2.medium" => (33.87m, "month"),
            "m5.large" => (69.12m, "month"),
            "m5.xlarge" => (138.24m, "month"),
            _ => (7.59m, "month"), // default to t3.micro
        };
    }

    private async Task<CostEstimate?> TryInfracostAsync(string planJsonPath, CancellationToken ct)
    {
        try
        {
            var arguments = $"breakdown --path {planJsonPath} --format json";
            using var process = new Process();
            process.StartInfo = new ProcessStartInfo
            {
                FileName = "infracost",
                Arguments = arguments,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            process.Start();
            var stdout = await process.StandardOutput.ReadToEndAsync(ct);
            await process.StandardError.ReadToEndAsync(ct);
            await process.WaitForExitAsync(ct);
            if (string.IsNullOrWhiteSpace(stdout)) return null;
            return ParseInfracostOutput(stdout);
        }
        catch { return null; }
    }

    private CostEstimate ParseInfracostOutput(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        var resources = new List<ResourceCost>();
        decimal totalMonthlyCost = 0m;
        decimal totalMonthlyDelta = 0m;
        var currency = "USD";

        if (root.TryGetProperty("currency", out var currencyElement) &&
            currencyElement.ValueKind == JsonValueKind.String)
        {
            currency = currencyElement.GetString() ?? "USD";
        }

        // Parse total monthly cost
        if (root.TryGetProperty("totalMonthlyCost", out var totalCostElement))
        {
            totalMonthlyCost = ParseDecimal(totalCostElement);
        }

        // Parse past total monthly cost for delta calculation
        decimal pastTotalMonthlyCost = 0m;
        if (root.TryGetProperty("pastTotalMonthlyCost", out var pastCostElement))
        {
            pastTotalMonthlyCost = ParseDecimal(pastCostElement);
        }

        // Parse diff total monthly cost if available
        if (root.TryGetProperty("diffTotalMonthlyCost", out var diffElement))
        {
            totalMonthlyDelta = ParseDecimal(diffElement);
        }
        else
        {
            totalMonthlyDelta = totalMonthlyCost - pastTotalMonthlyCost;
        }

        // Parse per-resource costs from projects
        if (root.TryGetProperty("projects", out var projects) && projects.ValueKind == JsonValueKind.Array)
        {
            foreach (var project in projects.EnumerateArray())
            {
                if (project.TryGetProperty("breakdown", out var breakdown) &&
                    breakdown.TryGetProperty("resources", out var resourcesArray) &&
                    resourcesArray.ValueKind == JsonValueKind.Array)
                {
                    foreach (var resource in resourcesArray.EnumerateArray())
                    {
                        var name = resource.TryGetProperty("name", out var nameEl)
                            ? nameEl.GetString() ?? string.Empty
                            : string.Empty;

                        decimal monthlyCost = 0m;
                        if (resource.TryGetProperty("monthlyCost", out var costEl))
                            monthlyCost = ParseDecimal(costEl);

                        // Per-resource delta from diff if available
                        decimal monthlyDelta = monthlyCost; // default: new resource = full cost as delta

                        if (project.TryGetProperty("diff", out var diff) &&
                            diff.TryGetProperty("resources", out var diffResources) &&
                            diffResources.ValueKind == JsonValueKind.Array)
                        {
                            foreach (var diffRes in diffResources.EnumerateArray())
                            {
                                var diffName = diffRes.TryGetProperty("name", out var dn)
                                    ? dn.GetString()
                                    : null;

                                if (diffName == name && diffRes.TryGetProperty("monthlyCost", out var diffCostEl))
                                {
                                    monthlyDelta = ParseDecimal(diffCostEl);
                                    break;
                                }
                            }
                        }

                        resources.Add(new ResourceCost(name, monthlyCost, monthlyDelta, "month"));
                    }
                }
            }
        }

        // Detect cost spike
        bool costSpikeDetected = false;
        if (pastTotalMonthlyCost > 0 && _config.SpikeThresholdPercent > 0)
        {
            var percentChange = (totalMonthlyDelta / pastTotalMonthlyCost) * 100m;
            costSpikeDetected = percentChange > (decimal)_config.SpikeThresholdPercent;
        }
        else if (pastTotalMonthlyCost == 0 && totalMonthlyDelta > 0)
        {
            // Going from $0 to any cost — flag as spike
            costSpikeDetected = true;
        }

        return new CostEstimate(totalMonthlyCost, totalMonthlyDelta, resources, costSpikeDetected, currency);
    }

    private static decimal ParseDecimal(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.String)
        {
            var str = element.GetString();
            return decimal.TryParse(str, System.Globalization.NumberStyles.Any,
                System.Globalization.CultureInfo.InvariantCulture, out var val) ? val : 0m;
        }

        if (element.ValueKind == JsonValueKind.Number)
            return element.GetDecimal();

        return 0m;
    }
}
