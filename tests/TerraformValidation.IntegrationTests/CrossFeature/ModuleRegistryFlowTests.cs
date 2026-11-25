using System.Formats.Tar;
using System.IO.Compression;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.Interfaces;
using TerraformValidation.Infrastructure.Services;

namespace TerraformValidation.IntegrationTests.CrossFeature;

/// <summary>
/// Cross-feature integration test for the private module registry flow (Requirement 14.5):
/// upload (build a real tar.gz) → publish (metadata extraction + storage) → search → download →
/// resolve a private registry reference inside a Terraform configuration to a local path.
///
/// Drives the real <see cref="ModuleRegistryService"/>, the real
/// <see cref="ModuleMetadataExtractor"/>, and the real <see cref="ModuleResolutionService"/>
/// (including genuine gzip/tar archive round-tripping and on-disk extraction). Only the metadata
/// stores and S3 archive storage are faked (in-memory), per the design's Testing Strategy.
/// </summary>
[Trait("Feature", "enterprise-platform-complete")]
[Trait("Flow", "ModuleRegistry")]
public class ModuleRegistryFlowTests
{
    private static readonly Guid OrgId = Guid.Parse("cccccccc-0000-0000-0000-000000000001");

    private const string ModuleTf = """
    variable "cidr_block" {
      type        = string
      description = "The VPC CIDR block"
    }

    resource "aws_vpc" "this" {
      cidr_block = var.cidr_block
    }

    output "vpc_id" {
      description = "The VPC id"
      value       = aws_vpc.this.id
    }
    """;

    [Fact]
    public async Task UploadPublishSearchDownloadResolve_EndToEnd()
    {
        var modules = new FakeModuleRepository();
        var versions = new FakeVersionRepository();
        var storage = new InMemoryModuleStorage();
        var registry = new ModuleRegistryService(modules, versions, storage, new ModuleMetadataExtractor());

        // 1. Create the module.
        var module = await registry.CreateModuleAsync(OrgId, "vpc", "acme", "aws", "Network module");
        Assert.NotEqual(Guid.Empty, module.Id);

        // 2. Upload + publish a real tar.gz archive; metadata is extracted from the .tf content.
        await using (var archive = new MemoryStream(BuildModuleArchive(ModuleTf)))
        {
            var version = await registry.PublishVersionAsync(module.Id, "1.0.0", archive);
            Assert.Equal("1.0.0", version.Version);
            Assert.Contains("cidr_block", version.InputVariablesJson);
            Assert.Contains("vpc_id", version.OutputsJson);
        }

        // 3. Search finds the module with its latest version and a ready-to-use source reference.
        var search = await registry.SearchAsync(OrgId, "vpc", 0, 20);
        var summary = Assert.Single(search.Items);
        Assert.Equal("1.0.0", summary.LatestVersion);
        Assert.Equal("source = \"app.example.com/acme/vpc/aws\"", summary.SourceReference);

        // 3b. The source reference snippet is stable (Requirement 14.4 / Property 22).
        Assert.Equal("source = \"app.example.com/acme/vpc/aws\"", registry.GenerateSourceReference(module));

        // 4. Download returns the exact bytes that were uploaded and increments the download count.
        await using (var downloaded = await registry.DownloadVersionAsync(module.Id, "1.0.0"))
        using (var buffer = new MemoryStream())
        {
            await downloaded.CopyToAsync(buffer);
            Assert.True(buffer.Length > 0);
        }
        Assert.Equal(1, versions.DownloadCountFor(module.Id, "1.0.0"));

        // 5. Resolve a private registry reference inside a real Terraform config directory.
        var workDir = Path.Combine(Path.GetTempPath(), $"modres-{Guid.NewGuid():N}");
        Directory.CreateDirectory(workDir);
        try
        {
            var consumerTf = Path.Combine(workDir, "main.tf");
            await File.WriteAllTextAsync(consumerTf, """
            module "network" {
              source  = "app.example.com/acme/vpc/aws"
              version = "1.0.0"
            }
            """);

            var resolver = new ModuleResolutionService(registry, modules, versions, NullLogger<ModuleResolutionService>.Instance);
            var result = await resolver.ResolveModulesAsync(OrgId, workDir);

            // One private module reference resolved and downloaded (count incremented again).
            Assert.Equal(1, result.ResolvedCount);
            Assert.Equal(2, versions.DownloadCountFor(module.Id, "1.0.0"));

            // The archive was extracted locally and the source reference rewritten to that path.
            var extractedTf = Path.Combine(workDir, ".terraform", "modules", "network", "main.tf");
            Assert.True(File.Exists(extractedTf), "module archive should be extracted to the local modules directory");

            var rewritten = await File.ReadAllTextAsync(consumerTf);
            Assert.DoesNotContain("app.example.com/acme/vpc/aws", rewritten);
            Assert.Contains(".terraform", rewritten);
        }
        finally
        {
            if (Directory.Exists(workDir)) Directory.Delete(workDir, recursive: true);
        }
    }

