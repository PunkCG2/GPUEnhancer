namespace GpuEnhancer.App.Logic;

/// <summary>Window layout chosen from the client aspect ratio (width / height).</summary>
public enum LayoutMode
{
    Portrait,
    Landscape,
    Ultrawide,
}

/// <summary>
/// Chooses the layout mode from the window aspect ratio. Changing mode requires the ratio
/// to pass the threshold by <see cref="Hysteresis"/> (5 %), so dragging a border that sits
/// exactly on a threshold does not flicker between layouts.
/// </summary>
public sealed class LayoutSelector
{
    public const double PortraitBelow = 1.25;
    public const double UltrawideFrom = 2.1;
    public const double Hysteresis = 0.05;

    private bool _hasUpdated;

    public LayoutMode Current { get; private set; } = LayoutMode.Landscape;

    /// <summary>
    /// Returns the mode for this client size. The first valid update uses <see cref="ForAspect"/>
    /// without hysteresis. Non-positive or non-finite sizes leave <see cref="Current"/> unchanged.
    /// </summary>
    public LayoutMode Update(double width, double height)
    {
        if (!double.IsFinite(width) || !double.IsFinite(height) || width <= 0 || height <= 0)
        {
            return Current;
        }

        double aspect = width / height;

        if (!_hasUpdated)
        {
            _hasUpdated = true;
            Current = ForAspect(aspect);
            return Current;
        }

        Current = Current switch
        {
            LayoutMode.Landscape when aspect < PortraitBelow * (1 - Hysteresis) => LayoutMode.Portrait,
            LayoutMode.Landscape when aspect >= UltrawideFrom * (1 + Hysteresis) => LayoutMode.Ultrawide,
            LayoutMode.Landscape => LayoutMode.Landscape,
            LayoutMode.Portrait when aspect >= PortraitBelow * (1 + Hysteresis) => ForAspect(aspect),
            LayoutMode.Portrait => LayoutMode.Portrait,
            LayoutMode.Ultrawide when aspect < UltrawideFrom * (1 - Hysteresis) => ForAspect(aspect),
            _ => LayoutMode.Ultrawide,
        };

        return Current;
    }

    /// <summary>Mode for an aspect ratio without hysteresis.</summary>
    public static LayoutMode ForAspect(double aspect)
    {
        if (aspect < PortraitBelow)
        {
            return LayoutMode.Portrait;
        }

        if (aspect >= UltrawideFrom)
        {
            return LayoutMode.Ultrawide;
        }

        return LayoutMode.Landscape;
    }
}
