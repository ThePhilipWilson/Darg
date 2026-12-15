using Avalonia.Headless.XUnit;
using Darg.Desktop.ViewModels;
using Xunit;

namespace Darg.Desktop.Tests;

/// <summary>WOR-0506: Settings' Phone part takes the UI thread and its timer through <see cref="IUiThread"/> and
/// <see cref="IUiTimers"/> (no dispatcher of its own), so the pairing countdown is advanced by a fake and nothing waits a second.</summary>
public class PhoneViewModelSeamTests
{
    [AvaloniaFact]
    public async Task The_countdown_timer_is_made_stopped_and_runs_only_while_a_pairing_is_open()
    {
        using var app = DargApp.Make();
        await app.Start();
        var timers = new FakeUiTimers();
        var phone = new PhoneViewModel(new FakeUiThread(), timers);
        try
        {
            var tick = Assert.Single(timers.Made);
            Assert.Equal(TimeSpan.FromSeconds(1), tick.Interval);
            Assert.False(tick.IsEnabled);
            Assert.False(phone.Pairing);

            phone.PairCommand.Execute(null);
            Assert.True(phone.Pairing);
            Assert.True(tick.IsEnabled);
            Assert.StartsWith("Good for ", phone.Countdown);

            phone.CancelPairCommand.Execute(null);
            Assert.False(phone.Pairing);
            Assert.False(tick.IsEnabled);
            Assert.Equal("", phone.Countdown);
        }
        finally { phone.Detach(); }
    }
}
