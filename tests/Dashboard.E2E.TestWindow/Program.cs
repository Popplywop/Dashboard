using System.Drawing;
using System.Windows.Forms;

namespace DashboardTestWindowApp;

/// <summary>
/// A plain top-level window the E2E tests create, move between workspaces and flash. It has no behaviour of its
/// own: the test process drives it through Win32 (SetWindowText, ShowWindow, FlashWindowEx).
/// Usage: DashboardTestWindow.exe --title T --x N --y N [--w N --h N]
/// </summary>
internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        string title = "DashboardTestWindow";
        int x = 100, y = 100, w = 500, h = 350;
        for (var i = 0; i + 1 < args.Length; i += 2)
        {
            var value = args[i + 1];
            switch (args[i])
            {
                case "--title": title = value; break;
                case "--x": x = int.Parse(value); break;
                case "--y": y = int.Parse(value); break;
                case "--w": w = int.Parse(value); break;
                case "--h": h = int.Parse(value); break;
            }
        }

        ApplicationConfiguration.Initialize();
        var form = new Form
        {
            Text = title,
            StartPosition = FormStartPosition.Manual,
            Bounds = new Rectangle(x, y, w, h),
            BackColor = Color.White,
        };
        // Big label so a screenshot of a failed run shows which window this is.
        form.Controls.Add(new Label
        {
            Text = title,
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleCenter,
            Font = new Font("Segoe UI", 32f),
        });
        Application.Run(form);
    }
}
