using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using ReelUs.Api.Infrastructure.Email;
using ReelUs.Api.Persistence;
using ReelUs.Contracts;
using Testcontainers.PostgreSql;

namespace ReelUs.Tests.Shared;

/// <summary>
/// In-process API host for integration tests ("Testing" environment).
/// Database: SQLite file per factory by default; PostgreSQL via Testcontainers when
/// REELUS_TEST_DATABASE=postgres and Docker is available. Storage: temp folder. Scanner: the
/// development-only EICAR detector. Image decoding: the REAL isolated worker process.
/// </summary>
public class ReelUsApiFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    public const string TestSigningKey = "dGVzdGluZy1vbmx5LWtleS1kby1ub3QtdXNlLWluLXByb2R1Y3Rpb24tMTIzNDU2";
    public const string TestIssuer = "https://test.reelus.local";
    public const string TestAudience = "reelus-tests";

    private readonly string _root = Path.Combine(Path.GetTempPath(), "reelus-tests", Guid.NewGuid().ToString("N"));
    private PostgreSqlContainer? _postgres;

    public CapturingEmailSender Emails { get; } = new();
    public CapturingLoggerProvider Logs { get; } = new();

    /// <summary>Override to tune settings (e.g. low rate limits) in derived factories.</summary>
    protected virtual IDictionary<string, string?> ExtraSettings => new Dictionary<string, string?>();

    public static bool UsePostgres => string.Equals(Environment.GetEnvironmentVariable("REELUS_TEST_DATABASE"), "postgres", StringComparison.OrdinalIgnoreCase);

    public string StorageRoot => Path.Combine(_root, "storage");

    async ValueTask IAsyncLifetime.InitializeAsync()
    {
        Directory.CreateDirectory(_root);
        if (UsePostgres)
        {
            _postgres = new PostgreSqlBuilder("postgres:17-alpine").Build();
            await _postgres.StartAsync();
        }

        using var scope = Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        if (UsePostgres)
        {
            await db.Database.MigrateAsync();
        }
        else
        {
            await db.Database.EnsureCreatedAsync();
        }
    }

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        if (_postgres is not null)
        {
            await _postgres.DisposeAsync();
        }

        try
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }

        GC.SuppressFinalize(this);
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        var settings = new Dictionary<string, string?>
        {
            ["Jwt:Issuer"] = TestIssuer,
            ["Jwt:Audience"] = TestAudience,
            ["Jwt:SigningKey"] = TestSigningKey,
            ["ConnectionStrings:Default"] = "Host=unused-in-sqlite-mode",
            ["Storage:Provider"] = "FileSystem",
            ["Storage:FileSystemRoot"] = StorageRoot,
            ["MalwareScanning:Provider"] = "DevelopmentOnlyFake",
            ["Email:Provider"] = "DevelopmentPickup",
            ["Maintenance:Enabled"] = "false",
            ["OpenApi:Enabled"] = "false",
            ["RateLimiting:Global:PermitLimit"] = "100000",
            ["RateLimiting:Register:PermitLimit"] = "100000",
            ["RateLimiting:Login:PermitLimit"] = "100000",
            ["RateLimiting:PasswordRecovery:PermitLimit"] = "100000",
            ["RateLimiting:EmailVerification:PermitLimit"] = "100000",
            ["RateLimiting:Refresh:PermitLimit"] = "100000",
            ["RateLimiting:InvitationCreate:PermitLimit"] = "100000",
            ["RateLimiting:InvitationAccept:PermitLimit"] = "100000",
            ["RateLimiting:PhotoUpload:PermitLimit"] = "100000",
            ["RateLimiting:PhotoDownload:PermitLimit"] = "100000",
        };
        foreach (var (key, value) in ExtraSettings)
        {
            settings[key] = value;
        }

        // UseSetting values are visible to Program.cs before Build() (startup validation reads them).
        foreach (var (key, value) in settings)
        {
            builder.UseSetting(key, value);
        }

        builder.ConfigureLogging(logging => logging.AddProvider(Logs));

        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IAppEmailSender>();
            services.AddSingleton<IAppEmailSender>(Emails);

            if (!UsePostgres)
            {
                services.RemoveAll<DbContextOptions<AppDbContext>>();
                services.RemoveAll<IDbContextOptionsConfiguration<AppDbContext>>();
                string dbPath = Path.Combine(_root, "reelus-test.db");
                services.AddDbContext<AppDbContext>(o => o.UseSqlite($"Data Source={dbPath};Default Timeout=30"));
            }
            else
            {
                services.RemoveAll<DbContextOptions<AppDbContext>>();
                services.RemoveAll<IDbContextOptionsConfiguration<AppDbContext>>();
                services.AddDbContext<AppDbContext>(o => o.UseNpgsql(_postgres!.GetConnectionString()));
            }
        });
    }

    // ------------------------------------------------------------------ helpers

    public sealed record TestUser(Guid Id, string Email, string Password, string DisplayName, HttpClient Client, TokenResponse Tokens);

    public async Task<TestUser> CreateUserAsync(string? name = null)
    {
        string email = $"user-{Guid.NewGuid():N}@example.test";
        string password = "Correct-Horse-" + Guid.NewGuid().ToString("N")[..8];
        string displayName = name ?? "Tester";
        using var anon = CreateClient();

        var register = await anon.PostAsJsonAsync("/api/v1/auth/register", new RegisterRequest(email, password, displayName));
        if (register.StatusCode != System.Net.HttpStatusCode.Accepted)
        {
            throw new InvalidOperationException($"Register failed: {register.StatusCode}");
        }

        string code = Emails.LastCodeFor(email) ?? throw new InvalidOperationException("No verification email captured.");
        var verify = await anon.PostAsJsonAsync("/api/v1/auth/verify-email", new VerifyEmailRequest(email, code));
        verify.EnsureSuccessStatusCode();

        var login = await anon.PostAsJsonAsync("/api/v1/auth/login", new LoginRequest(email, password));
        login.EnsureSuccessStatusCode();
        var tokens = (await login.Content.ReadFromJsonAsync<TokenResponse>())!;

        var client = CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", tokens.AccessToken);
        var me = await client.GetFromJsonAsync<UserProfileResponse>("/api/v1/users/me");
        return new TestUser(me!.UserId, email, password, displayName, client, tokens);
    }

    public HttpClient CreateClientWithToken(string token)
    {
        var client = CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }
}

