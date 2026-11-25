using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.Interfaces;

namespace TerraformValidation.Api.Controllers;

[ApiController]
[Route("api/v1/workspaces/{workspaceId}/code")]
[Authorize(Policy = "OperatorOrAdmin")]
public class CodeController : ControllerBase
{
    private readonly IWorkspaceRepository _workspaceRepo;
    private readonly IAiService _aiService;
    private readonly IWorkspacePathResolver _pathResolver;
    private readonly ITerraformValidateService _validateService;
    private readonly ILogger<CodeController> _logger;

    public CodeController(
        IWorkspaceRepository workspaceRepo,
        IAiService aiService,
        IWorkspacePathResolver pathResolver,
        ITerraformValidateService validateService,
        ILogger<CodeController> logger)
    {
        _workspaceRepo = workspaceRepo;
        _aiService = aiService;
        _pathResolver = pathResolver;
        _validateService = validateService;
        _logger = logger;
    }

    /// <summary>
    /// Runs <c>terraform validate</c> scoped to the workspace and returns diagnostics shaped to the
    /// frontend <c>Diagnostic</c> contract consumed by the Problems panel's <c>extraDiagnostics</c>
    /// prop. Returns an empty collection when the configuration is clean, and a typed error result
    /// (HTTP 422) when validate cannot run (Requirements 19.1, 19.2, 19.4, 19.5).
    /// </summary>
    [HttpGet("validate")]
    public async Task<IActionResult> Validate(Guid workspaceId, CancellationToken ct)
    {
        var result = await _validateService.ValidateAsync(workspaceId, ct);

        if (!result.Success)
            return UnprocessableEntity(new { error = result.Error });

        return Ok(new { diagnostics = result.Diagnostics });
    }

    [HttpGet("files")]
    public async Task<IActionResult> ListFiles(Guid workspaceId, CancellationToken ct)
    {
        var workspace = await _workspaceRepo.GetByIdAsync(workspaceId, ct);
        if (workspace is null) return NotFound();

        var dir = _pathResolver.ResolveWorkspaceDirectory(workspace.Id, workspace.TerraformDirectoryPath);
        if (!Directory.Exists(dir)) return Ok(Array.Empty<object>());

        var entries = BuildFileTree(dir, dir);
        return Ok(entries);
    }

    [HttpGet("file")]
    public async Task<IActionResult> ReadFile(Guid workspaceId, [FromQuery] string path, CancellationToken ct)
    {
        var workspace = await _workspaceRepo.GetByIdAsync(workspaceId, ct);
        if (workspace is null) return NotFound();

        var dir = _pathResolver.ResolveWorkspaceDirectory(workspace.Id, workspace.TerraformDirectoryPath);

        // Security: ensure path stays within workspace directory
        if (!_pathResolver.TryResolvePath(dir, path, out var filePath))
            return BadRequest(new { error = "Path traversal not allowed" });

        if (!System.IO.File.Exists(filePath))
            return NotFound(new { error = "File not found" });

        var content = await System.IO.File.ReadAllTextAsync(filePath, ct);
        return Ok(new { content, path, language = DetectLanguage(path) });
    }

    [HttpPut("file")]
    public async Task<IActionResult> WriteFile(Guid workspaceId, [FromBody] WriteFileRequest req, CancellationToken ct)
    {
        var workspace = await _workspaceRepo.GetByIdAsync(workspaceId, ct);
        if (workspace is null) return NotFound();

        var dir = _pathResolver.ResolveWorkspaceDirectory(workspace.Id, workspace.TerraformDirectoryPath);

        // Security check
        if (!_pathResolver.TryResolvePath(dir, req.Path, out var filePath))
            return BadRequest(new { error = "Path traversal not allowed" });

        // Create directory if needed
        var parentDir = Path.GetDirectoryName(filePath);
        if (parentDir != null && !Directory.Exists(parentDir))
            Directory.CreateDirectory(parentDir);

        await System.IO.File.WriteAllTextAsync(filePath, req.Content, ct);
        _logger.LogInformation("File saved: {Path} in workspace {WorkspaceId}", req.Path, workspaceId);
        return Ok(new { saved = true, path = req.Path });
    }

