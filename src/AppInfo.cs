using System;
using System.Reflection;

[assembly: AssemblyTitle("CleanC")]
[assembly: AssemblyProduct("CleanC · C 盘空间助手")]
[assembly: AssemblyVersion("1.0.4.0")]
[assembly: AssemblyFileVersion("1.0.4.0")]
[assembly: AssemblyInformationalVersion("1.0.4")]

namespace CleanC {
public static class AppInfo {
    public const string Version = "1.0.4";
    public const string DefaultApiBase = "http://124.70.158.227:8081/api";

    public static string ResolveApiBase() {
        string env = Environment.GetEnvironmentVariable("CLEANC_API_BASE");
        if (string.IsNullOrWhiteSpace(env)) {
            env = Environment.GetEnvironmentVariable("CLEANC_FEEDBACK_API");
        }
        if (!string.IsNullOrWhiteSpace(env)) {
            return env.Trim().TrimEnd('/');
        }
        return DefaultApiBase;
    }

    public static string ResolveApiUrl(string apiBase, string pathOrUrl) {
        if (string.IsNullOrWhiteSpace(pathOrUrl)) return "";
        string trimmed = pathOrUrl.Trim();
        if (trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) {
            return trimmed;
        }
        string cleanBase = (apiBase ?? DefaultApiBase).Trim().TrimEnd('/');
        if (cleanBase.EndsWith("/api", StringComparison.OrdinalIgnoreCase) &&
            trimmed.StartsWith("/api/", StringComparison.OrdinalIgnoreCase)) {
            return cleanBase + trimmed.Substring(4);
        }
        if (trimmed.StartsWith("/")) {
            Uri baseUri;
            if (Uri.TryCreate(cleanBase, UriKind.Absolute, out baseUri)) {
                return baseUri.GetLeftPart(UriPartial.Authority) + trimmed;
            }
        }
        return cleanBase + "/" + trimmed.TrimStart('/');
    }
}
}
