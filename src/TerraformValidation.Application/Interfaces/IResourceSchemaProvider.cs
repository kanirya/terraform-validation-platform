namespace TerraformValidation.Application.Interfaces;

public interface IResourceSchemaProvider
{
    ResourceSchema? GetSchema(string resourceType);
    List<ResourceSchema> GetAllSchemas();
    List<ResourceSchema> GetSchemasByCategory(string category);
    List<string> GetCategories();
}

public class ResourceSchema
{
    public string ResourceType { get; set; } = null!; // e.g. aws_instance
    public string DisplayName { get; set; } = null!; // e.g. EC2 Instance
    public string Category { get; set; } = null!; // e.g. Compute
    public string IconKey { get; set; } = null!; // e.g. ec2
    public string Description { get; set; } = null!;
    public List<ResourcePropertySchema> Properties { get; set; } = new();
    public List<string> AllowedEdgeTargets { get; set; } = new(); // resource types this can connect to
    public bool IsContainer { get; set; } // e.g. VPC, Subnet can contain other resources
}

public class ResourcePropertySchema
{
    public string Name { get; set; } = null!; // e.g. instance_type
    public string DisplayName { get; set; } = null!; // e.g. Instance Type
    public string Type { get; set; } = null!; // string, number, bool, select, tags, list
    public bool Required { get; set; }
    public string? DefaultValue { get; set; }
    public string? Description { get; set; }
    public string? Placeholder { get; set; }
    public List<string>? Options { get; set; } // For select type
    public string? ValidationRegex { get; set; }
    public bool IsVariable { get; set; } // If true, extract as tf variable
    public bool Sensitive { get; set; } // If true, extract as a sensitive tf variable and never emit a literal
    public string? Group { get; set; } // UI grouping (e.g. "Network", "Storage", "Tags")
}
