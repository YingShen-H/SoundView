using AFMedia.Layout.Models;

namespace AFMedia.Layout.Ports;

public interface ILayoutStore
{
    Task<LayoutDocument> LoadAsync(CancellationToken cancellationToken = default);

    Task SaveAsync(LayoutDocument document, CancellationToken cancellationToken = default);
}
