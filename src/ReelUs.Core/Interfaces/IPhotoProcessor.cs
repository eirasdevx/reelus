using ReelUs.Core.Imaging;
using ReelUs.Core.Models;

namespace ReelUs.Core.Interfaces;

public interface IPhotoProcessor
{
    /// <summary>
    /// Runs the full deterministic pipeline. CPU-bound: callers on a UI thread must offload it.
    /// </summary>
    /// <param name="stampDate">Date (and time) printed by the date stamp (local time). Null = now.</param>
    /// <param name="dateStamp">When the date stamp is printed and whether it shows the time. Null = the film decides, date only.</param>
    ProcessedPhoto Process(ReadOnlySpan<byte> input, PhotoRecipe recipe, ImageLimits limits, int seed, DateTime? stampDate = null, DateStampOptions? dateStamp = null, CancellationToken cancellationToken = default);
}
