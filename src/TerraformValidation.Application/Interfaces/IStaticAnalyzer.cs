using TerraformValidation.Application.DTOs;

namespace TerraformValidation.Application.Interfaces;

public interface IStaticAnalyzer
{
    Task<StaticAnalysisResult> AnalyzeAsync(string sourceDir, CancellationToken ct = default);
}
