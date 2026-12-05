# Arquitectura de ReelUs

## Visión general

Monolito modular con un cliente MAUI offline-first. La seguridad del backend **no** depende de que el cliente sea íntegro.

```text
┌──────────────── ReelUs.Mobile (MAUI) ────────────────┐
│ Features: Camera · Gallery · Albums · SharedAlbums    │
│           Authentication · Settings                   │
│ Services/Local: SQLite (metadatos) + ficheros privados│
│ Services/Remote: HttpClient + TokenStore (SecureStore)│
└──────────────┬───────────────────────────────────────┘
               │ uses
        ┌──────▼──────┐    ┌──────────────────┐
        │ ReelUs.Core │    │ ReelUs.Contracts │  ◄── DTOs públicos
        │  Imaging    │    └──────────────────┘
        │  Validation │
        └──────▲──────┘
               │ uses                      proceso hijo (stdin/stdout)
┌──────────────┴─── ReelUs.Api ────────────┐   ┌──────────────────────┐
│ Features/*Endpoints (minimal APIs)       │──►│ ReelUs.ImageWorker   │
│ Security: TokenService, AlbumAuthz,      │   │ decode → re-encode   │
│           RateLimiting, AuditLogger      │   └──────────────────────┘
│ Infrastructure: S3, ClamAV, SMTP, Worker │
│ Persistence: EF Core + Identity (PgSQL)  │
└──────────────────────────────────────────┘
```

## Decisiones técnicas

| Decisión | Motivo |
|---|---|
| Monolito modular, minimal APIs agrupadas por feature | Sencillez y poca ceremonia. Cada feature es un fichero de endpoints legible. |
| ASP.NET Core Identity con JWT propio, no OIDC externo | Sin dependencia de terceros en el MVP. Identity aporta hashing (PBKDF2), lockout y tokens de verificación y reset mantenidos por Microsoft. No hay criptografía propia: los JWT son HS256 vía `Microsoft.IdentityModel` y los tokens opacos usan CSPRNG + SHA-256. |
| Access token de 10 min + refresh opaco rotatorio con detección de reutilización | Sigue las recomendaciones de OAuth 2.0 Security BCP. La comprobación de sesión en cada petición hace efectivas logout y revocación al instante. |
| Autorización por recurso (`IAuthorizationService` + `AlbumAuthorizationHandler`) | El rol sale siempre de la BD. Hay una sola función de acceso (`AlbumAccessService`) para todos los endpoints. |
| 404 para no miembros | Evita revelar la existencia de álbumes ajenos. |
| Decodificación en un **proceso** aislado | Se observó un crash nativo de Skia con un JPEG malformado (ver THREAT_MODEL §3.7). Un fallo del worker solo rechaza la subida. |
| Validación estructural JPEG/PNG en C# antes de Skia | Defensa en profundidad: la mayoría de ficheros hostiles no llegan nunca al código nativo. |
| Pipeline fotográfico determinista con matrices de color afines compuestas | Una sola pasada de color por foto. Los perfiles son datos validados, no código. |
| SQLite (sqlite-net) en el móvil, imágenes como ficheros | Sin BLOBs. Escritura atómica (tmp + rename) y reconciliación al arrancar. |
| Subidas síncronas con máquina de estados | Más simple que una cola. El semáforo limita el coste. Los estados `Pending/Quarantined/Validated/Published/Rejected` quedan persistidos y el job de mantenimiento limpia los abandonados. |
| Almacenamiento S3 con dos buckets (cuarentena y publicadas) | Separación física. Las claves se generan en el servidor y se validan con lista blanca. |
| Idempotencia por `(álbum, autor, Idempotency-Key)` con índice único | Los reintentos nunca duplican fotos. El cliente deriva la clave de (foto local, álbum). |
| Sin sincronización bidireccional | Los álbumes compartidos requieren conexión. Lo local nunca se sube solo. |

## Pipeline fotográfico (móvil)

Captura → validación (`ImageInspector`) → decodificación segura con submuestreo nativo (`SafeImageDecoder`) → orientación EXIF → **geometría** (fisheye: remapeo de barril con interpolación bilineal) → **carrete** y **estilo** (matrices de color compuestas, interpoladas por intensidad) → **efectos** (glow soft focus, viñeteado, grano con semilla) → JPEG sin metadatos → miniatura de 512 px → guardado atómico.

El orden es fijo y la semilla del grano se deriva del id de la foto, así que el resultado es determinista.

## Pipeline de subida (servidor)

```text
Auth → AlbumAccess(Contribute) → Idempotency-Key → límites de tamaño/forma → cuota
  → fila Pending → ImageInspector (firma, estructura, dimensiones)
  → objeto en quarantine/ (Quarantined) → ClamAV (fail closed)
  → ImageWorker: decode/orient/strip/re-encode + thumbnail (Validated)
  → objetos en photos/ (Published) → borrar original de cuarentena
```

## Datos

PostgreSQL: Identity (`AspNetUsers`…), `UserProfiles`, `SharedAlbums`, `AlbumMembers` (PK compuesta), `AlbumInvitations` (`TokenHash` único), `SharedPhotos` (índice único de idempotencia), `RefreshSessions` (`TokenHash` único, `FamilyId`), `SecurityAuditEvents` y `DataProtectionKeys`. Todas las fechas son UTC. Las FK tienen `ON DELETE CASCADE` donde la vida del hijo depende del padre.

Móvil (SQLite): `photos`, `albums` y `album_photos` (índice único álbum+foto). Sin tokens ni imágenes.

## Pruebas

- `ReelUs.Core.Tests`: validación de imágenes, pipeline (carretes distintos, determinismo, fisheye, soft focus, eliminación de EXIF) y rutas.
- `ReelUs.Api.Tests`: flujos funcionales con `WebApplicationFactory` (SQLite por defecto, PostgreSQL con Testcontainers).
- `ReelUs.Security.Tests`: matriz S1–S30 y comprobaciones estáticas de transporte.