    [HttpPost("file")]
    public async Task<IActionResult> CreateFile(Guid workspaceId, [FromBody] CreateFileRequest req, CancellationToken ct)
    {
        var workspace = await _workspaceRepo.GetByIdAsync(workspaceId, ct);
        if (workspace is null) return NotFound();

        var dir = _pathResolver.ResolveWorkspaceDirectory(workspace.Id, workspace.TerraformDirectoryPath);

        if (!_pathResolver.TryResolvePath(dir, req.Path, out var filePath, allowWorkspaceRoot: false))
            return BadRequest(new { error = "Path traversal not allowed" });

        if (System.IO.File.Exists(filePath))
            return Conflict(new { error = "File already exists" });

        var parentDir = Path.GetDirectoryName(filePath);
        if (parentDir != null && !Directory.Exists(parentDir))
            Directory.CreateDirectory(parentDir);

        await System.IO.File.WriteAllTextAsync(filePath, req.Content ?? "", ct);
        return Ok(new { created = true, path = req.Path });
    }

    [HttpPost("folder")]
    public async Task<IActionResult> CreateFolder(Guid workspaceId, [FromBody] CreateFolderRequest req, CancellationToken ct)
    {
        var workspace = await _workspaceRepo.GetByIdAsync(workspaceId, ct);
        if (workspace is null) return NotFound();

        var dir = _pathResolver.ResolveWorkspaceDirectory(workspace.Id, workspace.TerraformDirectoryPath);

        if (!_pathResolver.TryResolvePath(dir, req.Path, out var folderPath, allowWorkspaceRoot: false))
            return BadRequest(new { error = "Path traversal not allowed" });

        if (Directory.Exists(folderPath))
            return Conflict(new { error = "Folder already exists" });

        Directory.CreateDirectory(folderPath);
        return Ok(new { created = true, path = req.Path });
    }

    [HttpDelete("file")]
    public async Task<IActionResult> DeleteFile(Guid workspaceId, [FromQuery] string path, CancellationToken ct)
    {
        var workspace = await _workspaceRepo.GetByIdAsync(workspaceId, ct);
        if (workspace is null) return NotFound();

        var dir = _pathResolver.ResolveWorkspaceDirectory(workspace.Id, workspace.TerraformDirectoryPath);

        if (!_pathResolver.TryResolvePath(dir, path, out var filePath, allowWorkspaceRoot: false))
            return BadRequest(new { error = "Path traversal not allowed" });

        if (System.IO.File.Exists(filePath)) System.IO.File.Delete(filePath);
        else if (Directory.Exists(filePath)) Directory.Delete(filePath, recursive: true);
        else return NotFound();

        return Ok(new { deleted = true, path });
    }

    [HttpPost("rename")]
    public async Task<IActionResult> Rename(Guid workspaceId, [FromBody] RenameRequest req, CancellationToken ct)
    {
        var workspace = await _workspaceRepo.GetByIdAsync(workspaceId, ct);
        if (workspace is null) return NotFound();

        var dir = _pathResolver.ResolveWorkspaceDirectory(workspace.Id, workspace.TerraformDirectoryPath);

        if (!_pathResolver.TryResolvePath(dir, req.OldPath, out var oldPath, allowWorkspaceRoot: false) ||
            !_pathResolver.TryResolvePath(dir, req.NewPath, out var newPath, allowWorkspaceRoot: false))
            return BadRequest(new { error = "Path traversal not allowed" });

        if (System.IO.File.Exists(oldPath)) System.IO.File.Move(oldPath, newPath);
        else if (Directory.Exists(oldPath)) Directory.Move(oldPath, newPath);
        else return NotFound();

        return Ok(new { renamed = true, oldPath = req.OldPath, newPath = req.NewPath });
    }

    [HttpPost("suggest")]
    public async Task<IActionResult> Suggest(Guid workspaceId, [FromBody] SuggestRequest req, CancellationToken ct)
    {
        var workspace = await _workspaceRepo.GetByIdAsync(workspaceId, ct);
        if (workspace is null) return NotFound();

        var systemPrompt = $"You are an expert Terraform engineer. The user has a file '{req.Path}' with the following content. Apply the requested change and return the modified file. Respond ONLY with the complete modified file content, no explanation.";
        var userPrompt = $"File content:\n```\n{req.Content}\n```\n\nRequested change: {req.Prompt}";

        var response = await _aiService.ChatAsync($"{systemPrompt}\n\n{userPrompt}", req.Content, null, ct);

        // Extract code from response
        var modified = ExtractCode(response.Response) ?? response.Response;
        var description = req.Prompt;

        return Ok(new
        {
            diff = new { original = req.Content, modified, description },
            suggestions = Array.Empty<object>()
        });
    }

