using System.Formats.Tar;
using System.IO.Compression;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.Interfaces;
using TerraformValidation.Infrastructure.Services;

namespace TerraformValidation.UnitTests;

/// <summary>
/// Unit tests for <see cref="ModuleResolutionService"/>, which resolves private registry module
/// source references during plan execution (Requirement 14.5) and downloads the requested version
/// from the registry (Requirement 14.7 download-count increment).
/// </summary>
public class ModuleResolutionServiceTests
{
    // ---- Source reference parsing (app.example.com/{namespace}/{name}/{provider}) ----

    [Theory]
    [InlineData("app.example.com/acme/vpc/aws", true)]
    [InlineData("APP.EXAMPLE.COM/acme/vpc/aws", true)]   // host match is case-insensitive
    [InlineData("app.example.com/acme/vpc", false)]      // missing provider segment
    [InlineData("app.example.com/acme/vpc/aws/extra", false)] // too many segments
    [InlineData("registry.terraform.io/acme/vpc/aws", false)] // public registry
    [InlineData("./modules/vpc", false)]                 // local path
    [InlineData("git::https://example.com/vpc.git", false)]
    [InlineData("", false)]
    public void IsPrivateRegistrySource_MatchesOnlyRegistryHostWithThreeSegments(string source, bool expected)
    {
        Assert.Equal(expected, ModuleResolutionService.IsPrivateRegistrySource(source));
    }

    [Fact]
    public void TryParseSource_SplitsNamespaceNameProvider()
    {
        var ok = ModuleResolutionService.TryParseSource("app.example.com/acme/networking/aws",
            out var ns, out var name, out var provider);

        Assert.True(ok);
        Assert.Equal("acme", ns);
        Assert.Equal("networking", name);
        Assert.Equal("aws", provider);
    }

    // ---- Module block parsing ----

    [Fact]
    public void ParseModuleReferences_ExtractsSourceAndVersion()
    {
        const string tf = """
        module "vpc" {
          source  = "app.example.com/acme/vpc/aws"
          version = "1.2.0"
          cidr    = "10.0.0.0/16"
        }
        """;

        var refs = ModuleResolutionService.ParseModuleReferences(tf);

        var r = Assert.Single(refs);
        Assert.Equal("vpc", r.Label);
        Assert.Equal("app.example.com/acme/vpc/aws", r.Source);
        Assert.Equal("1.2.0", r.Version);
    }

    [Fact]
    public void ParseModuleReferences_VersionNull_WhenNotPinned()
    {
        const string tf = """
        module "db" {
          source = "app.example.com/acme/rds/aws"
        }
        """;

        var r = Assert.Single(ModuleResolutionService.ParseModuleReferences(tf));
        Assert.Equal("app.example.com/acme/rds/aws", r.Source);
        Assert.Null(r.Version);
    }

    [Fact]
    public void ParseModuleReferences_HandlesMultipleBlocksIncludingNestedBraces()
    {
        const string tf = """
        module "vpc" {
          source  = "app.example.com/acme/vpc/aws"
          version = "2.0.0"
          tags = {
            env = "prod"
          }
        }

        module "local" {
          source = "./modules/thing"
        }

        module "rds" {
          source  = "app.example.com/acme/rds/aws"
          version = "3.1.4"
        }
        """;

        var refs = ModuleResolutionService.ParseModuleReferences(tf);

        Assert.Equal(3, refs.Count);
        var vpc = refs.Single(r => r.Label == "vpc");
        Assert.Equal("2.0.0", vpc.Version); // nested tags{} braces did not break block boundaries
        Assert.Equal("app.example.com/acme/rds/aws", refs.Single(r => r.Label == "rds").Source);
    }

    // ---- End-to-end resolution against fakes ----

    [Fact]
    public async Task ResolveModulesAsync_DownloadsPinnedVersion_ExtractsAndRewritesSource()
    {
        using var temp = new TempDir();
        var orgId = Guid.NewGuid();
        var moduleId = Guid.NewGuid();

        await File.WriteAllTextAsync(Path.Combine(temp.Path, "main.tf"), """
        module "vpc" {
          source  = "app.example.com/acme/vpc/aws"
          version = "1.2.0"
        }
        """);

        var modules = new FakeModuleRepo(orgId, moduleId, "acme", "vpc", "aws");
        var versions = new FakeVersionRepo();
        var registry = new FakeRegistryService(BuildArchive(("main.tf", "resource \"aws_vpc\" \"main\" {}")));

        var svc = new ModuleResolutionService(registry, modules, versions, NullLogger<ModuleResolutionService>.Instance);

        var result = await svc.ResolveModulesAsync(orgId, temp.Path);

        // Resolved exactly the one private module, using the pinned version.
        var resolved = Assert.Single(result.Modules);
        Assert.Equal("acme", resolved.Namespace);
        Assert.Equal("vpc", resolved.Name);
        Assert.Equal("aws", resolved.Provider);
        Assert.Equal("1.2.0", resolved.Version);

        // Download happened once against the correct module+version (count increment path).
        Assert.Equal((moduleId, "1.2.0"), Assert.Single(registry.Downloads));

        // Archive was extracted to the local module path.
        Assert.True(File.Exists(Path.Combine(resolved.LocalPath, "main.tf")));

        // Source reference was rewritten away from the registry host.
        var rewritten = await File.ReadAllTextAsync(Path.Combine(temp.Path, "main.tf"));
        Assert.DoesNotContain("app.example.com/acme/vpc/aws", rewritten);
    }

