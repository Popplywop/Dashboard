namespace MinShell.Core;

/// <summary>Dark ContextMenuStrip look shared by the bar and desktop menus.</summary>
public sealed class DarkMenuRenderer : ToolStripProfessionalRenderer
{
    private static readonly Color Background = Color.FromArgb(0x1C, 0x1E, 0x24);
    private static readonly Color Text = Color.FromArgb(0xE4, 0xE4, 0xE7);
    private static readonly Color Disabled = Color.FromArgb(0x71, 0x71, 0x7A);

    public DarkMenuRenderer() : base(new Colors()) => RoundedEdges = true;

    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
    {
        e.TextColor = e.Item.Enabled ? Text : Disabled;
        base.OnRenderItemText(e);
    }

    protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
    {
        e.ArrowColor = Text;
        base.OnRenderArrow(e);
    }

    private sealed class Colors : ProfessionalColorTable
    {
        private static readonly Color Hover = Color.FromArgb(0x2E, 0x32, 0x3B);
        private static readonly Color Border = Color.FromArgb(0x3A, 0x3D, 0x45);
        public override Color ToolStripDropDownBackground => Background;
        public override Color ImageMarginGradientBegin => Background;
        public override Color ImageMarginGradientMiddle => Background;
        public override Color ImageMarginGradientEnd => Background;
        public override Color MenuBorder => Border;
        public override Color MenuItemBorder => Hover;
        public override Color MenuItemSelected => Hover;
        public override Color MenuItemSelectedGradientBegin => Hover;
        public override Color MenuItemSelectedGradientEnd => Hover;
        public override Color SeparatorDark => Border;
        public override Color SeparatorLight => Border;
        public override Color CheckBackground => Hover;
        public override Color CheckSelectedBackground => Hover;
        public override Color CheckPressedBackground => Hover;
    }
}
