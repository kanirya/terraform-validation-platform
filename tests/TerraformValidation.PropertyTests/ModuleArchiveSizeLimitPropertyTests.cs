using FsCheck;
using FsCheck.Fluent;
using FsCheck.Xunit;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.Interfaces;
using TerraformValidation.Infrastructure.Services;

namespace TerraformValidation.PropertyTests;

/// <summary>
/// Feature: enterprise-platform-complete, Property 20: Module Archive Size Limit
///
/// For any module version upload, archives over 50 MB SHALL be rejected;
/// archives of 50 MB or less SHALL be accepted (assuming other validations pass).
///
/// Component under test: ModuleRegistryService.PublishVersionAsync.
///
/// Validates: Requirements 13.7
/// </summary>
public class ModuleArchiveSizeLimitPropertyTests
{
    private const long MaxArchiveSize = 50 * 1024 * 1024; // 50 MB

    // Generates archive sizes clustered tightly around the 50 MB boundary (plus
    // the exact boundary and +/- 1 byte, and a few far-away values), so the
    // property exercises the decision edge without allocating real buffers.
    private static Gen<long> ArchiveSizes()
    {
        var nearBoundary = Gen.Choose(-2 * 1024 * 1024, 2 * 1024 * 1024)
            .Select(offset => MaxArchiveSize + offset);

        var edges = Gen.Elements(new[]
        {
            0L,
            1L,
            MaxArchiveSize - 1,
            MaxArchiveSize,
            MaxArchiveSize + 1,
            200L * 1024 * 1024,
        });

        return Gen.Frequency(
                (3, nearBoundary),
                (1, edges))
            .Select(size => size < 0 ? 0L : size);
    }

    [Property(MaxTest = 100)]
    public Property OverLimitRejected_AtOrBelowLimitAccepted()
    {
        var arb = Arb.From(ArchiveSizes());

        return Prop.ForAll(arb, size =>
        {
            var moduleId = Guid.NewGuid();
            var service = BuildService(moduleId);

            using var archive = new SparseStream(size);

            if (size > MaxArchiveSize)
            {
                // Oversize archives must be rejected with a size-related error.
                try
                {
                    _ = service.PublishVersionAsync(moduleId, "1.0.0", archive)
                        .GetAwaiter().GetResult();
                    return false; // should have thrown
                }
                catch (InvalidOperationException ex)
                {
                    return ex.Message.Contains("50 MB");
                }
                catch
                {
                    return false; // wrong exception type
                }
            }

            // At or below the limit: size validation passes and publishing
            // succeeds (all other validations satisfied by the fakes); the
            // recorded archive size matches the uploaded stream length.
            try
            {
                var result = service.PublishVersionAsync(moduleId, "1.0.0", archive)
                    .GetAwaiter().GetResult();
                return result is not null && result.ArchiveSize == size;
            }
            catch
            {
                return false;
            }
        });
    }

    private static ModuleRegistryService BuildService(Guid moduleId)
    {
        var module = new RegistryModule
        {
            Id = moduleId,
            OrganizationId = Guid.NewGuid(),
            Name = "vpc",
            Namespace = "acme",
            Provider = "aws",
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };

        return new ModuleRegistryService(
            new FakeModuleRepo(module),
            new FakeVersionRepo(),
            new FakeStorage(),
            new FakeExtractor());
    }

    // A stream that reports a Length without allocating any backing buffer.
    private sealed class SparseStream : Stream
    {
        private long _length;
        private long _position;

        public SparseStream(long length) => _length = length;

        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => false;
        public override long Length => _length;

        public override long Position
        {
            get => _position;
            set => _position = value;
        }

        public override void Flush() { }

        public override int Read(byte[] buffer, int offset, int count)
        {
            var remaining = _length - _position;
            if (remaining <= 0) return 0;
            var toRead = (int)Math.Min(count, remaining);
            Array.Clear(buffer, offset, toRead);
            _position += toRead;
            return toRead;
        }

        public override long Seek(long offset, SeekOrigin origin)
        {
            _position = origin switch
            {
                SeekOrigin.Begin => offset,
                SeekOrigin.Current => _position + offset,
                _ => _length + offset
            };
            return _position;
        }

        public override void SetLength(long value) => _length = value;

        public override void Write(byte[] buffer, int offset, int count)
            => throw new NotSupportedException();
    }

    private sealed class FakeModuleRepo : IModuleRegistryRepository
    {
        private readonly RegistryModule _module;
        public FakeModuleRepo(RegistryModule module) => _module = module;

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

    private sealed class FakeVersionRepo : IModuleVersionRepository
    {
        public Task<RegistryModuleVersion?> GetAsync(Guid moduleId, string version, CancellationToken ct = default)
            => Task.FromResult<RegistryModuleVersion?>(null); // no existing version -> uniqueness passes

        public Task<List<RegistryModuleVersion>> GetAllForModuleAsync(Guid moduleId, CancellationToken ct = default)
            => Task.FromResult(new List<RegistryModuleVersion>());

        public Task<RegistryModuleVersion> AddAsync(RegistryModuleVersion version, CancellationToken ct = default)
            => Task.FromResult(version);

        public Task DeleteAsync(Guid id, CancellationToken ct = default) => Task.CompletedTask;
        public Task IncrementDownloadCountAsync(Guid id, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class FakeStorage : IModuleStorageService
    {
        // Does not read the stream, so the sparse stream stays allocation-free.
        public Task<string> UploadArchiveAsync(Guid orgId, Guid moduleId, string version, Stream archive, CancellationToken ct = default)
            => Task.FromResult($"{orgId}/{moduleId}/{version}.tar.gz");

        public Task<Stream> DownloadArchiveAsync(string archivePath, CancellationToken ct = default)
            => Task.FromResult<Stream>(new MemoryStream());
    }

    private sealed class FakeExtractor : IModuleMetadataExtractor
    {
        // Does not read the stream, so the sparse stream stays allocation-free.
        public Task<ModuleMetadataResult> ExtractAsync(Stream archive, CancellationToken ct = default)
            => Task.FromResult(new ModuleMetadataResult(
                new List<ModuleVariableInfo>(),
                new List<ModuleOutputInfo>(),
                new List<string>(),
                new List<string>(),
                null));
    }
}
