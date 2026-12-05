# CLAUDE.md — instrucciones para trabajar en ReelUs

## Arquitectura (resumen)

Monolito modular. **No** añadir microservicios, CQRS, buses de eventos ni Kubernetes.

```
ReelUs.Mobile ──► ReelUs.Core            (+ Supabase de la web para carretes compartidos)
ReelUs.Api    ──► ReelUs.Core, ReelUs.Contracts, ReelUs.ImageWorker (proceso hijo)
ReelUs.ImageWorker ──► ReelUs.Core
```

- **Carretes compartidos = Supabase de la web** (mismo proyecto, mismo esquema `supabase/schema.sql` del repo de la web). Así un carrete se crea, se une y se ve igual desde la web y desde la app. El móvil habla con Supabase Auth, las funciones RPC, PostgREST y Storage (`Services/Remote/CarretesClient.cs`, `AuthService.cs`). La app ya **no** usa `ReelUs.Api`; la API sigue en el repo sin cliente hasta decidir qué se hace con ella.
- Lo local (cámara, galería, álbumes locales, SQLite) no cambia y nunca sube nada solo.
- El esquema de Supabase vive en el repo de la web. `supabase/` de este repo es una **copia exacta** para montar el proyecto desde aquí (orden en `supabase/README.md`): no se edita aquí. Si la app necesita algo nuevo del servidor, se añade en la web (función `security definer` o política), se documenta y se vuelve a copiar. `supabase/comprobar_app.sql` es propio de este repo y solo lee.

- `Core` no conoce la UI ni la API. Imaging = SkiaSharp. Los perfiles (carretes, objetivos y estilos) son **datos** en `ProfileCatalog`, nunca código.
- La API usa minimal APIs por feature (`Features/<Feature>/<Feature>Endpoints.cs`). Las entidades EF (`Persistence/Entities`) nunca se devuelven al cliente: siempre DTOs de `ReelUs.Contracts`.
- Móvil: MVVM con CommunityToolkit.Mvvm (`[ObservableProperty] public partial ...`). Las páginas están en `Features/<Feature>`.

## Comandos

```bash
dotnet tool restore
dotnet build src/ReelUs.Api
dotnet build src/ReelUs.Mobile -f net10.0-android      # ruta ASCII obligatoria para aapt2
dotnet build src/ReelUs.Mobile -f net10.0-windows10.0.19041.0
dotnet test tests/ReelUs.Core.Tests
dotnet test tests/ReelUs.Api.Tests
dotnet test tests/ReelUs.Security.Tests
dotnet ef migrations add <Nombre> --project src/ReelUs.Api --output-dir Persistence/Migrations
docker compose up --build
```

Versiones de paquetes: **solo** en `Directory.Packages.props`. Tras cambiar dependencias, regenera los lock files (`dotnet restore`) y haz commit de los `packages.lock.json`.

## Reglas de seguridad (no negociables)

1. Todo endpoint es privado por defecto (fallback policy). Lo anónimo se marca con `.AllowAnonymous()` explícito.
2. Toda operación sobre álbumes o fotos pasa por `AlbumAccessService.AuthorizeAsync` con la `AlbumOperations` adecuada. No miembro → **404**; miembro sin rol → **403**.
3. Las fotos se filtran siempre por `AlbumId` **y** `Id`. Solo se sirven las `Published`.
4. Nunca se aceptan del cliente `OwnerId`, roles, `UploaderId`, claves de almacenamiento ni estados. JSON con `UnmappedMemberHandling.Disallow`.
5. Bytes de imagen no confiables: `ImageInspector` (gestionado) → escáner → `IImageSanitizer` (proceso aislado). **Nunca** decodificar uploads dentro del proceso de la API.
6. Nunca registrar contraseñas, tokens, cabeceras `Authorization`, cuerpos de petición ni bytes de imagen. Usar `AuditLogger` para eventos de seguridad.
7. Nunca desactivar la validación TLS ni permitir cleartext en Release. No añadir `ServerCertificateCustomValidationCallback`.
8. Tokens aleatorios con `SecureTokens.Create()` (CSPRNG). Persistir solo `SecureTokens.Hash()`.
9. Rutas de fichero: solo nombres generados (`SafeFileName`, `StorageKeys`) y `PathGuard.ResolveWithin`.
10. No introducir secretos. Los valores de ejemplo deben estar en `StartupSafety.KnownExampleSecrets`.
11. Nada de WebViews, código descargado, plugins dinámicos, SDKs de publicidad ni analítica.
12. Permisos móviles: solo cámara y red. Añadir uno nuevo exige actualizar el modelo de amenazas y `TransportSecurityTests`.

### Reglas del cliente Supabase (móvil)

13. En la app solo va la clave **pública** del proyecto (`SUPABASE_ANON_KEY` en `.env` → `SupabaseConfig.AnonKey`, generada por `Build/SupabaseConfig.targets`). Jamás `service_role` ni `sb_secret_…` (lo bloquea la compilación y lo comprueba `S30b`).
14. La autoridad es la RLS y las funciones del esquema (`create_album`, `join_album`, `upload_photo`…). El cliente no envía dueños, roles, contadores ni estados; los límites del cliente son solo para no hacer viajes inútiles.
15. Rutas del bucket `album-media` solo con uuids y la forma `albums/<uuid>/photos/<uuid>.jpg` (validada con `CarretesClient.IsMediaPath`). Las URLs firmadas se aceptan solo si apuntan a nuestro host.
16. Imágenes remotas (subidas por otras personas, también desde la web): se valida tamaño y firma de formato y se muestran con el decodificador del sistema. **No** se decodifican con SkiaSharp en la app (ver hallazgo 3.19 del modelo de amenazas).

## Restricciones para futuras modificaciones

- No avanzar a nuevas funciones sociales sin pruebas de autorización (añádelas en `tests/ReelUs.Security.Tests`).
- Toda migración debe ser revisable. No aplicar migraciones automáticamente en Production.
- Mantén `docs/IMPLEMENTATION_STATUS.md` al día y no marques nada como hecho sin implementarlo y verificarlo.
- Antes de usar una API o un paquete nuevo, verifica que existe en la versión fijada (XML docs o compilación).

## Avisos del entorno de desarrollo actual

- Windows **Smart App Control** está activo y bloquea algunas DLL sin firmar recién compiladas (p. ej. `ReelUs.Api.dll`), lo que impide ejecutar localmente las pruebas de la API. Ejecútalas en CI (Linux) o en un entorno sin esa política. No intentes eludir la política.
- Docker no está instalado en la máquina de desarrollo original.
