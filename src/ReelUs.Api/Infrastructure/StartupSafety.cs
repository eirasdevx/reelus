namespace ReelUs.Api.Infrastructure;

/// <summary>
/// Fail-fast configuration checks. In Production the API refuses to start with example keys,
/// weak signing keys, development-only adapters or default credentials.
/// </summary>
public static class StartupSafety
{
    /// <summary>Values that appear in the repository (.env.example, appsettings.Development.json, tests).</summary>
    internal static readonly string[] KnownExampleSecrets =
    [
        "REPLACE_WITH_BASE64_32_BYTES_MINIMUM_RANDOM_KEY",
        "ZGV2ZWxvcG1lbnQtb25seS1rZXktZG8tbm90LXVzZS1pbi1wcm9kdWN0aW9uISE=",
        "dGVzdGluZy1vbmx5LWtleS1kby1ub3QtdXNlLWluLXByb2R1Y3Rpb24tMTIzNDU2",
        "reelus_dev_password",
        "change_me",
        "reelus_s3_dev_key",
        "reelus_s3_dev_secret",
        "change_me_s3_admin",
    ];

    public static void Validate(IConfiguration configuration, IHostEnvironment environment)
    {
        var errors = new List<string>();
        var jwt = configuration.GetSection(JwtOptions.Section).Get<JwtOptions>() ?? new JwtOptions();

        // Always enforced, in every environment.
        if (string.IsNullOrWhiteSpace(jwt.Issuer) || string.IsNullOrWhiteSpace(jwt.Audience))
        {
            errors.Add("Jwt:Issuer and Jwt:Audience are required.");
        }

        byte[]? key = TryDecode(jwt.SigningKey);
        if (key is null || key.Length < 32)
        {
            errors.Add("Jwt:SigningKey must be a base64 value of at least 32 bytes.");
        }

        if (jwt.AccessTokenMinutes is < 1 or > 60)
        {
            errors.Add("Jwt:AccessTokenMinutes must be between 1 and 60.");
        }

        if (environment.IsProduction())
        {
            if (ContainsExample(jwt.SigningKey))
            {
                errors.Add("Jwt:SigningKey is an example value.");
            }

            string connection = configuration.GetConnectionString("Default") ?? string.Empty;
            if (string.IsNullOrWhiteSpace(connection) || ContainsExample(connection))
            {
                errors.Add("ConnectionStrings:Default is missing or uses an example password.");
            }

            var storage = configuration.GetSection(StorageOptions.Section).Get<StorageOptions>() ?? new StorageOptions();
            if (storage.Provider != StorageProvider.S3)
            {
                errors.Add("Storage:Provider must be S3 in Production.");
            }

            if (string.IsNullOrWhiteSpace(storage.AccessKey) || string.IsNullOrWhiteSpace(storage.SecretKey)
                || ContainsExample(storage.AccessKey) || ContainsExample(storage.SecretKey))
            {
                errors.Add("Storage credentials are missing or use example values.");
            }

            var scanner = configuration.GetSection(MalwareScanningOptions.Section).Get<MalwareScanningOptions>() ?? new MalwareScanningOptions();
            if (scanner.Provider != MalwareScannerProvider.ClamAv)
            {
                errors.Add("MalwareScanning:Provider must be ClamAv in Production (the fake scanner is development-only).");
            }

            var email = configuration.GetSection(EmailOptions.Section).Get<EmailOptions>() ?? new EmailOptions();
            if (email.Provider != EmailProvider.Smtp || string.IsNullOrWhiteSpace(email.SmtpHost) || string.IsNullOrWhiteSpace(email.FromAddress)
                || ContainsExample(email.SmtpPassword))
            {
                errors.Add("Email must use a configured SMTP provider in Production.");
            }
        }
        else if (!environment.IsDevelopment() && !environment.IsEnvironment("Testing"))
        {
            // Staging and other environments: no development adapters either.
            var scanner = configuration.GetSection(MalwareScanningOptions.Section).Get<MalwareScanningOptions>() ?? new MalwareScanningOptions();
            if (scanner.Provider == MalwareScannerProvider.DevelopmentOnlyFake)
            {
                errors.Add("The development-only malware scanner is not allowed in this environment.");
            }
        }

        if (errors.Count > 0)
        {
            // Messages name settings only; they never include secret values.
            throw new InvalidOperationException("Unsafe configuration: " + string.Join(" ", errors));
        }
    }

    public static bool IsDevelopmentLike(IHostEnvironment environment) =>
        environment.IsDevelopment() || environment.IsEnvironment("Testing");

    private static bool ContainsExample(string value) =>
        KnownExampleSecrets.Any(example => value.Contains(example, StringComparison.OrdinalIgnoreCase));

    private static byte[]? TryDecode(string value)
    {
        try
        {
            return string.IsNullOrWhiteSpace(value) ? null : Convert.FromBase64String(value);
        }
        catch (FormatException)
        {
            return null;
        }
    }
}