    [Fact]
    public async Task ResolveModulesAsync_UsesLatestVersion_WhenUnpinned()
    {
        using var temp = new TempDir();
        var orgId = Guid.NewGuid();
        var moduleId = Guid.NewGuid();

        await File.WriteAllTextAsync(Path.Combine(temp.Path, "main.tf"), """
        module "vpc" {
          source = "app.example.com/acme/vpc/aws"
        }
        """);

        var modules = new FakeModuleRepo(orgId, moduleId, "acme", "vpc", "aws");
        var versions = new FakeVersionRepo();
        versions.Add(moduleId, "1.0.0");
        versions.Add(moduleId, "2.3.0");
        versions.Add(moduleId, "2.1.0");
        var registry = new FakeRegistryService(BuildArchive(("main.tf", "resource \"aws_vpc\" \"main\" {}")));

        var svc = new ModuleResolutionService(registry, modules, versions, NullLogger<ModuleResolutionService>.Instance);

        var result = await svc.ResolveModulesAsync(orgId, temp.Path);

        Assert.Equal("2.3.0", Assert.Single(result.Modules).Version);
        Assert.Equal((moduleId, "2.3.0"), Assert.Single(registry.Downloads));
    }

    [Fact]
    public async Task ResolveModulesAsync_SkipsWhenNoOrganization()
    {
        using var temp = new TempDir();
        await File.WriteAllTextAsync(Path.Combine(temp.Path, "main.tf"),
            "module \"vpc\" { source = \"app.example.com/acme/vpc/aws\" }");

        var registry = new FakeRegistryService(BuildArchive(("main.tf", "resource \"aws_vpc\" \"main\" {}")));
        var svc = new ModuleResolutionService(registry, new FakeModuleRepo(Guid.NewGuid(), Guid.NewGuid(), "acme", "vpc", "aws"),
            new FakeVersionRepo(), NullLogger<ModuleResolutionService>.Instance);

        var result = await svc.ResolveModulesAsync(null, temp.Path);

        Assert.Empty(result.Modules);
        Assert.Empty(registry.Downloads);
    }

    [Fact]
    public async Task ResolveModulesAsync_IgnoresPublicAndLocalSources()
    {
        using var temp = new TempDir();
        var orgId = Guid.NewGuid();
        await File.WriteAllTextAsync(Path.Combine(temp.Path, "main.tf"), """
        module "public" {
          source  = "terraform-aws-modules/vpc/aws"
          version = "5.0.0"
        }
        module "local" {
          source = "./modules/thing"
        }
        """);

        var registry = new FakeRegistryService(BuildArchive(("main.tf", "resource \"aws_vpc\" \"main\" {}")));
        var svc = new ModuleResolutionService(registry, new FakeModuleRepo(orgId, Guid.NewGuid(), "acme", "vpc", "aws"),
            new FakeVersionRepo(), NullLogger<ModuleResolutionService>.Instance);

        var result = await svc.ResolveModulesAsync(orgId, temp.Path);

        Assert.Empty(result.Modules);
        Assert.Empty(registry.Downloads);
    }

    [Fact]
    public async Task ResolveModulesAsync_ModuleNotInRegistry_DoesNotThrowAndResolvesNothing()
    {
        using var temp = new TempDir();
        var orgId = Guid.NewGuid();
        await File.WriteAllTextAsync(Path.Combine(temp.Path, "main.tf"),
            "module \"vpc\" { source = \"app.example.com/acme/vpc/aws\" \n version = \"1.0.0\" }");

        // Repo configured for a DIFFERENT module name, so lookup returns null.
        var registry = new FakeRegistryService(BuildArchive(("main.tf", "resource \"aws_vpc\" \"main\" {}")));
        var svc = new ModuleResolutionService(registry, new FakeModuleRepo(orgId, Guid.NewGuid(), "acme", "other", "aws"),
            new FakeVersionRepo(), NullLogger<ModuleResolutionService>.Instance);

        var result = await svc.ResolveModulesAsync(orgId, temp.Path);

        Assert.Empty(result.Modules);
        Assert.Empty(registry.Downloads);
    }

    // ---- fakes & helpers ----

