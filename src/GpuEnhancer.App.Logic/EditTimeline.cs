namespace GpuEnhancer.App.Logic;

/// <summary>A span of time in the source file.</summary>
public sealed record TimeRange(TimeSpan Start, TimeSpan End);

/// <summary>
/// A slow-motion section, stored in file time. <see cref="CpuFrames"/> selects ffmpeg minterpolate
/// (CPU frames, better with text) instead of the GPU frame generator.
/// </summary>
public sealed record SlowMark(TimeRange Range, int Factor, bool CpuFrames = true);

/// <summary>
/// Editing state for the timeline: a trim stack, two marks (in and out) and the slow sections.
/// Times are in file time. Trim narrows the visible range; slow sections are kept in file time,
/// so they come back when a trim is undone.
/// </summary>
public sealed class EditTimeline
{
    public const int MaxSlow = 3;
    public static readonly TimeSpan MinSlowLength = TimeSpan.FromSeconds(0.2);

    private readonly Stack<TimeRange> _trims = new();
    private readonly List<SlowMark> _slow = new();
    private TimeRange _current;
    private TimeSpan? _markIn;
    private TimeSpan? _markOut;

    public EditTimeline(TimeSpan duration)
    {
        if (duration <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(duration), duration, "Duration must be positive.");
        }

        _current = new TimeRange(TimeSpan.Zero, duration);
    }

    /// <summary>Event raised after every state change.</summary>
    public event EventHandler? Changed;

    /// <summary>The active trim, in file time. The whole video at first.</summary>
    public TimeRange Current => _current;

    /// <summary>Marks are clamped to <see cref="Current"/> when set.</summary>
    public TimeSpan? MarkIn
    {
        get => _markIn;
        set
        {
            var clamped = ClampToCurrent(value);
            if (clamped == _markIn)
            {
                return;
            }

            _markIn = clamped;
            Raise();
        }
    }

    /// <summary>Marks are clamped to <see cref="Current"/> when set.</summary>
    public TimeSpan? MarkOut
    {
        get => _markOut;
        set
        {
            var clamped = ClampToCurrent(value);
            if (clamped == _markOut)
            {
                return;
            }

            _markOut = clamped;
            Raise();
        }
    }

    public bool CanTrim => _markIn is { } inTime && _markOut is { } outTime && inTime < outTime;

    public bool CanUndoTrim => _trims.Count > 0;

    /// <summary>Narrows <see cref="Current"/> to the marks and clears them. False when the marks are not ordered.</summary>
    public bool Trim()
    {
        if (!CanTrim)
        {
            return false;
        }

        _trims.Push(_current);
        _current = new TimeRange(_markIn!.Value, _markOut!.Value);
        _markIn = null;
        _markOut = null;
        Raise();
        return true;
    }

    /// <summary>Restores the previous trim. Does nothing when there is none.</summary>
    public void UndoTrim()
    {
        if (!CanUndoTrim)
        {
            return;
        }

        _current = _trims.Pop();
        _markIn = null;
        _markOut = null;
        Raise();
    }

    /// <summary>Slow sections in file time, sorted by start. Not clipped to <see cref="Current"/>.</summary>
    public IReadOnlyList<SlowMark> Slow => _slow.AsReadOnly();

    /// <summary>
    /// Slow sections clipped to <see cref="Current"/>, as the export gets them. Sections with no overlap are left out,
    /// and so are clipped ones shorter than <see cref="MinSlowLength"/>: the engine would find them empty.
    /// </summary>
    public IReadOnlyList<SlowMark> VisibleSlow
    {
        get
        {
            var visible = new List<SlowMark>();
            foreach (var mark in _slow)
            {
                var start = TimeSpan.FromTicks(Math.Max(mark.Range.Start.Ticks, _current.Start.Ticks));
                var end = TimeSpan.FromTicks(Math.Min(mark.Range.End.Ticks, _current.End.Ticks));
                if (end - start >= MinSlowLength)
                {
                    visible.Add(mark with { Range = new TimeRange(start, end) });
                }
            }

            return visible.AsReadOnly();
        }
    }

    /// <summary>True when the marks define a section of at least <see cref="MinSlowLength"/> that fits without overlap, and fewer than <see cref="MaxSlow"/> exist.</summary>
    public bool CanAddSlow
    {
        get
        {
            if (_slow.Count >= MaxSlow || _markIn is not { } inTime || _markOut is not { } outTime)
            {
                return false;
            }

            if (outTime - inTime < MinSlowLength)
            {
                return false;
            }

            // Touching sections are allowed; only a shared interval counts as overlap.
            return !_slow.Any(existing => existing.Range.Start < outTime && inTime < existing.Range.End);
        }
    }

    /// <summary>Adds a section between the marks, with CPU frames. Factor must be 2 or 4.</summary>
    public bool AddSlow(int factor)
    {
        ValidateFactor(factor);
        if (!CanAddSlow)
        {
            return false;
        }

        _slow.Add(new SlowMark(new TimeRange(_markIn!.Value, _markOut!.Value), factor, CpuFrames: true));
        _slow.Sort((a, b) => a.Range.Start.CompareTo(b.Range.Start));
        Raise();
        return true;
    }

    /// <summary>Index refers to <see cref="Slow"/>.</summary>
    public void SetCpuFrames(int index, bool cpu)
    {
        CheckIndex(index);
        _slow[index] = _slow[index] with { CpuFrames = cpu };
        Raise();
    }

    /// <summary>Index refers to <see cref="Slow"/>.</summary>
    public void RemoveSlow(int index)
    {
        CheckIndex(index);
        _slow.RemoveAt(index);
        Raise();
    }

    /// <summary>Index refers to <see cref="Slow"/>. Factor must be 2 or 4.</summary>
    public void SetFactor(int index, int factor)
    {
        ValidateFactor(factor);
        CheckIndex(index);
        _slow[index] = _slow[index] with { Factor = factor };
        Raise();
    }

    private TimeSpan? ClampToCurrent(TimeSpan? value)
    {
        if (value is not { } time)
        {
            return null;
        }

        if (time < _current.Start)
        {
            return _current.Start;
        }

        return time > _current.End ? _current.End : time;
    }

    private void CheckIndex(int index)
    {
        if (index < 0 || index >= _slow.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(index), index, "No slow section at this index.");
        }
    }

    private static void ValidateFactor(int factor)
    {
        if (factor != 2 && factor != 4)
        {
            throw new ArgumentOutOfRangeException(nameof(factor), factor, "Slow factor must be 2 or 4.");
        }
    }

    private void Raise() => Changed?.Invoke(this, EventArgs.Empty);
}
