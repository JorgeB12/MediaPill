using System.Windows;
using System.Windows.Controls;
using MediaPill.Services;
using MediaPill.WindowsTests.Infrastructure;
using Xunit;

namespace MediaPill.WindowsTests;

[Collection(WpfTestCollection.Name)]
public class OutputPickerTests(WpfApplicationLifetime wpf)
{
    [Fact]
    public async Task PickerEnumeratesWithoutChangingOutputAndDetachesOnBack()
    {
        using var settings = SettingsTestHelper.Override(new AppSettings { PauseOnDisconnect = false });
        using var media = new MediaService();
        using var theme = new ThemeService();
        var outputs = wpf.Run(() => new AudioOutputs(media));
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var window = wpf.Run(() =>
        {
            var flyout = new FlyoutWindow(media, theme) { Outputs = outputs };
            FlyoutTestContext.ConfigureOffScreen(flyout);
            outputs.DevicesChanged += () =>
            {
                if (!outputs.Enumerating) ready.TrySetResult();
            };
            return flyout;
        });
        void Click(string name) => ((Button)window.FindName(name)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        try
        {
            wpf.Run(() =>
            {
                Assert.False(outputs.IsWatching);
                window.Show();
                window.UpdateMedia(SyntheticMedia.PlayingSession(), true);
                Click("OutputButton");
                Assert.True(outputs.IsWatching);
                Assert.False(FlyoutReflection.IsProgressTimerEnabled(window));
            });
            await ready.Task.WaitAsync(TimeSpan.FromSeconds(15));
            wpf.Run(() =>
            {
                Assert.All(outputs.Devices, d => Assert.NotNull(OutputSwitch.EndpointId(d.Id)));
                Assert.Equal(outputs.Devices.Count(), ((StackPanel)window.FindName("OutputList")).Children.Count);
                Click("OutputBack");
                Assert.False(outputs.IsWatching);
                Assert.True(FlyoutReflection.IsProgressTimerEnabled(window));
            });
        }
        finally
        {
            wpf.Run(() =>
            {
                window.Close();
                outputs.Dispose();
            });
        }
    }
}
