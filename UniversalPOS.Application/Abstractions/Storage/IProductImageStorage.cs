namespace UniversalPOS.Application.Abstractions.Storage;

public interface IProductImageStorage
{
    Task<string> SaveAsync(int productId, Stream content, string contentType, CancellationToken cancellationToken = default);
    Task<Stream?> OpenReadAsync(string imageKey, CancellationToken cancellationToken = default);
    Task DeleteAsync(string imageKey, CancellationToken cancellationToken = default);
}
