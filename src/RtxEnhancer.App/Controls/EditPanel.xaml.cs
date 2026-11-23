using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using RtxEnhancer.App.Localization;
using RtxEnhancer.App.Logic;
using RtxEnhancer.App.ViewModels;

namespace RtxEnhancer.App.Controls;

// The Edit tab. The DataContext is the EditorViewModel. This code does what the view model cannot: the placement of the
// three layouts, the file dialog, and the playback of the original with the Windows player. While the original plays,
// the player's picture takes the place of the frame and the cursor follows the player.
public partial class EditPanel : UserControl
{
    public static readonly DependencyProperty ModeProperty = DependencyProperty.Register(
        nameof(Mode), typeof(LayoutMode), typeof(EditPanel), new PropertyMetadata(LayoutMode.Landscape, OnModeChanged));

    // Portrait: the least height of the picture. The controls take the rest and scroll.
    private const double PortraitPictureMinHeight = 220;
    private const double LandscapeControlsWidth = 340;
    private const double UltrawideControlsWidth = 460;

    // The view model's volume that the player plays at full scale: the player cannot amplify, so 100 % and above are 1.0.
    private const double FullVolume = 100;

    // A cursor change of this size or more, while playing, moves the player. Smaller ones are the timer's lag.
    private const double SeekTolerance = 0.2;

    // Ticks to wait for the player to reach a seek before the timer takes the cursor again (1 s at the 100 ms tick).
    private const int SeekTicks = 10;

    private readonly MediaPlayer _player = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private EditorViewModel? _editor;
    private string? _openedPath;    // the file the player has open
    private bool _playing;
    private bool _playFailed;       // Windows cannot play the open file: the button stays disabled with the reason
    private bool _followingPlayer;  // true while the timer writes the cursor: that write is not a seek
    private double? _seekTarget;    // where a cursor change sent the player, until the player gets there
    private int _seekTicksLeft;

    public EditPanel()
    {
        InitializeComponent();
        DataContextChanged += (_, e) => Attach(e.NewValue as EditorViewModel);
        _timer.Tick += (_, _) => FollowPlayer();
        _player.MediaFailed += (_, _) => OnPlayFailed();
        _player.MediaEnded += (_, _) => StopPlayback();
        // The tab is hidden when another tab is chosen: the original must not keep playing with its sound.
        IsVisibleChanged += (_, e) =>
        {
            if (e.NewValue is false)
            {
                StopPlayback();
            }
        };
        // The tooltip of the play button is a text: it follows the language.
        Loc.Localizer.Changed += (_, _) => RefreshPlayButton();
        ApplyLayout();
        RefreshPlayButton();
    }

    // The layout of the window. Portrait puts the picture above the controls; the other two put them on the right.
    public LayoutMode Mode
    {
        get => (LayoutMode)GetValue(ModeProperty);
        set => SetValue(ModeProperty, value);
    }

    private static void OnModeChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        ((EditPanel)d).ApplyLayout();