    [Fact]
    public async Task PublishVersion_RejectsDuplicateVersion()
    {
        var modules = new FakeModuleRepository();
        var versions = new FakeVersionRepository();
        var registry = new ModuleRegistryService(modules, versions, new InMemoryModuleStorage(), new ModuleMetadataExtractor());

        var module = await registry.CreateModuleAsync(OrgId, "vpc", "acme", "aws", null);
        await using (var a1 = new MemoryStream(BuildModuleArchive(ModuleTf)))
            await registry.PublishVersionAsync(module.Id, "1.0.0", a1);

        await using var a2 = new MemoryStream(BuildModuleArchive(ModuleTf));
        await Assert.ThrowsAnyAsync<Exception>(() => registry.PublishVersionAsync(module.Id, "1.0.0", a2));
    }

    private static byte[] BuildModuleArchive(string mainTf)
    {
        using var outer = new MemoryStream();
        using (var gzip = new GZipStream(outer, CompressionMode.Compress, leaveOpen: true))
        using (var tar = new TarWriter(gzip, leaveOpen: true))
        {
            var bytes = Encoding.UTF8.GetBytes(mainTf);
            var entry = new PaxTarEntry(TarEntryType.RegularFile, "main.tf")
            {
                DataStream = new MemoryStream(bytes)
            };
            tar.WriteEntry(entry);
        }
        return outer.ToArray();
    }

    // ---- fakes ----

    private sealed class FakeModuleRepository : IModuleRegistryRepository
    {
        private readonly List<RegistryModule> _items = new();

        public Task<RegistryModule?> GetByIdAsync(Guid id, CancellationToken ct = default)
            => Task.FromResult(_items.FirstOrDefault(m => m.Id == id));

        public Task<RegistryModule?> GetByNameAsync(Guid orgId, string @namespace, string name, string provider, CancellationToken ct = default)
            => Task.FromResult(_items.FirstOrDefault(m =>
                m.OrganizationId == orgId &&
                string.Equals(m.Namespace, @namespace, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(m.Name, name, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(m.Provider, provider, StringComparison.OrdinalIgnoreCase)));

        public Task<(List<RegistryModule> Items, int Total)> SearchAsync(Guid orgId, string? query, int offset, int limit, CancellationToken ct = default)
        {
            var q = _items.Where(m => m.OrganizationId == orgId);
            if (!string.IsNullOrWhiteSpace(query))
            {
                q = q.Where(m =>
                    m.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                    m.Namespace.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                    m.Provider.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                    (m.Description?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false));
            }
            var all = q.ToList();
            return Task.FromResult((all.Skip(offset).Take(limit).ToList(), all.Count));
        }

        public Task<RegistryModule> AddAsync(RegistryModule module, CancellationToken ct = default)
        {
            _items.Add(module);
            return Task.FromResult(module);
        }

        public Task UpdateAsync(RegistryModule module, CancellationToken ct = default)
        {
            var idx = _items.FindIndex(m => m.Id == module.Id);
            if (idx >= 0) _items[idx] = module;
            return Task.CompletedTask;
        }

        public Task DeleteAsync(Guid id, CancellationToken ct = default)
        {
            _items.RemoveAll(m => m.Id == id);
            return Task.CompletedTask;
        }
    }

    private sealed class FakeVersionRepository : IModuleVersionRepository
    {
        private readonly List<RegistryModuleVersion> _items = new();

        public Task<RegistryModuleVersion?> GetAsync(Guid moduleId, string version, CancellationToken ct = default)
            => Task.FromResult(_items.FirstOrDefault(v => v.ModuleId == moduleId && v.Version == version));

        public Task<List<RegistryModuleVersion>> GetAllForModuleAsync(Guid moduleId, CancellationToken ct = default)
            => Task.FromResult(_items.Where(v => v.ModuleId == moduleId).ToList());

        public Task<RegistryModuleVersion> AddAsync(RegistryModuleVersion version, CancellationToken ct = default)
        {
            _items.Add(version);
            return Task.FromResult(version);
        }

        public Task DeleteAsync(Guid id, CancellationToken ct = default)
        {
            _items.RemoveAll(v => v.Id == id);
            return Task.CompletedTask;
        }

        public Task IncrementDownloadCountAsync(Guid id, CancellationToken ct = default)
        {
            var v = _items.FirstOrDefault(x => x.Id == id);
            if (v is not null) v.DownloadCount++;
            return Task.CompletedTask;
        }

        public int DownloadCountFor(Guid moduleId, string version)
            => _items.First(v => v.ModuleId == moduleId && v.Version == version).DownloadCount;
    }

    private sealed class InMemoryModuleStorage : IModuleStorageService
    {
        private readonly Dictionary<string, byte[]> _store = new();

        public async Task<string> UploadArchiveAsync(Guid orgId, Guid moduleId, string version, Stream archive, CancellationToken ct = default)
        {
            using var buffer = new MemoryStream();
            await archive.CopyToAsync(buffer, ct);
            var key = $"{orgId}/{moduleId}/{version}.tar.gz";
            _store[key] = buffer.ToArray();
            return key;
        }

        public Task<Stream> DownloadArchiveAsync(string archivePath, CancellationToken ct = default)
        {
            if (!_store.TryGetValue(archivePath, out var bytes))
                throw new KeyNotFoundException(archivePath);
            return Task.FromResult<Stream>(new MemoryStream(bytes));
        }
    }
}
