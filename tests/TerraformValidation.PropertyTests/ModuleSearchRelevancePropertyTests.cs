using FsCheck;
using FsCheck.Fluent;
using FsCheck.Xunit;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.Interfaces;
using TerraformValidation.Infrastructure.Services;

namespace TerraformValidation.PropertyTests;

/// <summary>
/// Property 6: Module Search Relevance.
///
/// For any text search query against the module registry, all returned results SHALL
/// match the query term in at least one of: module name, namespace, provider, or
/// description. No module that does not match on any of these fields SHALL appear in
/// results.
///
/// Component: ModuleRegistryService.SearchAsync.
///
/// **Validates: Requirements 14.2**
///
/// Tag: Feature: enterprise-platform-complete, Property 6: Module Search Relevance
/// </summary>
[Trait("Feature", "enterprise-platform-complete")]
[Trait("Property", "6-Module-Search-Relevance")]
public class ModuleSearchRelevancePropertyTests
{
    // The organization the search is scoped to, plus a second org used to prove
    // that org-scoping never leaks foreign modules into results.
    private static readonly Guid SearchOrgId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid OtherOrgId = Guid.Parse("22222222-2222-2222-2222-222222222222");

    /// <summary>
    /// Substring match that mirrors the production repository predicate exactly:
    /// ordinal, case-sensitive Contains across name, namespace, provider, and the
    /// (nullable) description.
    /// </summary>
    private static bool Matches(string name, string @namespace, string provider, string? description, string query)
        => name.Contains(query, StringComparison.Ordinal)
        || @namespace.Contains(query, StringComparison.Ordinal)
        || provider.Contains(query, StringComparison.Ordinal)
        || (description is not null && description.Contains(query, StringComparison.Ordinal));

    // ----- In-memory fake that reproduces ModuleRegistryRepository.SearchAsync semantics -----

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
            IEnumerable<RegistryModule> baseQuery = _store.Values.Where(m => m.OrganizationId == orgId);

            if (!string.IsNullOrWhiteSpace(query))
            {
                baseQuery = baseQuery.Where(m => Matches(m.Name, m.Namespace, m.Provider, m.Description, query));
            }

            var ordered = baseQuery.OrderByDescending(m => m.UpdatedAt).ToList();
            var total = ordered.Count;
            var items = ordered.Skip(offset).Take(limit).ToList();
            return Task.FromResult((items, total));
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
        public Task<RegistryModuleVersion?> GetAsync(Guid moduleId, string version, CancellationToken ct = default)
            => Task.FromResult<RegistryModuleVersion?>(null);

        public Task<List<RegistryModuleVersion>> GetAllForModuleAsync(Guid moduleId, CancellationToken ct = default)
            => Task.FromResult(new List<RegistryModuleVersion>());

        public Task<RegistryModuleVersion> AddAsync(RegistryModuleVersion version, CancellationToken ct = default)
            => Task.FromResult(version);

        public Task DeleteAsync(Guid id, CancellationToken ct = default) => Task.CompletedTask;

