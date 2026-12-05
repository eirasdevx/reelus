using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace ReelUs.Security.Tests;

/// <summary>
/// S30 — static checks over the repository: nothing disables TLS validation, release builds do
/// not allow cleartext traffic, and the mobile client only talks HTTPS outside local Debug.
/// </summary>
public class TransportSecurityTests
{
    private static readonly string RepoRoot = FindRepoRoot();

    [Fact] // S30
    public void S30_No_code_disables_certificate_validation()
    {
        string[] forbidden =
        [
            "ServerCertificateCustomValidationCallback",
            "DangerousAcceptAnyServerCertificateValidator",
            "RemoteCertificateValidationCallback",
            "ServicePointManager.ServerCertificateValidationCallback",
            "CheckCertificateRevocationList = false",
            "ServerCertificateValidationCallback",
        ];

        var offenders = SourceFiles("src", "*.cs")
            .SelectMany(file => forbidden.Where(f => File.ReadAllText(file).Contains(f, StringComparison.Ordinal)).Select(f => $"{file}: {f}"))
            .ToList();
        Assert.Empty(offenders);
    }

    [Fact] // S30
    public void S30_Android_release_network_config_forbids_cleartext_and_user_cas()
    {
        string path = Path.Combine(RepoRoot, "src", "ReelUs.Mobile", "Platforms", "Android", "Resources", "xml", "network_security_config.xml");
        var doc = XDocument.Load(path);
        Assert.All(doc.Descendants().Where(e => e.Attribute("cleartextTrafficPermitted") is not null),
            e => Assert.Equal("false", e.Attribute("cleartextTrafficPermitted")!.Value));
        Assert.DoesNotContain(doc.Descendants("certificates"), c => c.Attribute("src")?.Value == "user");
        Assert.Empty(doc.Descendants("domain-config"));

        string manifest = File.ReadAllText(Path.Combine(RepoRoot, "src", "ReelUs.Mobile", "Platforms", "Android", "AndroidManifest.xml"));
        Assert.DoesNotContain("usesCleartextTraffic=\"true\"", manifest, StringComparison.Ordinal);
        Assert.Contains("android:allowBackup=\"false\"", manifest, StringComparison.Ordinal);
    }

    [Fact] // S30
    public void S30_Apple_platforms_do_not_disable_ATS()
    {
        foreach (var plist in SourceFiles(Path.Combine("src", "ReelUs.Mobile", "Platforms"), "*.plist"))
        {
            string text = File.ReadAllText(plist);
            Assert.DoesNotContain("NSAllowsArbitraryLoads", text, StringComparison.Ordinal);
            Assert.DoesNotContain("NSExceptionAllowsInsecureHTTPLoads", text, StringComparison.Ordinal);
        }
    }

    [Fact] // S30
    public void S30_Release_mobile_endpoint_is_https()
    {
        // Carretes compartidos: la app habla con el Supabase de la web. La URL llega desde .env o
        // la variable de entorno SUPABASE_URL y se genera al compilar (Build/SupabaseConfig.targets).
        string url = SupabaseSetting("SUPABASE_URL");
        if (url.Length > 0)
        {
            Assert.StartsWith("https://", url, StringComparison.Ordinal);
            Assert.True(ReelUs.Core.Validation.ApiEndpointPolicy.IsAllowed(new Uri(url), allowLocalDevelopment: false));
        }

        // La compilación rechaza URLs que no sean https.
        string targets = File.ReadAllText(Path.Combine(RepoRoot, "src", "ReelUs.Mobile", "Build", "SupabaseConfig.targets"));
        Assert.Contains("'^https://[A-Za-z0-9.-]+(:[0-9]{1,5})?/?$'", targets, StringComparison.Ordinal);

        // La URL configurada nunca se acepta con desarrollo local, y sin URL Release no tiene
        // servidor (no hay caída a HTTP).
        string config = File.ReadAllText(Path.Combine(RepoRoot, "src", "ReelUs.Mobile", "Services", "Remote", "SupabaseConfig.cs"));
        Assert.Contains("SupabaseConfig.AnonKey, allowLocalDevelopment: false", config, StringComparison.Ordinal);
        Assert.Matches(@"#else\s+return new ApiOptions\(null, string\.Empty, allowLocalDevelopment: false\);", config);
    }

