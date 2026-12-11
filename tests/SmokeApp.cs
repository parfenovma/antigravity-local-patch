using System;
using System.IO;

internal static class SmokeApp
{
    private static void Main()
    {
        string marker = Environment.GetEnvironmentVariable("ANTIGRAVITY_PATCH_SMOKE_MARKER");
        if (!String.IsNullOrEmpty(marker)) File.WriteAllText(marker, "launched");
    }
}