    // Rebuilds the two rows or columns of this panel for the mode. The picture and the controls are the same instances.
    private void ApplyLayout()
    {
        Root.RowDefinitions.Clear();
        Root.ColumnDefinitions.Clear();
        if (Mode == LayoutMode.Portrait)
        {
            Root.RowDefinitions.Add(new RowDefinition
            {
                Height = new GridLength(1, GridUnitType.Star),
                MinHeight = PortraitPictureMinHeight,
            });
            Root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            Root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Place(PictureArea, 0, 0);
            Place(ControlsScroll, 1, 0);
            ControlsScroll.Margin = new Thickness(0, 10, 0, 0);
            return;
        }

        double controlsWidth = Mode == LayoutMode.Ultrawide ? UltrawideControlsWidth : LandscapeControlsWidth;
        Root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(controlsWidth) });
        Place(PictureArea, 0, 0);
        Place(ControlsScroll, 0, 1);
        ControlsScroll.Margin = new Thickness(12, 0, 0, 0);
    }

    private static void Place(FrameworkElement element, int row, int column)
    {
        Grid.SetRow(element, row);
        Grid.SetColumn(element, column);
    }

    // ---------- Editor ----------

    // The view model of the tab. The player follows its open file and its volume.
    private void Attach(EditorViewModel? editor)
    {
        if (ReferenceEquals(_editor, editor))
        {
            return;
        }

        StopPlayback();
        if (_editor is not null)
        {
            _editor.PropertyChanged -= OnEditorChanged;
        }
        _editor = editor;
        _openedPath = null;
        _playFailed = false;
        if (editor is not null)
        {
            editor.PropertyChanged += OnEditorChanged;
        }
        RefreshPlayButton();
    }

    private void OnEditorChanged(object? sender, PropertyChangedEventArgs e)
    {
        // Another video: the player is closed and an earlier failure is forgotten. The cursor is not written from the
        // player here: the editor already shows the new video.
        if (_editor?.Media?.Path != _openedPath)
        {
            StopPlayback(writeCursor: false);
            _openedPath = null;
            _playFailed = false;
        }
        // A cursor change while playing that the timer did not make is a seek: the player goes to the cursor.
        else if (_playing && !_followingPlayer && _editor is not null)
        {
            SeekIfMoved(_editor.CursorSeconds);
        }
        _player.Volume = PlayerVolume();
        RefreshPlayButton();
    }

    // Moves the player to the cursor when the two are further apart than the tolerance.
    private void SeekIfMoved(double cursor)
    {
        if (Math.Abs(cursor - _player.Position.TotalSeconds) <= SeekTolerance)
        {
            return;
        }
        _player.Position = TimeSpan.FromSeconds(cursor);
        _seekTarget = cursor;
        _seekTicksLeft = SeekTicks;
    }

    private void OpenButton_Click(object sender, RoutedEventArgs e)
    {
        if (_editor is null)
        {
            return;
        }

        var dialog = new OpenFileDialog
        {
            Title = Loc.Localizer["Edit_OpenVideo"],
            Filter = Loc.Localizer["Edit_VideoFileFilter"],
            Multiselect = false,
            CheckFileExists = true,
        };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true)
        {
            _ = _editor.OpenAsync(new[] { dialog.FileName });
        }
    }

    // ---------- Playback of the original ----------

    // Plays from the cursor, or pauses. The player's own picture shows in place of the frame while it plays.
    private void PlayButton_Click(object sender, RoutedEventArgs e)
    {
        if (_editor?.Media is not { } media || _playFailed)
        {
            return;
        }

        if (_playing)
        {
            StopPlayback();
            return;
        }

        if (_openedPath != media.Path)
        {
            _player.Open(new Uri(media.Path));
            _openedPath = media.Path;
        }
        // At the end of the range, or before it, the playback starts from the start of the range.
        if (_editor.CursorSeconds >= _editor.RangeEnd - 0.05 || _editor.CursorSeconds < _editor.RangeStart)
        {
            _editor.CursorSeconds = _editor.RangeStart;
        }
        _player.Volume = PlayerVolume();
        _player.Position = TimeSpan.FromSeconds(_editor.CursorSeconds);
        _player.Play();
        _playing = true;
        ShowPlaybackSurface(media.Width, media.Height);
        _timer.Start();
        RefreshPlayButton();
    }

    // Pauses the original. With writeCursor, the cursor moves to the position the player reached. Does nothing when it
    // is not playing.
    private void StopPlayback(bool writeCursor = true)
    {
        _timer.Stop();
        if (!_playing)
        {
            return;
        }

        _playing = false;
        _seekTarget = null;
        if (writeCursor && _editor is not null)
        {
            _editor.CursorSeconds = _player.Position.TotalSeconds;
        }
        _player.Pause();
        HidePlaybackSurface();
        RefreshPlayButton();
    }

    // Each tick: the cursor takes the player's position. At the end of the trim (or of the file) the playback stops,
    // and the cursor stays at that end.
    private void FollowPlayer()
    {
        if (_editor?.Media is not { } media)
        {
            StopPlayback();
            return;
        }

        double limit = Math.Min(_editor.RangeEnd, media.Duration.TotalSeconds);
        double seconds = _player.Position.TotalSeconds;

        // After a seek the player may still report the old position for a moment: the cursor keeps the seek's target
        // until the player gets there, or until the wait runs out.
        if (_seekTarget is { } target)
        {
            if (Math.Abs(seconds - target) > SeekTolerance && --_seekTicksLeft > 0)
            {
                return;
            }
            _seekTarget = null;
        }

        if (seconds >= limit)
        {
            WriteCursor(_editor, limit);
            StopPlayback();
            return;
        }
        WriteCursor(_editor, seconds);
    }

    // The timer's own write of the cursor. The change is marked, so that OnEditorChanged does not take it for a seek.
    private void WriteCursor(EditorViewModel editor, double seconds)
    {
        _followingPlayer = true;
        try
        {
            editor.CursorSeconds = seconds;
        }
        finally
        {
            _followingPlayer = false;
        }
    }

    // Windows cannot play the file: the playback ends without moving the cursor, and the button says why.
    private void OnPlayFailed()
    {
        _playFailed = true;
        _playing = false;
        _seekTarget = null;
        _timer.Stop();
        HidePlaybackSurface();
        RefreshPlayButton();
    }

    private void ShowPlaybackSurface(int width, int height)
    {
        var video = new VideoDrawing
        {
            Player = _player,
            Rect = new Rect(0, 0, Math.Max(1, width), Math.Max(1, height)),
        };
        PlaybackSurface.Fill = new DrawingBrush(video) { Stretch = Stretch.Uniform };
        PlaybackSurface.Visibility = Visibility.Visible;
        FrameImage.Visibility = Visibility.Collapsed;
    }

    private void HidePlaybackSurface()
    {
        PlaybackSurface.Visibility = Visibility.Collapsed;
        PlaybackSurface.Fill = null;
        FrameImage.Visibility = Visibility.Visible;
    }

    // Test hooks: the playing state, and the play button's action.
    internal bool IsPlayingForTest => _playing;

    internal void PressPlayForTest() => PlayButton_Click(PlayButton, new RoutedEventArgs());

    // The player's volume: the edit's volume as a fraction, never above 1.
    private double PlayerVolume() => Math.Clamp((_editor?.Volume ?? 100) / FullVolume, 0, 1);

    // Enabled with a video that Windows can play. The icon and the tooltip show the action the button does.
    private void RefreshPlayButton()
    {
        PlayButton.IsEnabled = _editor?.Media is not null && !_playFailed;
        PlayGlyph.Text = _playing ? Glyphs.Pause : Glyphs.Play;
        string tip = _playFailed
            ? Loc.Localizer["Edit_PlayUnavailable"]
            : _playing ? Loc.Localizer["Preview_PauseTip"] : Loc.Localizer["Edit_Play"];
        PlayButton.ToolTip = tip;
        AutomationProperties.SetName(PlayButton, tip);
    }
}
