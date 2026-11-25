using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FsCheck;
using FsCheck.Fluent;
using FsCheck.Xunit;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.Interfaces;
using TerraformValidation.Infrastructure.Services;
using Xunit;

namespace TerraformValidation.PropertyTests;

/// <summary>
/// Property 4: Semantic Version Validation.
///
/// For any version string submitted to the Module Registry, it SHALL be accepted
/// if and only if it conforms to semantic versioning format (MAJOR.MINOR.PATCH where
/// each component is a non-negative integer). Any non-conforming string SHALL be
/// rejected with a validation error.
///
/// Component under test: ModuleRegistryService.PublishVersionAsync (semver check).
///
/// **Validates: Requirements 13.3**
///
/// Tag: Feature: enterprise-platform-complete, Property 4: Semantic Version Validation
/// </summary>
[Trait("Feature", "enterprise-platform-complete")]
[Trait("Property", "4: Semantic Version Validation")]
public class SemanticVersionValidationPropertyTests
{
    /// <summary>
    /// Independent oracle for the specification "MAJOR.MINOR.PATCH, each a non-negative integer".
    /// A conforming string has exactly three dot-separated components, each a non-empty run of
    /// ASCII decimal digits. This is derived from the requirement text rather than reusing the
    /// service's regex, so it acts as a genuine reference for the property.
    /// </summary>
    private static bool IsConformingSemver(string? value)
    {
        if (value is null) return false;
        var parts = value.Split('.');
        if (parts.Length != 3) return false;
        foreach (var part in parts)
        {
            if (part.Length == 0) return false;
            if (!part.All(c => c >= '0' && c <= '9')) return false;
        }
        return true;
    }

    /// <summary>
    /// Runs PublishVersionAsync against the given version with an otherwise-valid setup
    /// (existing module, small archive, working storage/extractor). Returns true when the
    /// service accepts the version (no validation error), false when it rejects it with an
    /// ArgumentException (the validation-error signal used by the service).
    /// </summary>
    private static bool ServiceAccepts(string version)
    {
        var moduleId = Guid.NewGuid();
        var orgId = Guid.NewGuid();

        var modules = new FakeModuleRegistryRepository(new RegistryModule
        {
            Id = moduleId,
            OrganizationId = orgId,
            Name = "vpc",
            Namespace = "acme",
            Provider = "aws",
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        });
        var versions = new FakeModuleVersionRepository();
        var storage = new FakeModuleStorageService();
        var extractor = new FakeModuleMetadataExtractor();

        var service = new ModuleRegistryService(modules, versions, storage, extractor);

        using var archive = new MemoryStream(new byte[64]); // small, well under 50 MB
        try
        {
            service.PublishVersionAsync(moduleId, version, archive).GetAwaiter().GetResult();
            return true;
        }
        catch (ArgumentException)
        {
            // Validation error raised for non-conforming version strings.
            return false;
        }
    }

    [Property(MaxTest = 200)]
    [Trait("Category", "PropertyBasedTest")]
    public Property Version_is_accepted_iff_it_conforms_to_semver()
    {
        return Prop.ForAll(SemverArbitraries.MixedVersion(), input =>
        {
            var version = input.Value;
            var expectedAccepted = IsConformingSemver(version);
            var actualAccepted = ServiceAccepts(version);
            return actualAccepted == expectedAccepted;
        });
    }
}

/// <summary>Wrapper so FsCheck uses our custom mixed generator rather than a raw string arbitrary.</summary>
public sealed record VersionInput(string Value);

public static class SemverArbitraries
{
    private static readonly string[] NearMisses =
    {
        "",              // empty
        "1",             // one component
        "1.2",           // two components
        "1.2.3.4",       // four components
        "1.2.",          // trailing dot
        ".1.2",          // leading dot
        "1..2",          // empty middle component
        "v1.2.3",        // prefixed
        "1.2.3-beta",    // pre-release suffix
        "1.2.3+build",   // build metadata
        "1.2.x",         // non-numeric component
        "a.b.c",         // all non-numeric
        "1.-2.3",        // negative component
        "1 .2.3",        // embedded space
        " 1.2.3",        // leading space
        "1.2.3 ",        // trailing space
        "01.02.03",      // (conforming per spec: digit runs) mixed in as a near-miss looking value
        "1,2,3",         // wrong separator
    };

