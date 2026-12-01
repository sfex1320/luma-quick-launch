using System.Threading.Channels;
using Luma.Host.Windows;
using Xunit;

namespace Luma.Host.Tests;

public sealed class DockMemoryPressureTests
{
    private sealed class Fixture : IDisposable
    {
        private readonly Channel<Action> _posted = Channel.CreateUnbounded<Action>();
        public readonly ManualResetEvent Low = new(false), High = new(false);
        public readonly DockMemoryPressure Policy;
        public int Released, Warmed;
        public bool Busy;
        public Fixture() => Policy = new(Low, High, action => _posted.Writer.TryWrite(action), () => Busy, () => Released++);
        public void Prewarm() => Policy.PrewarmWhenAvailable(() => Warmed++);
        public Task<Action> Next() => _posted.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
        public void Dispose() => Policy.Dispose();
    }

    [Fact]
    public async Task NormalMemoryPrewarmsAndPreservesHiddenDockUntilWindowsSignalsPressure()
    {
        using var f = new Fixture();
        f.Prewarm();
        Assert.Equal(1, f.Warmed);
        f.Policy.SetEligible(true);
        f.Policy.IdlePeriodElapsed();
        Assert.Equal(0, f.Released);
        f.Low.Set();
        (await f.Next())();
        Assert.Equal(1, f.Released);
        f.Policy.WorkFinished();
        f.Policy.IdlePeriodElapsed();
        Assert.Equal(1, f.Released);
    }

    [Fact]
    public async Task SustainedPressureNeedsConsentElapsedIdleAndTheLastOperationToFinish()
    {
        using var f = new Fixture { Busy = true };
        f.Low.Set();
        f.Policy.IdlePeriodElapsed();
        Assert.Equal(0, f.Released);
        f.Policy.SetEligible(true);
        f.Policy.WorkFinished();
        Assert.Equal(0, f.Released);
        f.Policy.IdlePeriodElapsed();
        Assert.Equal(0, f.Released);
        f.Policy.WorkFinished();
        f.Policy.WorkFinished();
        (await f.Next())();
        Assert.Equal(0, f.Released);
        f.Busy = false;
        f.Policy.WorkFinished();
        (await f.Next())();
        Assert.Equal(1, f.Released);
    }

    [Theory]
    [InlineData("wake")]
    [InlineData("approach")]
    [InlineData("consent-revoked")]
    [InlineData("exit")]
    public async Task QueuedLowNotificationCannotReleaseANewOrProtectedSession(string change)
    {
        using var f = new Fixture();
        f.Policy.SetEligible(true);
        f.Policy.IdlePeriodElapsed();
        f.Low.Set();
        var stale = await f.Next();
        switch (change)
        {
            case "wake": f.Policy.Cancel(); break;
            case "approach": f.Policy.Approach(); break;
            case "consent-revoked": f.Policy.SetEligible(false); break;
            case "exit": f.Policy.Dispose(); break;
        }
        stale();
        Assert.Equal(0, f.Released);
    }

    [Fact]
    public async Task PressureThatClearedBeforeDispatchDoesNotReleaseTheDock()
    {
        using var f = new Fixture();
        f.Policy.SetEligible(true);
        f.Policy.IdlePeriodElapsed();
        f.Low.Set();
        var transient = await f.Next();
        f.Low.Reset();
        transient();
        Assert.Equal(0, f.Released);
        f.Low.Set();
        (await f.Next())();
        Assert.Equal(1, f.Released);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LowStartupResumesPrewarmOnRecoveryUnlessUserAlreadyWokeTheDock(bool userWoke)
    {
        using var f = new Fixture();
        f.Low.Set();
        f.Prewarm();
        Assert.Equal(0, f.Warmed);
        f.Low.Reset();
        f.High.Set();
        var recovered = await f.Next();
        if (userWoke) f.Policy.Cancel();
        recovered();
        Assert.Equal(userWoke ? 0 : 1, f.Warmed);
    }

    [Fact]
    public void UnavailableNotificationsKeepTheWarmDock()
    {
        var warmed = false;
        var released = false;
        using var policy = new DockMemoryPressure(null, null, action => action(), () => false, () => released = true);
        policy.PrewarmWhenAvailable(() => warmed = true);
        policy.SetEligible(true);
        policy.IdlePeriodElapsed();
        Assert.True(warmed);
        Assert.False(released);
    }
}
