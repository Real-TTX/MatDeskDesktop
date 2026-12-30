using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;

namespace QuickDesk.Tests;

/// <summary>The end of a test's app (<see cref="QuickDeskTestApp"/>), after which the next test finds a sound one.</summary>
public sealed class QuickDeskTestAppTests
{
    [Fact]
    public async Task Work_that_fails_after_a_UI_test_leaves_the_next_one_a_sound_app()
    {
        var session = HeadlessUnitTestSession.GetOrStartForAssembly(typeof(QuickDeskTestApp).Assembly);
        await session.Dispatch(() =>
        {
            new Window { Content = new TextBlock { Text = "first" } }.Show();
            Dispatcher.UIThread.Post(() => throw new InvalidOperationException("late"), DispatcherPriority.Background);
        }, CancellationToken.None);

        // its fonts are there ("The given key 'fonts:SystemFonts' was not present") …
        await session.Dispatch(() => new Window { Content = new TextBlock { Text = "second" } }.Show(), CancellationToken.None);

        // … and an await comes back to its dispatcher (it waited forever for the one of the first)
        var isBack = session.Dispatch(async () =>
        {
            await Task.Delay(1);
            return Dispatcher.UIThread.CheckAccess();
        }, CancellationToken.None);
        Assert.True(await isBack.WaitAsync(TimeSpan.FromSeconds(30)));
    }
}
