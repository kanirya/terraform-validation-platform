using TerraformValidation.Application.DTOs;

namespace TerraformValidation.Application.Interfaces;

public interface IWorkerManager
{
    Task RegisterWorkerAsync(string workerId, CancellationToken ct = default);
    Task DeregisterWorkerAsync(string workerId, CancellationToken ct = default);
    Task<List<WorkerStatus>> GetWorkerStatusAsync(CancellationToken ct = default);
    int GetDesiredWorkerCount(int queueLength);
}
