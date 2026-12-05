# ReelUs

**Different lenses. Shared memories.** — una app de EIRAS DEVX.

ReelUs es una cámara creativa. Haces fotos con carretes, objetivos virtuales y estilos, las guardas en álbumes locales privados y compartes los recuerdos que tú elijas en álbumes colaborativos con tus amigos. No hay redes sociales públicas, seguidores, likes, publicidad, IA ni rastreadores.

## Qué incluye

| Componente | Descripción |
|---|---|
| `src/ReelUs.Mobile` | App .NET MAUI 10 (Android, iOS, Mac Catalyst, Windows). Cámara, galería y álbumes locales funcionan **sin cuenta y sin conexión**. |
| `src/ReelUs.Core` | Motor fotográfico (SkiaSharp), perfiles declarativos y validación de imágenes y rutas. |
| `src/ReelUs.Contracts` | DTOs públicos de la API. |
| `src/ReelUs.Api` | ASP.NET Core 10 Web API: Identity + JWT, autorización por recurso, rate limiting y subida con cuarentena. |
| `src/ReelUs.ImageWorker` | Proceso aislado que decodifica y recodifica las imágenes no confiables. |
| `tests/` | xUnit v3: unitarias (Core), integración (API) y seguridad (S1–S30). |

## Tecnologías

.NET 10 · .NET MAUI 10 · CommunityToolkit.Mvvm · CommunityToolkit.Maui.Camera · SkiaSharp · sqlite-net · ASP.NET Core Identity · EF Core 10 + PostgreSQL (Npgsql) · S3-compatible (AWS SDK) · ClamAV · MailKit · xUnit v3 · Testcontainers · Docker.

## Requisitos

- .NET SDK **10.0.401** o superior (ver `global.json`).
- Para la app: workloads `maui-android` (y `ios`/`maccatalyst` en macOS), Android SDK y JDK 21.
- Para el backend completo: Docker con Compose v2.

> **Rutas con caracteres no ASCII (Windows/Android):** `aapt2` de Android falla con rutas como `C:\Users\Serafín\...` (error APT2265). Clona el repositorio en una ruta ASCII o compila desde una unidad `subst`. La caché de NuGet también debe estar en una ruta ASCII (`NUGET_PACKAGES`).

## Puesta en marcha

```bash
# 1. Herramientas locales (dotnet-ef)
dotnet tool restore

# 2. Base de datos: si el proyecto Supabase es nuevo, ejecuta los SQL de supabase/ en el orden
#    de supabase/README.md. Después: SUPABASE_URL y SUPABASE_ANON_KEY (clave PÚBLICA) en .env
cp .env.example .env          # ver los comentarios de .env.example

# 3. App móvil (sin SUPABASE_URL, en Debug usa Supabase local en http://10.0.2.2:54321)
dotnet build src/ReelUs.Mobile -f net10.0-android -t:Run

# 4. (Opcional) ReelUs.Api de desarrollo; la app ya no la usa. Rellena la sección 2 de .env
docker compose up --build     # API en http://localhost:5080
# Los códigos de verificación de email aparecen en .local/mail-outbox/
```

API sin Docker (necesita PostgreSQL, S3 y ClamAV accesibles según `appsettings.Development.json`):

```bash
dotnet user-secrets --project src/ReelUs.Api set "Jwt:SigningKey" "$(openssl rand -base64 48)"
dotnet run --project src/ReelUs.Api
```

## Compilación y pruebas

```bash
dotnet build src/ReelUs.Api -c Release
dotnet build src/ReelUs.Mobile -f net10.0-android -c Release
dotnet build src/ReelUs.Mobile -f net10.0-windows10.0.19041.0

dotnet test tests/ReelUs.Core.Tests
dotnet test tests/ReelUs.Api.Tests
dotnet test tests/ReelUs.Security.Tests
REELUS_TEST_DATABASE=postgres dotnet test tests/ReelUs.Security.Tests   # PostgreSQL real vía Testcontainers
```

## Configuración

Toda la configuración del servidor está en `appsettings.json` y se sobrescribe con variables de entorno (`Seccion__Clave`). Los secretos **nunca** van en el repositorio:

| Clave | Descripción |
|---|---|
| `ConnectionStrings__Default` | PostgreSQL con el rol de mínimo privilegio `reelus_app`. |
| `Jwt__SigningKey` | Base64 de ≥ 32 bytes aleatorios. |
| `Storage__*` | Endpoint y credenciales S3; buckets `reelus-quarantine` y `reelus-published`. |
| `MalwareScanning__Host/Port` | clamd. En Production es obligatorio `ClamAv`. |
| `Email__Smtp*` | SMTP con TLS. |
| `ReverseProxy__KnownProxies__0` | IP del proxy de confianza (si no se configura, se ignora `X-Forwarded-For`). |
| `RateLimiting__*`, `Quotas__*`, `ImageProcessing__*` | Límites ajustables. |

En Production la API **se niega a arrancar** con claves de ejemplo, el escáner simulado, almacenamiento en disco local o SMTP sin configurar.

## Documentación

- [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md): arquitectura y decisiones.
- [docs/API.md](docs/API.md): endpoints, autenticación, permisos, límites y errores.
- [docs/THREAT_MODEL.md](docs/THREAT_MODEL.md): modelo de amenazas.
- [docs/PRIVACY.md](docs/PRIVACY.md): tratamiento de datos.
- [docs/DEPLOYMENT.md](docs/DEPLOYMENT.md): despliegue seguro.
- [docs/SECURITY_CHECKLIST.md](docs/SECURITY_CHECKLIST.md): checklist de publicación.
- [docs/IMPLEMENTATION_STATUS.md](docs/IMPLEMENTATION_STATUS.md): estado real del proyecto.
- [SECURITY.md](SECURITY.md): política de seguridad.

© EIRAS DEVX
