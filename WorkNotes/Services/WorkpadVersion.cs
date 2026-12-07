using System;
using System.Reflection;

namespace WorkNotes.Services
{
    /// <summary>
    /// Display the actual version compiled into this executable, including
    /// the -dev suffix for unreleased builds. NuGet/SDK may append +commitSHA
    /// to informational versions; that build metadata is not user-facing.
    /// The release workflow sets Version from the approved Git tag.
    /// </summary>
    internal static class WorkpadVersion
    {
        internal static string DisplayVersion()
        {
            var assembly = typeof(App).Assembly;
            var informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?
                .InformationalVersion;
            var fallback = assembly.GetName().Version?.ToString(3) ?? "unknown";
            return Normalize(informational, fallback);
        }

        internal static string Normalize(string? informational, string fallback)
        {
            if (string.IsNullOrWhiteSpace(informational))
                return fallback;
            var normalized = informational.Split('+', 2)[0].Trim();
            return normalized.Length > 0 ? normalized : fallback;
        }
    }
}
