using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;

namespace TerraformValidation.Api.Extensions;

public static class ControllerPermissionExtensions
{
    public static Guid? GetUserId(this ControllerBase controller)
    {
        var claim = controller.User.FindFirst(ClaimTypes.NameIdentifier)?.Value
                 ?? controller.User.FindFirst("sub")?.Value;
        return Guid.TryParse(claim, out var id) ? id : null;
    }

    public static string? GetOrgId(this ControllerBase controller)
    {
        return controller.HttpContext.Items["OrgId"] as string;
    }

    public static bool IsLocalMode(this ControllerBase controller)
    {
        var config = controller.HttpContext.RequestServices.GetRequiredService<IConfiguration>();
        return (config["Platform:DeploymentMode"] ?? "local").Equals("local", StringComparison.OrdinalIgnoreCase);
    }
}
