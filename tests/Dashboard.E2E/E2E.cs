using System.Diagnostics;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace Dashboard.E2E;

public static class E2E
{
    public const string SkipReason =
        "E2E tests run only with DASHBOARD_E2E=1 in an interactive desktop session; use scripts/run-e2e.ps1";

    /// <summary>
    /// Gate for everything that starts the app or touches the desktop. Session 0 is the services session (where
    /// Claude Code and scheduled non-interactive jobs run): there is no desktop to drive there.
    /// </summary>
    public static bool Enabled { get; } =
        Environment.GetEnvironmentVariable("DASHBOARD_E2E") == "1" && Process.GetCurrentProcess().SessionId != 0;
}

/// <summary>A fact that is skipped unless <see cref="E2E.Enabled"/>, so a plain <c>dotnet test</c> stays green and inert.</summary>
public sealed class E2EFactAttribute : FactAttribute
{
    public E2EFactAttribute()
    {
        if (!E2E.Enabled) Skip = E2E.SkipReason;
    }
}

[CollectionDefinition("Shell", DisableParallelization = true)]
public sealed class ShellCollection : ICollectionFixture<ShellFixture>;