    [HttpPost("complete")]
    public async Task<IActionResult> Complete(Guid workspaceId, [FromBody] CompleteRequest req, CancellationToken ct)
    {
        var workspace = await _workspaceRepo.GetByIdAsync(workspaceId, ct);
        if (workspace is null) return NotFound();

        try
        {
            var document = req.Document ?? string.Empty;

            // Split the document at the cursor so the AI sees what comes before and after.
            var (before, after) = SplitAtCursor(document, req.Line, req.Column);

            var prompt =
                "You are an inline code-completion engine for Terraform/HCL. " +
                "Continue the code at the <CURSOR> marker. " +
                "Respond ONLY with the raw text that should be inserted at the cursor - " +
                "no explanation, no markdown fences, no surrounding quotes. " +
                "Keep the completion short (a single statement, line, or small block).\n\n" +
                $"```hcl\n{before}<CURSOR>{after}\n```";

            var response = await _aiService.ChatAsync(prompt, document, null, ct);

            var completion = CleanCompletion(response?.Response);
            return Ok(new { completion });
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Inline completion failed for workspace {WorkspaceId}", workspaceId);
            return Ok(new { completion = "" });
        }
    }

    private static (string Before, string After) SplitAtCursor(string document, int line, int column)
    {
        if (string.IsNullOrEmpty(document)) return (string.Empty, string.Empty);

        var lines = document.Split('\n');
        if (line < 0) line = 0;
        if (line >= lines.Length) line = lines.Length - 1;

        var offset = 0;
        for (var i = 0; i < line; i++)
            offset += lines[i].Length + 1; // +1 for the '\n' removed by Split

        var col = Math.Clamp(column, 0, lines[line].Length);
        offset += col;
        offset = Math.Clamp(offset, 0, document.Length);

        return (document[..offset], document[offset..]);
    }

    private static string CleanCompletion(string? response)
    {
        if (string.IsNullOrWhiteSpace(response)) return string.Empty;

        var text = response.Trim();

        // Strip a fenced code block if the model wrapped the completion in one.
        if (text.StartsWith("```"))
        {
            var extracted = ExtractCode(text);
            if (!string.IsNullOrEmpty(extracted)) text = extracted;
        }

        return text;
    }

    private static List<object> BuildFileTree(string rootDir, string currentDir)
    {
        var entries = new List<object>();

        // Directories first
        foreach (var subDir in Directory.GetDirectories(currentDir).OrderBy(d => Path.GetFileName(d)))
        {
            var dirName = Path.GetFileName(subDir);
            if (dirName.StartsWith(".") || dirName == "node_modules" || dirName == ".terraform") continue;

            var relativePath = Path.GetRelativePath(rootDir, subDir).Replace('\\', '/');
            entries.Add(new
            {
                name = dirName,
                path = relativePath,
                type = "directory",
                children = BuildFileTree(rootDir, subDir)
            });
        }

        // Then files
        foreach (var file in Directory.GetFiles(currentDir).OrderBy(f => Path.GetFileName(f)))
        {
            var fileName = Path.GetFileName(file);
            if (fileName.StartsWith(".")) continue;

            var relativePath = Path.GetRelativePath(rootDir, file).Replace('\\', '/');
            var info = new FileInfo(file);
            entries.Add(new
            {
                name = fileName,
                path = relativePath,
                type = "file",
                size = info.Length,
                modified = info.LastWriteTimeUtc.ToString("o")
            });
        }

        return entries;
    }

    private static string DetectLanguage(string path)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        return ext switch
        {
            ".tf" or ".hcl" => "hcl",
            ".tfvars" => "hcl",
            ".json" => "json",
            ".yaml" or ".yml" => "yaml",
            ".md" => "markdown",
            ".sh" or ".bash" => "shell",
            ".py" => "python",
            ".js" => "javascript",
            ".ts" => "typescript",
            ".css" => "css",
            ".html" => "html",
            ".xml" => "xml",
            ".toml" => "toml",
            ".ini" or ".cfg" => "ini",
            ".dockerfile" or "" when Path.GetFileName(path).Equals("Dockerfile", StringComparison.OrdinalIgnoreCase) => "dockerfile",
            _ => "plaintext"
        };
    }

    private static string? ExtractCode(string response)
    {
        // Try to extract from markdown code block
        var start = response.IndexOf("```");
        if (start < 0) return null;
        var afterFence = response.IndexOf('\n', start);
        if (afterFence < 0) return null;
        var end = response.IndexOf("```", afterFence);
        if (end < 0) return null;
        return response[(afterFence + 1)..end].TrimEnd();
    }
}

public record WriteFileRequest(string Path, string Content);
public record SuggestRequest(string Path, string Content, string Prompt);
public record CreateFileRequest(string Path, string? Content = null);
public record CreateFolderRequest(string Path);
public record RenameRequest(string OldPath, string NewPath);
public record CompleteRequest(string Document, int Line, int Column);
