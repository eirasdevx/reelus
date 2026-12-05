using ReelUs.Core.Validation;

namespace ReelUs.Mobile.Services.Remote;

/// <summary>
/// Conexión con el proyecto Supabase que comparten la web y la app (carretes compartidos).
///
/// La clave que va aquí es la PÚBLICA del proyecto (anon / publishable): está pensada para ir
/// dentro de los clientes, igual que en la web. Lo que protege los datos es la RLS y las
/// funciones de <c>supabase/schema.sql</c>, no el secreto de esta clave.
/// NUNCA se pone aquí la clave <c>service_role</c> ni ninguna otra clave secreta.
///
/// <c>ProjectUrl</c>, <c>AnonKey</c> y <c>LocalAnonKey</c> se generan al compilar
/// (<c>Build/SupabaseConfig.targets</c>) desde el <c>.env</c> de la raíz del repo o desde las
/// variables de entorno <c>SUPABASE_URL</c>, <c>SUPABASE_ANON_KEY</c> y <c>SUPABASE_LOCAL_ANON_KEY</c>.
/// La compilación falla si alguna es una clave secreta. Ver <c>.env.example</c>.
/// </summary>
public static partial class SupabaseConfig
{
    public const string MediaBucket = "album-media";
}

public sealed class ApiOptions
{
    public ApiOptions(Uri? baseUri, string anonKey, bool allowLocalDevelopment)
    {
        BaseUri = baseUri ?? new Uri("https://invalid.localhost/");
        AnonKey = anonKey;
        // HTTPS obligatorio; HTTP solo a loopback/emulador en Debug. Sin clave no hay servidor.
        IsConfigured = baseUri is not null
            && ApiEndpointPolicy.IsAllowed(baseUri, allowLocalDevelopment)
            && anonKey.Length is > 20 and < 2048;
    }

    public Uri BaseUri { get; }
    public string AnonKey { get; }
    public bool IsConfigured { get; }

    public static ApiOptions CreateDefault()
    {
        if (Uri.TryCreate(SupabaseConfig.ProjectUrl, UriKind.Absolute, out var url))
        {
            return new ApiOptions(EnsureSlash(url), SupabaseConfig.AnonKey, allowLocalDevelopment: false);
        }

#if DEBUG
        string local = DeviceInfo.Platform == DevicePlatform.Android ? "http://10.0.2.2:54321/" : "http://localhost:54321/";
        return new ApiOptions(new Uri(local), SupabaseConfig.LocalAnonKey, allowLocalDevelopment: true);
#else
        return new ApiOptions(null, string.Empty, allowLocalDevelopment: false);
#endif
    }

    private static Uri EnsureSlash(Uri uri) =>
        uri.AbsoluteUri.EndsWith('/') ? uri : new Uri(uri.AbsoluteUri + "/");
}
