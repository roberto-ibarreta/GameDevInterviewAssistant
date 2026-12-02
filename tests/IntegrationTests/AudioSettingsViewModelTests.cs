using InterviewAssistant.App;
using InterviewAssistant.App.ViewModels;
using InterviewAssistant.Audio;
using InterviewAssistant.Core;
using InterviewAssistant.Core.Audio;
using InterviewAssistant.Core.Models;
using InterviewAssistant.Core.Settings;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace IntegrationTests;

/// <summary>Audio page commands, using the real DI graph with fake devices.</summary>
public class AudioSettingsViewModelTests : IAsyncLifetime
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "gdia-avm-" + Guid.NewGuid().ToString("N"));

    public ValueTask InitializeAsync() { Directory.CreateDirectory(_dir); return ValueTask.CompletedTask; }

    public ValueTask DisposeAsync()
    {
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, true); } catch (IOException) { }
        return ValueTask.CompletedTask;
    }

    private sealed class Device(AudioChannel channel) : ICaptureDevice
    {
        public string Name => $"Fake {channel}";
        public NativeAudioFormat Format { get; } = new(48000, 2, 32, SampleEncoding.IeeeFloat);
        public double? ReportedLatencyMs => null;
        public bool FollowsDefault => false;
        public bool Disposed { get; private set; }
        public event CaptureDataHandler? DataAvailable { add { } remove { } }
        public event Action<Exception?>? Stopped { add { } remove { } }
        public void Start() { }
        public void Stop() { }
        public void Dispose() => Disposed = true;
    }

    private sealed class Factory : ICaptureDeviceFactory
    {
        public List<Device> Opened { get; } = [];
        public event EventHandler? DevicesChanged { add { } remove { } }
        public ICaptureDevice Open(AudioChannel channel, AudioSettings settings)
        {
            var d = new Device(channel);
            lock (Opened) Opened.Add(d);
            return d;
        }
    }

    private sealed class Devices : IAudioDeviceService
    {
        public IReadOnlyList<AudioDeviceInfo> GetDevices(AudioDeviceFlow flow) => [];
        public bool IsProcessLoopbackSupported => true;
        public event EventHandler<AudioDevicesChangedEventArgs>? DevicesChanged { add { } remove { } }
    }

    [Fact(Timeout = 30000)]
    public async Task Device_tests_can_be_stopped_while_running()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        App.ConfigureServices(services, new AppPaths(_dir));
        var factory = new Factory();
        services.AddSingleton<ICaptureDeviceFactory>(factory);   // last registration wins
        services.AddSingleton<IAudioDeviceService>(new Devices());
        var sp = services.BuildServiceProvider();
        var vm = sp.GetRequiredService<AudioSettingsViewModel>();
        var capture = sp.GetRequiredService<CaptureAudioStreamSource>();

        vm.TestMicrophoneCommand.Execute(null);
        vm.TestSystemAudioCommand.Execute(null);
        Assert.True(await WaitAsync(() => capture.IsCapturing(AudioChannel.Candidate) && capture.IsCapturing(AudioChannel.Interviewer)));
        Assert.True(vm.TestingMicrophone);
        Assert.Equal("Stop microphone test", vm.MicTestLabel);
        // The regression: the Stop buttons were disabled while the test task was running.
        Assert.True(vm.TestMicrophoneCommand.CanExecute(null));
        Assert.True(vm.TestSystemAudioCommand.CanExecute(null));

        vm.TestMicrophoneCommand.Execute(null);
        Assert.True(await WaitAsync(() => !capture.IsCapturing(AudioChannel.Candidate) && !vm.TestingMicrophone));
        Assert.True(capture.IsCapturing(AudioChannel.Interviewer)); // the other test keeps running

        vm.TestSystemAudioCommand.Execute(null);
        Assert.True(await WaitAsync(() => !capture.IsCapturing(AudioChannel.Interviewer) && !vm.TestingSystemAudio));
        Assert.Equal("Test microphone", vm.MicTestLabel);
        lock (factory.Opened) Assert.All(factory.Opened, d => Assert.True(d.Disposed));
        await sp.DisposeAsync();
    }

    private static async Task<bool> WaitAsync(Func<bool> condition)
    {
        for (var i = 0; i < 500 && !condition(); i++) await Task.Delay(10);
        return condition();
    }
}
