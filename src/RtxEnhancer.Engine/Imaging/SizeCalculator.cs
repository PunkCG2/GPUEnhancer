using System.Globalization;

namespace RtxEnhancer.Engine;

public abstract record ScaleRequest
{
    public sealed record Factor(double Value) : ScaleRequest;      // 1, 1.5, 2, 3, 4
    public sealed record Exact(int Width, int Height) : ScaleRequest;
}

public static class SizeCalculator
{
    // Throws EngineException with a Spanish message when the request is not allowed.
    public static (int Width, int Height) Compute(int srcWidth, int srcHeight, ScaleRequest request,
        float maxScale, int maxDimension, bool requireEven)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (srcWidth < 1 || srcHeight < 1)
            throw new EngineException("La imagen de origen tiene dimensiones no válidas.");

        double s = request switch
        {
            ScaleRequest.Factor f => FactorOf(f),
            ScaleRequest.Exact e => ExactFactor(srcWidth, srcHeight, e),
            _ => throw new EngineException("Tipo de escala no admitido."),
        };

        // 1. Not smaller than the source.
        if (s < 1)
            throw new EngineException("La escala pedida es menor que la imagen original; no se admite reducir.");

        // 2. Not above the core's maximum scale (exact comparison, no tolerance).
        if (s > maxScale)
            throw new EngineException(string.Create(CultureInfo.InvariantCulture,
                $"La escala pedida ({s:0.###}x) supera el máximo de {maxScale:0.###}x."));

        // 3. Result within the core's maximum dimension.
        double rawWidth = Math.Max(1, Math.Round(srcWidth * s, MidpointRounding.AwayFromZero));
        double rawHeight = Math.Max(1, Math.Round(srcHeight * s, MidpointRounding.AwayFromZero));
        if (rawWidth > maxDimension || rawHeight > maxDimension)
            throw new EngineException(string.Create(CultureInfo.InvariantCulture,
                $"El tamaño resultante ({(long)rawWidth}x{(long)rawHeight}) supera el máximo de {maxDimension} píxeles por lado."));

        int width = (int)rawWidth;
        int height = (int)rawHeight;

        // 4. Optional: round each axis down to an even number, minimum 2.
        if (requireEven)
        {
            width = Math.Max(2, width - (width % 2));
            height = Math.Max(2, height - (height % 2));
        }

        return (width, height);
    }

    private static double FactorOf(ScaleRequest.Factor f)
    {
        if (!double.IsFinite(f.Value) || f.Value <= 0)
            throw new EngineException("El factor de escala debe ser un número positivo.");
        return f.Value;
    }

    private static double ExactFactor(int srcWidth, int srcHeight, ScaleRequest.Exact e)
    {
        if (e.Width < 1 || e.Height < 1)
            throw new EngineException("El tamaño pedido debe tener ancho y alto positivos.");
        // Keep the aspect ratio and fit inside the requested box.
        return Math.Min((double)e.Width / srcWidth, (double)e.Height / srcHeight);
    }
}
