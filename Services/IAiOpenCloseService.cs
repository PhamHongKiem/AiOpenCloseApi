using AiOpenCloseApi.Models;

namespace AiOpenCloseApi.Services
{
    public interface IAiOpenCloseService
    {
        Task<UpdateInventoryStatusResponse> ApplyAsync(
            UpdateInventoryStatusRequest request,
            CancellationToken cancellationToken);
    }
}
