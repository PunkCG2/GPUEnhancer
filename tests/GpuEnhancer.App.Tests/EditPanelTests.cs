using System.Windows;
using GpuEnhancer.App.Controls;
using GpuEnhancer.App.Localization;
using GpuEnhancer.App.Logic;
using GpuEnhancer.App.ViewModels;
using Xunit;

namespace GpuEnhancer.App.Tests;

// The playback of the original on the Edit tab, on the STA thread. The file is a fake: the Windows player cannot open
// it, so these tests check the state the panel keeps (playing or not), not the picture.
public sealed class EditPanelTests
{
    // Built like the view model of the tests of the tab, without a SynchronizationContext.
    private static EditorViewModel NewEditor(FakeEnhancerService fake)
    {
        var localizer = new Localizer(AppLanguage.Es);
        var previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(null);
        try
        {
            return new EditorViewModel(fake, new GpuWorkGate(), localizer, () => false,
                (_, _, _) => Task.FromResult(@"C:\x\frame.png"), _ => true, TimeSpan.FromMilliseconds(10));
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }
    }

    // A panel with an opened video and its playback started.
    private static EditPanel PlayingPanel()
    {
        Loc.Use(new Localizer(AppLanguage.Es));
        EditorViewModel editor = NewEditor(Samples.NewFake());
        editor.OpenAsync([Samples.Clip]).GetAwaiter().GetResult();
        var panel = new EditPanel { DataContext = editor };
        panel.PressPlayForTest();
        return panel;
    }

    // While the original plays, the play button says it pauses the video (not the preview), for the tooltip and the name.
    [Fact]
    public void Play_button_while_playing_says_pause_the_video_in_tooltip_and_name()
    {
        StaHost.Run(() =>
        {
            EditPanel panel = PlayingPanel();
            string expected = Loc.Localizer["Edit_PauseTip"];

            Assert.True(panel.IsPlayingForTest);
            Assert.Equal(expected, panel.PlayButton.ToolTip);
            Assert.Equal(expected, System.Windows.Automation.AutomationProperties.GetName(panel.PlayButton));
            Assert.NotEqual(Loc.Localizer["Preview_PauseTip"], expected);
        });
    }

    // Leaving the Edit tab collapses the panel: the original must stop with it, as the Enhance tab has no control for it.
    // The panel is shown in a window: a visibility change is only seen by an element that is in a visual tree. The
    // window is not closed: closing the last window would shut down the application the other tests share.
    [Fact]
    public void Collapsing_the_panel_stops_the_playback_of_the_original()
    {
        StaHost.Run(() =>
        {
            EditPanel panel = PlayingPanel();
            new Window { Content = panel, Width = 800, Height = 600, Left = -20000, Top = -20000, ShowInTaskbar = false }.Show();
            Assert.True(panel.IsPlayingForTest);

            panel.Visibility = Visibility.Collapsed;

            Assert.False(panel.IsPlayingForTest);
        });
    }
}