    [Fact] // S30b: en el cliente solo puede ir la clave pública del proyecto, nunca una secreta.
    public void S30b_Mobile_never_embeds_a_supabase_secret_key()
    {
        foreach (var file in SourceFiles(Path.Combine("src", "ReelUs.Mobile"), "*.cs"))
        {
            string text = File.ReadAllText(file);
            Assert.DoesNotContain("sb_secret_", text, StringComparison.Ordinal);
            Assert.DoesNotMatch("const string (ProjectUrl|AnonKey|LocalAnonKey) =", text);
        }

        // El .csproj importa el generador, y el generador bloquea claves secretas.
        string csproj = File.ReadAllText(Path.Combine(RepoRoot, "src", "ReelUs.Mobile", "ReelUs.Mobile.csproj"));
        Assert.Contains(@"<Import Project=""Build\SupabaseConfig.targets"" />", csproj, StringComparison.Ordinal);
        string targets = File.ReadAllText(Path.Combine(RepoRoot, "src", "ReelUs.Mobile", "Build", "SupabaseConfig.targets"));
        Assert.Contains("StartsWith('sb_secret_')", targets, StringComparison.Ordinal);
        Assert.Contains("c2VydmljZV9yb2xl|NlcnZpY2Vfcm9sZ|zZXJ2aWNlX3JvbG", targets, StringComparison.Ordinal);

        // Y los valores que se compilarían ahora mismo (entorno o .env) son claves públicas.
        foreach (string name in new[] { "SUPABASE_ANON_KEY", "SUPABASE_LOCAL_ANON_KEY" })
        {
            string value = SupabaseSetting(name);
            Assert.False(value.StartsWith("sb_secret_", StringComparison.Ordinal), $"{name} es una clave secreta.");

            string[] parts = value.Split('.');
            if (parts.Length != 3) continue; // vacía o clave publishable (sb_publishable_…)

            string payload = parts[1].Replace('-', '+').Replace('_', '/');
            payload = payload.PadRight(payload.Length + ((4 - (payload.Length % 4)) % 4), '=');
            string json = System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(payload));
            Assert.DoesNotContain("service_role", json, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Mobile_app_requests_only_minimal_permissions()
    {
        string manifest = File.ReadAllText(Path.Combine(RepoRoot, "src", "ReelUs.Mobile", "Platforms", "Android", "AndroidManifest.xml"));
        var permissions = Regex.Matches(manifest, "android.permission.([A-Z_]+)").Select(m => m.Groups[1].Value).ToHashSet();
        Assert.Equal(new HashSet<string> { "CAMERA", "INTERNET", "ACCESS_NETWORK_STATE" }, permissions);
    }

    [Fact]
    public void No_secrets_committed_in_configuration()
    {
        string prod = File.ReadAllText(Path.Combine(RepoRoot, "src", "ReelUs.Api", "appsettings.json"));
        Assert.Matches("\"SigningKey\":\\s*\"\"", prod);
        Assert.Matches("\"Default\":\\s*\"\"", prod);
        Assert.DoesNotContain("Password=", prod, StringComparison.Ordinal);
    }

    /// <summary>Mismo orden que Build/SupabaseConfig.targets: variable de entorno y, si no, la última línea del .env.</summary>
    private static string SupabaseSetting(string name)
    {
        string? env = Environment.GetEnvironmentVariable(name);
        if (!string.IsNullOrWhiteSpace(env)) return env.Trim();

        string path = Path.Combine(RepoRoot, ".env");
        if (!File.Exists(path)) return string.Empty;

        var line = File.ReadLines(path)
            .Select(l => Regex.Match(l, $@"^\s*{name}\s*=(?<v>.*)$"))
            .LastOrDefault(m => m.Success);
        return line?.Groups["v"].Value.Trim() ?? string.Empty;
    }

    private static IEnumerable<string> SourceFiles(string relative, string pattern) =>
        Directory.EnumerateFiles(Path.Combine(RepoRoot, relative), pattern, SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                     && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal));

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "ReelUs.slnx")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("Repository root not found.");
    }
}
