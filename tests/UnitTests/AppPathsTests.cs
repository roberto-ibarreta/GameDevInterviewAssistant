using InterviewAssistant.Core;

namespace UnitTests;

public class AppPathsTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "gdia-paths-" + Guid.NewGuid().ToString("N"));

    public AppPathsTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    [Fact]
    public void Installed_apps_keep_data_in_local_app_data()
    {
        var paths = AppPaths.Resolve(_dir);
        Assert.False(paths.IsPortable);
        Assert.Equal(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), AppPaths.AppFolderName), paths.Root);
    }

    [Fact]
    public void The_portable_marker_keeps_data_beside_the_app()
    {
        File.WriteAllText(Path.Combine(_dir, AppPaths.PortableMarkerFileName), "");
        var paths = AppPaths.Resolve(_dir);
        Assert.True(paths.IsPortable);
        Assert.Equal(Path.Combine(_dir, "Data"), paths.Root);
        Assert.StartsWith(paths.Root, paths.DatabaseFile);
    }
}
