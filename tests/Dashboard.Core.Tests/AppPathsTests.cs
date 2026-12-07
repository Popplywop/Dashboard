using Dashboard.Core.Hosting;

namespace Dashboard.Core.Tests;

public sealed class AppPathsTests
{
    private const string Local = @"C:\Users\x\AppData\Local";
    private const string Cfg = @"C:\temp\e2e-cfg";

    [Fact]
    public void NoConfigDir_UsesLocalAppDataDashboard()
    {
        Assert.Equal(Path.Combine(Local, "Dashboard"), AppPaths.DataFolder(null, Local));
        Assert.Equal(Path.Combine(Local, "Dashboard", "views.json"), AppPaths.ViewStatePath(null, Local));
        Assert.Equal(Path.Combine(Local, "Dashboard", "WebView2"), AppPaths.WebView2UserDataFolder(null, Local));
    }

    [Fact]
    public void ConfigDir_RedirectsEverythingIntoIt()
    {
        Assert.Equal(Cfg, AppPaths.DataFolder(Cfg, Local));
        Assert.Equal(Path.Combine(Cfg, "views.json"), AppPaths.ViewStatePath(Cfg, Local));
        Assert.Equal(Path.Combine(Cfg, "WebView2"), AppPaths.WebView2UserDataFolder(Cfg, Local));
    }
}