        public Task IncrementDownloadCountAsync(Guid id, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class FakeStorageService : IModuleStorageService
    {
        public Task<string> UploadArchiveAsync(Guid orgId, Guid moduleId, string version, Stream archive, CancellationToken ct = default)
            => Task.FromResult("path");

        public Task<Stream> DownloadArchiveAsync(string archivePath, CancellationToken ct = default)
            => Task.FromResult<Stream>(new MemoryStream());
    }

    private sealed class FakeMetadataExtractor : IModuleMetadataExtractor
    {
        public Task<ModuleMetadataResult> ExtractAsync(Stream archive, CancellationToken ct = default)
            => Task.FromResult(new ModuleMetadataResult(new(), new(), new(), new(), null));
    }

    // ----- Generators -----

    // A small, colliding token pool so that generated modules produce a healthy mix
    // of matches and non-matches for any generated query term.
    private static readonly string[] Tokens = { "aws", "gcp", "azure", "vpc", "net", "db", "acme", "core", "x", "y" };

    private static Gen<string> FieldGen() =>
        Gen.Elements(Tokens).SelectMany(a =>
            Gen.Elements(Tokens).SelectMany(b =>
                Gen.Elements(true, false).Select(twoTokens => twoTokens ? a + b : a)));

    private static Gen<string?> DescriptionGen() =>
        FieldGen().SelectMany(f =>
            Gen.Elements(true, false).Select(hasDescription => hasDescription ? (string?)f : null));

    // A module spec: which org it belongs to, and its four searchable fields.
    private sealed record ModuleSpec(bool InSearchOrg, string Name, string Namespace, string Provider, string? Description);

    private static Gen<ModuleSpec> ModuleSpecGen() =>
        Gen.Elements(true, false).SelectMany(inOrg =>
            FieldGen().SelectMany(name =>
                FieldGen().SelectMany(ns =>
                    FieldGen().SelectMany(provider =>
                        DescriptionGen().Select(desc =>
                            new ModuleSpec(inOrg, name, ns, provider, desc))))));

    private sealed record Scenario(string Query, List<ModuleSpec> Modules);

    private static Gen<Scenario> ScenarioGen() =>
        FieldGen().SelectMany(query =>
            Gen.ListOf(ModuleSpecGen()).Select(specs =>
                new Scenario(query, specs.ToList())));

    [Property(MaxTest = 200)]
    public Property Search_ReturnsOnlyModulesMatchingTheQuery()
    {
        return Prop.ForAll(Arb.From(ScenarioGen()), scenario =>
        {
            var query = scenario.Query;

            var modules = new FakeModuleRepository();
            var versions = new FakeVersionRepository();
            var storage = new FakeStorageService();
            var extractor = new FakeMetadataExtractor();
            var service = new ModuleRegistryService(modules, versions, storage, extractor);

            // Track the expected in-org matches by id so we can compare against results.
            var expectedIds = new HashSet<Guid>();
            var seededCount = scenario.Modules.Count;

            foreach (var spec in scenario.Modules)
            {
                var orgId = spec.InSearchOrg ? SearchOrgId : OtherOrgId;
                var module = new RegistryModule
                {
                    Id = Guid.NewGuid(),
                    OrganizationId = orgId,
                    Name = spec.Name,
                    Namespace = spec.Namespace,
                    Provider = spec.Provider,
                    Description = spec.Description,
                    CreatedAt = DateTime.UtcNow,
                    UpdatedAt = DateTime.UtcNow
                };
                modules.AddAsync(module).GetAwaiter().GetResult();

                if (spec.InSearchOrg && Matches(spec.Name, spec.Namespace, spec.Provider, spec.Description, query))
                    expectedIds.Add(module.Id);
            }

            // Use a limit large enough to hold every seeded module so paging can never
            // truncate a legitimate match out of the result window.
            var result = service.SearchAsync(SearchOrgId, query, 0, seededCount + 10).GetAwaiter().GetResult();

            // Core relevance: every returned item matches the query on at least one field.
            var allReturnedMatch = result.Items.All(item =>
                Matches(item.Name, item.Namespace, item.Provider, item.Description, query));

            // No non-matching / no foreign-org module appears: every returned id is an
            // expected in-org match.
            var noStrangers = result.Items.All(item => expectedIds.Contains(item.Id));

            // Completeness: no legitimate match is silently dropped.
            var returnedIds = result.Items.Select(i => i.Id).ToHashSet();
            var complete = returnedIds.SetEquals(expectedIds);

            // No duplicate rows in the result page.
            var noDuplicates = returnedIds.Count == result.Items.Count;

            return (allReturnedMatch && noStrangers && complete && noDuplicates)
                .Label($"query='{query}' seeded={seededCount} expected={expectedIds.Count} returned={result.Items.Count} " +
                       $"allMatch={allReturnedMatch} noStrangers={noStrangers} complete={complete} noDuplicates={noDuplicates}");
        });
    }
}