/// <summary>Captures emails so tests can read verification/reset codes.</summary>
public sealed partial class CapturingEmailSender : IAppEmailSender
{
    public ConcurrentQueue<EmailMessage> Messages { get; } = new();

    public Task SendAsync(EmailMessage message, CancellationToken cancellationToken)
    {
        Messages.Enqueue(message);
        return Task.CompletedTask;
    }

    [GeneratedRegex(@"\n\n([A-Za-z0-9_\-]{20,})\n\n")]
    private static partial Regex CodePattern();

    public string? LastCodeFor(string email) =>
        Messages.Where(m => string.Equals(m.To, email, StringComparison.OrdinalIgnoreCase))
            .Select(m => CodePattern().Match(m.TextBody))
            .Where(m => m.Success)
            .Select(m => m.Groups[1].Value)
            .LastOrDefault();
}

/// <summary>Captures every formatted log line (used to prove secrets are never logged).</summary>
public sealed class CapturingLoggerProvider : ILoggerProvider
{
    public ConcurrentQueue<string> Lines { get; } = new();

    public ILogger CreateLogger(string categoryName) => new CapturingLogger(categoryName, Lines);

    public void Dispose()
    {
    }

    private sealed class CapturingLogger(string category, ConcurrentQueue<string> lines) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            lines.Enqueue($"{logLevel} {category}: {formatter(state, exception)} {exception}");
        }
    }
}
