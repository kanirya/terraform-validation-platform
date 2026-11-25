namespace TerraformValidation.Domain.Entities;

/// <summary>
/// Structured metadata extracted from a Terraform module archive (input variables,
/// outputs, required providers, and resource types).
/// </summary>
public class ModuleMetadata
{
    public List<ModuleVariable> InputVariables { get; set; } = new();
    public List<ModuleOutput> Outputs { get; set; } = new();
    public List<string> RequiredProviders { get; set; } = new();
    public List<string> ResourceTypes { get; set; } = new();
}

/// <summary>
/// A single input variable declared by a module.
/// </summary>
public class ModuleVariable
{
    public string Name { get; set; } = null!;
    public string Type { get; set; } = "string";
    public string? Description { get; set; }
    public string? Default { get; set; }
}

/// <summary>
/// A single output declared by a module.
/// </summary>
public class ModuleOutput
{
    public string Name { get; set; } = null!;
    public string? Description { get; set; }
}