    private sealed class TempDir : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "mrs-" + Guid.NewGuid().ToString("N"));
        public TempDir() => Directory.CreateDirectory(Path);
        public void Dispose()
        {
            try { if (Directory.Exists(Path)) Directory.Delete(Path, recursive: true); } catch { /* best effort */ }
        }
    }

    private sealed class FakeModuleRepo : IModuleRegistryRepository
    {
        private readonly RegistryModule _module;
        public FakeModuleRepo(Guid orgId, Guid moduleId, string ns, string name, string provider)
        {
            _module = new RegistryModule
            {
                Id = moduleId, OrganizationId = orgId, Namespace = ns, Name = name, Provider = provider,
                CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow
            };
        }

        public Task<RegistryModule?> GetByNameAsync(Guid orgId, string @namespace, string name, string provider, CancellationToken ct = default)
        {
            var match = orgId == _module.OrganizationId
                && string.Equals(@namespace, _module.Namespace, StringComparison.OrdinalIgnoreCase)
                && string.Equals(name, _module.Name, StringComparison.OrdinalIgnoreCase)
                && string.Equals(provider, _module.Provider, StringComparison.OrdinalIgnoreCase);
            return Task.FromResult(match ? _module : null);
        }

        public Task<RegistryModule?> GetByIdAsync(Guid id, CancellationToken ct = default)
            => Task.FromResult(id == _module.Id ? _module : null);
        public Task<(List<RegistryModule> Items, int Total)> SearchAsync(Guid orgId, string? query, int offset, int limit, CancellationToken ct = default)
            => Task.FromResult((new List<RegistryModule>(), 0));
        public Task<RegistryModule> AddAsync(RegistryModule module, CancellationToken ct = default) => Task.FromResult(module);
        public Task UpdateAsync(RegistryModule module, CancellationToken ct = default) => Task.CompletedTask;
        public Task DeleteAsync(Guid id, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class FakeVersionRepo : IModuleVersionRepository
    {
        private readonly List<RegistryModuleVersion> _versions = new();
        public void Add(Guid moduleId, string version) => _versions.Add(new RegistryModuleVersion
        {
            Id = Guid.NewGuid(), ModuleId = moduleId, Version = version, ArchivePath = $"{moduleId}/{version}.tar.gz",
            PublishedAt = DateTime.UtcNow
        });

        public Task<RegistryModuleVersion?> GetAsync(Guid moduleId, string version, CancellationToken ct = default)
            => Task.FromResult(_versions.FirstOrDefault(v => v.ModuleId == moduleId && v.Version == version));
        public Task<List<RegistryModuleVersion>> GetAllForModuleAsync(Guid moduleId, CancellationToken ct = default)
            => Task.FromResult(_versions.Where(v => v.ModuleId == moduleId).ToList());
        public Task<RegistryModuleVersion> AddAsync(RegistryModuleVersion version, CancellationToken ct = default) { _versions.Add(version); return Task.FromResult(version); }
        public Task DeleteAsync(Guid id, CancellationToken ct = default) => Task.CompletedTask;
        public Task IncrementDownloadCountAsync(Guid id, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class FakeRegistryService : IModuleRegistryService
    {
        private readonly byte[] _archive;
        public List<(Guid ModuleId, string Version)> Downloads { get; } = new();

        public FakeRegistryService(Stream archive)
        {
            using var ms = new MemoryStream();
            archive.CopyTo(ms);
            _archive = ms.ToArray();
        }

        public Task<Stream> DownloadVersionAsync(Guid moduleId, string version, CancellationToken ct = default)
        {
            Downloads.Add((moduleId, version));
            return Task.FromResult<Stream>(new MemoryStream(_archive));
        }

        public Task<RegistryModule> CreateModuleAsync(Guid orgId, string name, string @namespace, string provider, string? description, CancellationToken ct = default)
            => throw new NotImplementedException();
        public Task<RegistryModuleVersion> PublishVersionAsync(Guid moduleId, string version, Stream archive, CancellationToken ct = default)
            => throw new NotImplementedException();
        public Task<ModuleSearchResult> SearchAsync(Guid orgId, string? query, int offset, int limit, CancellationToken ct = default)
            => throw new NotImplementedException();
        public Task<RegistryModule> GetDetailAsync(Guid moduleId, CancellationToken ct = default)
            => throw new NotImplementedException();
        public Task DeleteVersionAsync(Guid moduleId, string version, CancellationToken ct = default)
            => throw new NotImplementedException();
        public string GenerateSourceReference(RegistryModule module) => throw new NotImplementedException();
    }

    private static Stream BuildArchive(params (string Path, string Content)[] files)
    {
        var tarBuffer = new MemoryStream();
        using (var writer = new TarWriter(tarBuffer, leaveOpen: true))
        {
            foreach (var (path, content) in files)
            {
                var bytes = Encoding.UTF8.GetBytes(content);
                writer.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, path) { DataStream = new MemoryStream(bytes) });
            }
        }
        tarBuffer.Position = 0;

        var gzipBuffer = new MemoryStream();
        using (var gzip = new GZipStream(gzipBuffer, CompressionMode.Compress, leaveOpen: true))
        {
            tarBuffer.CopyTo(gzip);
        }
        gzipBuffer.Position = 0;
        return gzipBuffer;
    }
}
