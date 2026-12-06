# Dashboard

A Windows desktop multitool: one process with many borderless WebView2 views, managed from the tray.

```
dotnet build
dotnet test
dotnet run --project src/Dashboard.App
```

- **Tray icon**: shows or hides views and exits the app. Double-click it to bring the views to the front.
- **Views**: drag one by its header and resize it from its edges. When you let go, it snaps to nearby views or the screen edge with a 10px gap. Layout is saved to `%LOCALAPPDATA%\Dashboard\views.json`.
- **Fake data**: `GitHub:UseFakeData` in `src/Dashboard.App/appsettings.json` is `true`. Set it to `false` to run
  `gh pr list` for real (set `GitHub:Repo` to `owner/name`, or `GitHub:WorkingDirectory` to a clone).
- **Debug**: wwwroot is served from the source folder, so press F5 in a view to pick up HTML, JS and CSS edits. DevTools: F12 / context menu.

## Layout notes

- `ApiRouter` lives in `Dashboard.Core/Web` rather than `Dashboard.App/Web`. It has no UI dependencies, so the
  routing tests run in `Dashboard.Core.Tests` without referencing WinForms.
- Window snapping math is in `Dashboard.Core/Layout/Snapper.cs` (pure and unit-tested). `ViewForm` applies it on `ResizeEnd`,
  which fires at the end of both moves and resizes.
- Push subscriptions come from the page: `on(topic, fn)` posts `subscribe` to the host, and `MainForm` sends a
  topic only to views that subscribed to it.

## Adding a view

1. Add `{ "id": "logs", "title": "Logs", "visible": true }` to `src/Dashboard.App/views.json`.
2. Create `wwwroot/views/logs/index.html` and `logs.js`.
3. Map its API routes in `src/Dashboard.App/Web/Endpoints.cs`.
