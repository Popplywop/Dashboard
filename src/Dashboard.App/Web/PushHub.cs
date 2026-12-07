using System.Text.Json;
using Dashboard.Core.Web;
using MinShell.Core;

namespace Dashboard.App.Web;

/// <summary>
/// Push channel to every open page. <see cref="Publish"/> may be called from any thread; the message is serialized
/// once and posted on the UI thread to each page that subscribed to the topic with <c>on(topic, fn)</c>.
/// </summary>
public sealed class PushHub
{
    private readonly List<PageHost> _pages = [];

    internal void Register(PageHost page) => _pages.Add(page);
    internal void Unregister(PageHost page) => _pages.Remove(page);

    public void Publish(string topic, object? data)
    {
        var json = JsonSerializer.Serialize(new { topic, data }, ApiRouter.JsonOptions);
        UiThread.Run(() =>
        {
            foreach (var page in _pages.ToList())
                if (page.IsSubscribed(topic))
                    page.PushJson(json);
        });
    }
}
