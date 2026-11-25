using TerraformValidation.Application.DTOs;

namespace TerraformValidation.Application.Interfaces;

public interface IReportGenerator
{
    ReportDto Generate(ReportInput input);
    string ToMarkdown(ReportDto report);
    string ToJson(ReportDto report);
    ReportDto ParseJson(string json);
}
