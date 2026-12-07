using System.Globalization;

namespace Dashboard.Core.Hosting;

/// <summary>Extra Chromium arguments for the WebView2 environment, built from app settings.</summary>
public static class BrowserArguments
{
    /// <summary>Null or blank means off (true, null). A port 1..65535 is accepted; anything else returns false.</summary>
    public static bool TryParseDevToolsPort(string? value, out int? port)
    {
        port = null;
        if (string.IsNullOrWhiteSpace(value)) return true;
        if (int.TryParse(value.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var p) && p is >= 1 and <= 65535)
        {
            port = p;
            return true;
        }
        return false;
    }

    public static string? Build(int? devToolsPort)
        => devToolsPort is int p ? "--remote-debugging-port=" + p.ToString(CultureInfo.InvariantCulture) : null;
}
