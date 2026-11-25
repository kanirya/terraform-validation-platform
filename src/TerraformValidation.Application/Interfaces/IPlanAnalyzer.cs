using System.Text.Json;
using TerraformValidation.Application.DTOs;

namespace TerraformValidation.Application.Interfaces;

public interface IPlanAnalyzer
{
    PlanAnalysis Analyze(JsonDocument planJson);
    string SerializeAnalysis(PlanAnalysis analysis);
    PlanAnalysis ParseAnalysis(string json);
}
