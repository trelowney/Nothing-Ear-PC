using Xunit;
using System.Collections.Concurrent;
using System.Windows;
using EarPC.App.Dialogs;
using EarPC.Bluetooth;

namespace EarPC.Tests;

public sealed class VolumeTests
{
    private sealed class FakeControl : IVolumeControl
    {
        public VolumeState? State = new(40, false);
        public readonly ConcurrentQueue<(int? Percent, bool? Muted)> Writes = new();
        public readonly ManualResetEventSlim Gate = new(true);
        public Exception? Failure;

        public VolumeState? Read(string address) => Failure is null ? State : throw Failure;

        public void Write(string address, int? percent, bool? muted)
        {
            Gate.Wait(5000);
            Writes.Enqueue((percent, muted));
            State = new VolumeState(percent ?? State!.Percent, muted ?? State!.Muted);
        }
    }

    private static (VolumeService Service, BlockingCollection<VolumeState?> Reports, ConcurrentQueue<string> Errors) Create(
        IVolumeControl control, string? address = "AA:BB:CC:11:22:33")
    {
        var reports = new BlockingCollection<VolumeState?>();
        var errors = new ConcurrentQueue<string>();
        return (new VolumeService(control, () => address, reports.Add, errors.Enqueue), reports, errors);
    }

    private static VolumeState? Next(BlockingCollection<VolumeState?> reports)
    {
        Assert.True(reports.TryTake(out var state, 5000), "no report came");
        return state;
    }

    [Fact]
    public void RefreshReportsTheVolumeOrNothingWithoutHeadphones()
    {
        var (service, reports, _) = Create(new FakeControl());
        service.Refresh();
        Assert.Equal(new VolumeState(40, false), Next(reports));

        (service, reports, _) = Create(new FakeControl(), address: null);
        service.Refresh();
        Assert.Null(Next(reports));
    }

    [Fact]
    public void DraggingWritesOnlyTheNewestValue()
    {
        var control = new FakeControl();
        control.Gate.Reset();
        var (service, reports, _) = Create(control);
        for (int i = 1; i <= 90; i++)
        {
            service.SetPercent(i);
        }
        control.Gate.Set();
        Assert.Equal(new VolumeState(90, false), Next(reports));
        Assert.InRange(control.Writes.Count, 1, 2);
        Assert.Empty(reports);
    }

    [Fact]
    public void TurningUpEndsMuteAndZeroKeepsIt()
    {
        var control = new FakeControl { State = new VolumeState(40, true) };
        var (service, reports, _) = Create(control);
        service.SetPercent(0);
        Assert.Equal(new VolumeState(0, true), Next(reports));
        service.SetPercent(150);
        Assert.Equal(new VolumeState(100, false), Next(reports));
        service.SetMuted(true);
        Assert.Equal(new VolumeState(100, true), Next(reports));
    }

    [Fact]
    public void ARepeatedErrorIsReportedOnceAndHidesTheSlider()
    {
        var (service, reports, errors) = Create(new FakeControl { Failure = new InvalidOperationException("no sound service") });
        for (int i = 0; i < 3; i++)
        {
            service.Refresh();
            Assert.Null(Next(reports));
        }
        Assert.Equal(["no sound service"], errors);
    }

    [Fact]
    public void PanelShowsTheVolumeAndSendsChanges() => OnUiThread(() =>
    {
        var window = new TrayFlyoutWindow();
        try
        {
            var changes = new List<int>();
            var mutes = new List<bool>();
            window.VolumeChangeRequested += changes.Add;
            window.MuteChangeRequested += mutes.Add;
            Assert.Equal(Visibility.Collapsed, window.VolumeSection.Visibility);

            window.UpdateVolume(new VolumeState(40, false));
            Assert.Equal(Visibility.Visible, window.VolumeSection.Visibility);
            Assert.Equal("40%", window.VolumeLabel.Text);
            Assert.Empty(changes);

            window.VolumeSlider.Value = 62.4;
            Assert.Equal([62], changes);
            Assert.Equal("62%", window.VolumeLabel.Text);
            // A report from before the change must not pull the slider back.
            window.UpdateVolume(new VolumeState(40, false));
            Assert.Equal("62%", window.VolumeLabel.Text);

            window.VolumeMuteBtn.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Assert.Equal([true], mutes);
            window.VolumeSlider.Value = 70;
            Assert.Equal("70%", window.VolumeLabel.Text);

            window.UpdateVolume(null);
            Assert.Equal(Visibility.Collapsed, window.VolumeSection.Visibility);
        }
        finally
        {
            window.Close();
        }
    });

    private static void OnUiThread(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { action(); }
            catch (Exception ex) { failure = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(30)));
        Assert.Null(failure);
    }
}
