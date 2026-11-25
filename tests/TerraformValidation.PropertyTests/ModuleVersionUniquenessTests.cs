using System.Text;
using FsCheck;
using FsCheck.Fluent;
using FsCheck.Xunit;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.Interfaces;
using TerraformValidation.Infrastructure.Services;

namespace TerraformValidation.PropertyTests;

/// <summary>
/// Property 5: Module Version Uniqueness.
/// For any module, publishing a version string that already exists for that module
/// SHALL return a conflict error, and the existing version SHALL remain unchanged.
/// Component: ModuleRegistryService.PublishVersionAsync.
/// Validates: Requirements 13.5
/// Tag: Feature: enterprise-platform-complete, Property 5: Module Version Uniqueness
/// </summary>
public class ModuleVersionUniquenessTests
{
    // ----- In-memory fakes -----

    private sealed class FakeModuleRepository : IModuleRegistryRepository
    {
        private readonly Dictionary<Guid, RegistryModule> _store = new();

        public Task<RegistryModule?> GetByIdAsync(Guid id, CancellationToken ct = default)
            => Task.FromResult(_store.TryGetValue(id, out var m) ? m : null);

        public Task<RegistryModule?> GetByNameAsync(Guid orgId, string @namespace, string name, string provider, CancellationToken ct = default)
            => Task.FromResult<RegistryModule?>(_store.Values.FirstOrDefault(m =>
                m.OrganizationId == orgId && m.Namespace == @namespace && m.Name == name && m.Provider == provider));

        public Task<(List<RegistryModule> Items, int Total)> SearchAsync(Guid orgId, string? query, int offset, int limit, CancellationToken ct = default)
        {
            var items = _store.Values.Where(m => m.OrganizationId == orgId).ToList();
            return Task.FromResult((items, items.Count));
        }

        public Task<RegistryModule> AddAsync(RegistryModule module, CancellationToken ct = default)
        {
            _store[module.Id] = module;
            return Task.FromResult(module);
        }

        public Task UpdateAsync(RegistryModule module, CancellationToken ct = default)
        {
            _store[module.Id] = module;
            return Task.CompletedTask;
        }

        public Task DeleteAsync(Guid id, CancellationToken ct = default)
        {
            _store.Remove(id);
            return Task.CompletedTask;
        }
    }

    private sealed class FakeVersionRepository : IModuleVersionRepository
    {
        // Keyed by (moduleId, version) to enforce uniqueness at the storage layer.
        private readonly Dictionary<(Guid, string), RegistryModuleVersion> _store = new();

        public int AddCallCount { get; private set; }

        public Task<RegistryModuleVersion?> GetAsync(Guid moduleId, string version, CancellationToken ct = default)
            => Task.FromResult(_store.TryGetValue((moduleId, version), out var v) ? v : null);

        public Task<List<RegistryModuleVersion>> GetAllForModuleAsync(Guid moduleId, CancellationToken ct = default)
            => Task.FromResult(_store.Values.Where(v => v.ModuleId == moduleId).ToList());

        public Task<RegistryModuleVersion> AddAsync(RegistryModuleVersion version, CancellationToken ct = default)
        {
            AddCallCount++;
            // Mimic a unique constraint: refuse to silently overwrite an existing (module, version).
            if (_store.ContainsKey((version.ModuleId, version.Version)))
                throw new InvalidOperationException("duplicate version persisted");
            _store[(version.ModuleId, version.Version)] = version;
            return Task.FromResult(version);
        }

        public Task DeleteAsync(Guid id, CancellationToken ct = default)
        {
            var key = _store.FirstOrDefault(kvp => kvp.Value.Id == id).Key;
            if (!key.Equals(default((Guid, string))))
                _store.Remove(key);
            return Task.CompletedTask;
        }

        public Task IncrementDownloadCountAsync(Guid id, CancellationToken ct = default)
        {
            var v = _store.Values.FirstOrDefault(x => x.Id == id);
            if (v is not null) v.DownloadCount++;
            return Task.CompletedTask;
        }
    }

    private sealed class FakeStorageService : IModuleStorageService
    {
        public int UploadCallCount { get; private set; }

        public Task<string> UploadArchiveAsync(Guid orgId, Guid moduleId, string version, Stream archive, CancellationToken ct = default)
        {
            UploadCallCount++;
            return Task.FromResult($"{orgId}/{moduleId}/{version}.tar.gz");
        }

        public Task<Stream> DownloadArchiveAsync(string archivePath, CancellationToken ct = default)
            => Task.FromResult<Stream>(new MemoryStream());
    }

    private sealed class FakeMetadataExtractor : IModuleMetadataExtractor
    {
        public Task<ModuleMetadataResult> ExtractAsync(Stream archive, CancellationToken ct = default)
            => Task.FromResult(new ModuleMetadataResult(
                new List<ModuleVariableInfo>(),
                new List<ModuleOutputInfo>(),
                new List<string>(),
                new List<string>(),
                Readme: "readme"));
    }

    // ----- Generators -----

    // Generates a valid semantic version string (MAJOR.MINOR.PATCH with non-negative integers).
    private static Gen<string> SemVerGen()
    {
        var component = Gen.Choose(0, 20);
        return component.SelectMany(major =>
            component.SelectMany(minor =>
                component.Select(patch => $"{major}.{minor}.{patch}")));
    }

    private static Stream NewArchive() => new MemoryStream(Encoding.UTF8.GetBytes("dummy-archive-content"));

    [Property(MaxTest = 200)]
    public Property DuplicateVersionPublish_ReturnsConflict_AndLeavesExistingUnchanged()
    {
        return Prop.ForAll(Arb.From(SemVerGen()), version =>
        {
            var modules = new FakeModuleRepository();
            var versions = new FakeVersionRepository();
            var storage = new FakeStorageService();
            var extractor = new FakeMetadataExtractor();
            var service = new ModuleRegistryService(modules, versions, storage, extractor);

            var orgId = Guid.NewGuid();
            var module = new RegistryModule
            {
                Id = Guid.NewGuid(),
                OrganizationId = orgId,
                Name = "vpc",
                Namespace = "acme",
                Provider = "aws",
                CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow
            };
            modules.AddAsync(module).GetAwaiter().GetResult();

            // First publish succeeds.
            var first = service.PublishVersionAsync(module.Id, version, NewArchive()).GetAwaiter().GetResult();
            var storedId = first.Id;
            var uploadsAfterFirst = storage.UploadCallCount;
            var addsAfterFirst = versions.AddCallCount;

            // Second publish of the SAME version must throw a conflict (InvalidOperationException).
            var threwConflict = false;
            try
            {
                service.PublishVersionAsync(module.Id, version, NewArchive()).GetAwaiter().GetResult();
            }
            catch (InvalidOperationException)
            {
                threwConflict = true;
            }

            // Existing version must remain unchanged (same instance/id preserved, single stored version).
            var current = versions.GetAsync(module.Id, version).GetAwaiter().GetResult();
            var stillSingle = versions.GetAllForModuleAsync(module.Id).GetAwaiter().GetResult().Count == 1;
            var idUnchanged = current is not null && current.Id == storedId;
            // Conflict was detected before any additional storage upload or repository add occurred.
            var noSideEffects = storage.UploadCallCount == uploadsAfterFirst && versions.AddCallCount == addsAfterFirst;

            return (threwConflict && idUnchanged && stillSingle && noSideEffects)
                .Label($"version={version} conflict={threwConflict} idUnchanged={idUnchanged} single={stillSingle} noSideEffects={noSideEffects}");
        });
    }
}