    private static Gen<VersionInput> ValidVersionGen()
    {
        return
            from major in Gen.Choose(0, 100000)
            from minor in Gen.Choose(0, 100000)
            from patch in Gen.Choose(0, 100000)
            select new VersionInput($"{major}.{minor}.{patch}");
    }

    private static Gen<VersionInput> NearMissGen()
    {
        return Gen.Elements(NearMisses).Select(s => new VersionInput(s));
    }

    private static Gen<VersionInput> GarbageGen()
    {
        // Random strings built from a character set that includes digits, dots, and
        // assorted separators/letters/spaces, so generated values range from
        // near-valid (e.g. "1.2.3") to clearly invalid garbage. Never null.
        var charGen = Gen.Elements(
            '0', '1', '2', '3', '4', '5', '6', '7', '8', '9',
            '.', '-', '+', 'v', 'x', 'a', 'b', 'c', ' ', ',');

        return Gen.ListOf(charGen)
            .Select(chars => new VersionInput(new string(chars.ToArray())));
    }

    /// <summary>
    /// Mixes clearly-valid semver strings, near-miss strings, and random garbage so that both
    /// the "accepted" and "rejected" branches of the property are exercised across iterations.
    /// </summary>
    public static Arbitrary<VersionInput> MixedVersion()
    {
        var gen = Gen.Frequency(
            (3, ValidVersionGen()),
            (2, NearMissGen()),
            (2, GarbageGen()));
        return Arb.From(gen);
    }
}

// ---- In-memory fakes (no mocking framework) ----

internal sealed class FakeModuleRegistryRepository : IModuleRegistryRepository
{
    private readonly RegistryModule _module;
    public FakeModuleRegistryRepository(RegistryModule module) => _module = module;

    public Task<RegistryModule?> GetByIdAsync(Guid id, CancellationToken ct = default)
        => Task.FromResult<RegistryModule?>(id == _module.Id ? _module : null);

    public Task<RegistryModule?> GetByNameAsync(Guid orgId, string @namespace, string name, string provider, CancellationToken ct = default)
        => Task.FromResult<RegistryModule?>(null);

    public Task<(List<RegistryModule> Items, int Total)> SearchAsync(Guid orgId, string? query, int offset, int limit, CancellationToken ct = default)
        => Task.FromResult((new List<RegistryModule>(), 0));

    public Task<RegistryModule> AddAsync(RegistryModule module, CancellationToken ct = default)
        => Task.FromResult(module);

    public Task UpdateAsync(RegistryModule module, CancellationToken ct = default) => Task.CompletedTask;

    public Task DeleteAsync(Guid id, CancellationToken ct = default) => Task.CompletedTask;
}

internal sealed class FakeModuleVersionRepository : IModuleVersionRepository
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

internal sealed class FakeModuleStorageService : IModuleStorageService
{
    public Task<string> UploadArchiveAsync(Guid orgId, Guid moduleId, string version, Stream archive, CancellationToken ct = default)
        => Task.FromResult($"{orgId}/{moduleId}/{version}.tar.gz");

    public Task<Stream> DownloadArchiveAsync(string archivePath, CancellationToken ct = default)
        => Task.FromResult<Stream>(new MemoryStream());
}

internal sealed class FakeModuleMetadataExtractor : IModuleMetadataExtractor
{
    public Task<ModuleMetadataResult> ExtractAsync(Stream archive, CancellationToken ct = default)
        => Task.FromResult(new ModuleMetadataResult(
            new List<ModuleVariableInfo>(),
            new List<ModuleOutputInfo>(),
            new List<string>(),
            new List<string>(),
            Readme: null));
}
