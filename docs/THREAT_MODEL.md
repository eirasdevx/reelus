# ReelUs — Modelo de amenazas

Estado: v1.0 (MVP). Revisar en cada cambio que añada una superficie remota nueva.

Referencias consultadas (2026-11-30). Las versiones deben revisarse antes de cada release:

| Estándar | Versión usada como referencia |
|---|---|
| OWASP API Security Top 10 | 2023 (API1–API10) |
| OWASP ASVS | 5.0.0 |
| OWASP MASVS | 2.1.0 (incluye MASVS-PRIVACY) |
| OWASP MASTG | edición vigente en mas.owasp.org |

> ReelUs **no** declara cumplimiento íntegro de ninguno de estos estándares. Se usan como guía.
> La verificación real se limita a las pruebas automatizadas descritas en `docs/SECURITY_CHECKLIST.md`.

## 1. Alcance y diagrama

```text
 ┌───────────────────────┐   HTTPS (TLS del SO)   ┌──────────────────────┐
 │ App móvil (MAUI)      │ ─────────────────────▶ │ Reverse proxy / TLS  │
 │ - Cámara + Skia       │                        └─────────┬────────────┘
 │ - SQLite (metadatos)  │                                  │ red privada
 │ - Ficheros privados   │                        ┌─────────▼────────────┐
 │ - SecureStorage (RT)  │                        │ ReelUs.Api (ASP.NET) │
 └───────────────────────┘                        │  ├─ Identity + JWT    │
        ▲ no confiable                            │  ├─ Authz por recurso│
                                                  │  └─ Upload pipeline  │
                                                  └──┬──────┬──────┬─────┘
                                       proceso hijo  │      │      │ TCP interno
                                  ┌──────────────────▼┐  ┌──▼───┐ ┌▼────────┐
                                  │ ReelUs.ImageWorker│  │ PgSQL│ │ ClamAV  │
                                  │ (decodifica)      │  └──────┘ └─────────┘
                                  └───────────────────┘   ┌──────────────────┐
                                                          │ S3 privado       │
                                                          │ quarantine/ pub/ │
                                                          └──────────────────┘
```

Límites de confianza:

- **TB1**: dispositivo ↔ API (internet). Todo lo que llega del cliente es no confiable.
- **TB2**: API ↔ ImageWorker. Los bytes de imagen no confiables solo se decodifican en el worker.
- **TB3**: API ↔ datos (PostgreSQL, S3, ClamAV). Red privada y credenciales de mínimo privilegio.
- **TB4**: app ↔ sistema operativo (cámara, almacenamiento, compartir).

## 2. Activos

| Activo | Dónde vive | Impacto si se compromete |
|---|---|---|
| Fotografías locales | Sandbox privado de la app | Alto (privacidad) |
| Fotografías compartidas | S3 privado (`published`) | Alto |
| Álbumes, miembros | PostgreSQL / SQLite local | Medio |
| Credenciales (hash) | PostgreSQL (`AspNetUsers`, hash de Identity) | Alto |
| Access tokens (JWT, 10 min) | Memoria de la app | Alto, durante su vida |
| Refresh tokens | SecureStorage (cliente); solo hash SHA-256 en el servidor | Alto |
| Tokens de invitación | Solo hash SHA-256 en el servidor | Medio |
| Datos personales (email, nombre visible) | PostgreSQL | Medio-alto (RGPD) |
| Clave de firma JWT, credenciales BD/S3/SMTP | Gestor de secretos / variables de entorno | Crítico |
| Base de datos | Red privada | Crítico |
| Infraestructura (contenedores, host) | Proveedor | Crítico |
| Cadena de suministro (NuGet, imágenes, Actions) | CI | Crítico |

## 3. Amenazas, controles, pruebas y riesgo residual

Notación STRIDE: **S**poofing, **T**ampering, **R**epudiation, **I**nformation disclosure, **D**enial of service, **E**levation of privilege.
Las pruebas `S#` corresponden a la numeración de la sección 30 del master prompt, implementadas en `tests/`.

### 3.1 Acceso a álbumes ajenos / BOLA / IDOR (E, I) — API1:2023

- **Controles**: política global `RequireAuthenticatedUser`. Las operaciones sobre álbumes pasan por `IAuthorizationService` con un handler basado en recursos (`AlbumAuthorizationHandler`) que consulta la pertenencia real en BD. Los GUID no sustituyen a la autorización. Un no-miembro recibe **404**, igual que si el álbum no existiera. Las consultas de fotos filtran siempre por `AlbumId` **y** `PhotoId`.
- **Pruebas**: S5, S6, S7, S26, S27.
- **Residual**: un error de programación futuro en un endpoint nuevo que no invoque el handler. Mitigación: checklist de revisión y la prueba de “todos los endpoints exigen autenticación”.

### 3.2 Robo de sesión (S, I) — API2:2023

- **Controles**: access token JWT HS256 de 10 min con validación de firma, emisor, audiencia, expiración y algoritmo (solo `HS256`) y `ClockSkew` de 30 s. Refresh token aleatorio de 256 bits, guardado solo como hash y rotado en cada uso. **Detección de reutilización**: presentar un refresh token ya rotado revoca toda la familia de sesión. Cada petición comprueba que la sesión (`sid`) sigue activa, así que el logout y la revocación son efectivos de inmediato. En el cliente, el RT se guarda en SecureStorage y el AT solo en memoria. No se registran tokens.
- **Pruebas**: S2, S3, S4, rotación y reuse (API tests), S25.
- **Residual**: un dispositivo comprometido (root con malware) puede extraer el RT de SecureStorage. Un AT robado es válido hasta 10 min si no se revoca la sesión.

### 3.3 Fuerza bruta y credential stuffing (S) — API2/API4:2023

- **Controles**: rate limiting por IP en `register`, `login`, `forgot-password`, `refresh` y `verify-email`. Lockout de Identity **temporal** (5 intentos → 15 min) para que nadie pueda bloquear indefinidamente una cuenta ajena. Política de contraseñas de longitud ≥ 10. Mensajes genéricos: login responde igual a usuario inexistente, contraseña errónea, bloqueado o sin verificar; `register` y `forgot-password` responden siempre 202.
- **Pruebas**: S23, enumeración (API tests).
- **Residual**: credential stuffing distribuido desde muchas IP. Pendiente: comprobación de contraseñas filtradas (k-anonymity HIBP) y CAPTCHA/attestation.

### 3.4 Inyección SQL (T, I) — API8:2023

- **Controles**: solo EF Core LINQ, sin SQL crudo con concatenación.
- **Pruebas**: S15.
- **Residual**: bajo.

### 3.5 Broken Function Level Authorization / escalada de privilegios (E) — API5:2023

- **Controles**: solo dos roles (`Owner`, `Member`) almacenados en servidor. Las operaciones de gestión exigen `AlbumOperations.Manage`. El rol nunca se lee del cliente. No existen endpoints administrativos.
- **Pruebas**: S8, S9, S10.
- **Residual**: bajo.

### 3.6 Mass assignment / manipulación de peticiones (T) — API3:2023

- **Controles**: DTOs específicos por operación en `ReelUs.Contracts`. JSON con `UnmappedMemberHandling = Disallow`, de modo que `ownerId`, `role`, `isAdmin`, `uploaderId` o `storageKey` provocan 400. `OwnerId`, `UploaderId` y las claves de almacenamiento salen del contexto autenticado o del servidor.
- **Pruebas**: S9, S24.
- **Residual**: bajo.

### 3.7 Subida de archivos maliciosos / exploits de decodificador (T, E, D) — API4/API8:2023

- **Controles** (pipeline de cuarentena):
  - Límite de petición de 16 MiB y de archivo de 15 MiB, leído con un tope estricto.
  - Firma binaria JPEG/PNG; se ignoran la extensión y el `Content-Type` del cliente.
  - Lectura de cabeceras (IHDR / SOFn) en C# gestionado **sin decodificar**: dimensiones ≤ 12 000 px por lado y ≤ 24 MP.
  - Escaneo antimalware (ClamAV `INSTREAM`).
  - Decodificación **solo** en el proceso hijo `ReelUs.ImageWorker`: entorno vacío (sin secretos), sin argumentos derivados de la petición, entrada por stdin, límite de heap gestionado, timeout con terminación del árbol de procesos y concurrencia limitada.
  - Recodificación a JPEG sin metadatos (se elimina EXIF/GPS) y miniatura de 512 px.
  - Solo se sirve el resultado recodificado. El original se borra de cuarentena.
- **Pruebas**: S17, S18, S19, S20, S21, S22, EICAR (escáner de desarrollo).
- **Residual**: vulnerabilidades 0-day en libjpeg-turbo/libpng/Skia. El worker comparte contenedor con la API: el aislamiento es de **proceso**, no de contenedor (pendiente: contenedor dedicado sin red o gVisor). El límite de heap no cubre la memoria nativa de Skia, que se acota con el límite de píxeles previo y el límite de memoria del contenedor.

### 3.8 Path traversal (T, I)

- **Controles**: las claves de objeto y los nombres de fichero locales se generan en el servidor/app a partir de GUID y se validan con una lista blanca (`SafeStorageKey`, `SafeFileName`). Las rutas resueltas deben quedar dentro de la raíz. No se usan nunca nombres del usuario.
- **Pruebas**: S16 (Core + Api).
- **Residual**: bajo.

### 3.9 Denegación de servicio y agotamiento de almacenamiento (D) — API4:2023

- **Controles**: rate limiter global y por política. Límites de cuerpo de petición en Kestrel. Timeouts de cabeceras y de petición. Semáforo de procesamiento de imágenes. Cuotas configurables: almacenamiento por usuario, fotos por álbum, miembros por álbum, álbumes por usuario e invitaciones activas por álbum. Pre-chequeo de píxeles antes de decodificar (bombas de descompresión).
- **Pruebas**: S19, S20, S23, cuotas (API tests).
- **Residual**: DDoS volumétrico (corresponde al CDN/WAF, fuera de alcance). Con varias instancias, el rate limiting en memoria no es global (ver `DEPLOYMENT.md`).

### 3.10 Abuso de invitaciones (S, E)

- **Controles**: token de 256 bits generado con `RandomNumberGenerator` y guardado solo como hash SHA-256. Caduca (72 h por defecto), es revocable, de un solo uso y se consume atómicamente con un `UPDATE … WHERE consumed IS NULL` condicional. Antes de añadir al miembro se comprueba que el creador sigue siendo Owner. Aceptar exige autenticación. El token es independiente del `albumId`. Hay rate limit en creación y aceptación, y una respuesta única para invitación inválida, caducada, revocada o usada.
- **Pruebas**: S11, S12, S13, S14.
- **Residual**: un token reenviado por el invitado a terceros antes de usarse. Es inherente al modelo de enlace compartible; el owner puede revocarlo o expulsar al miembro.

### 3.11 Interceptación de tráfico (I, T)

- **Controles**: HTTPS obligatorio en producción, con HSTS y redirección. Android: `network_security_config` sin cleartext en Release. iOS: ATS por defecto. El cliente rechaza URL base no-HTTPS fuera de Debug/loopback (`ApiEndpointPolicy`). No se desactiva nunca la validación de certificados.
- **Pruebas**: S30 (política + escaneo de código fuente).
- **Residual**: CA del sistema comprometida. Sin certificate pinning en el MVP (decisión consciente por su riesgo operativo).

### 3.12 Aplicaciones modificadas / cliente no íntegro (T, E)

- **Controles**: el backend no confía en el cliente y toda autorización es del lado servidor. No hay secretos en el binario ni client secrets.
- **Residual**: los bots pueden usar la API con cuentas reales. Se evaluarán Play Integrity / App Attest en el futuro, solo como señal adicional.

### 3.13 Fuga de secretos (I)

- **Controles**: `.gitignore`, `.env.example` con valores ficticios y User Secrets en desarrollo. Validación de arranque en Production: rechaza claves de ejemplo, claves JWT cortas, escáner falso y almacenamiento en disco local. Gitleaks en CI. El worker se lanza con entorno vacío.
- **Pruebas**: S29, Gitleaks.
- **Residual**: un error humano en la configuración del gestor de secretos.

### 3.14 Dependencias comprometidas (T, E)

- **Controles**: Central Package Management con versiones fijas, `packages.lock.json` (proyectos no-MAUI) con `--locked-mode` en CI, `nuget.config` con una sola fuente y Package Source Mapping. NuGet Audit (alto/crítico = error), Dependabot, CodeQL, Trivy, SBOM y Actions fijadas por SHA con `permissions` mínimos.
- **Residual**: compromiso de un paquete legítimo antes de que exista advisory.

### 3.15 Repudio y auditoría (R)

- **Controles**: tabla `SecurityAuditEvent` y logs estructurados para login fallido, accesos denegados, cambios de miembros, invitaciones, subidas rechazadas, malware y revocaciones. Los valores se sanean (sin CR/LF y truncados) y no hay endpoint público de auditoría.
- **Residual**: los logs dependen de la retención configurada en la plataforma.

### 3.16 Exposición de información (I) — API8:2023

- **Controles**: ProblemDetails sin stack traces, sin cabecera `Server`, OpenAPI solo cuando `OpenApi:Enabled=true` (desactivado en Production por defecto) y health checks sin detalle. Los miembros solo ven `displayName` de otros miembros, nunca su email. No existe endpoint de listado de usuarios.
- **Residual**: bajo.

### 3.17 SSRF — API7:2023

- **Controles**: la API **no** descarga recursos de URLs proporcionadas por usuarios. Las conexiones salientes van solo a hosts de configuración (S3, ClamAV, SMTP).
- **Residual**: no aplica en el MVP. Revisar si se añaden URLs remotas.

### 3.18 Amenazas locales en el móvil (I, T)

- **Controles**: fotos en `AppDataDirectory` (sandbox) y SQLite sin tokens. Escrituras atómicas (tmp + move) con reconciliación al arrancar. Sin permisos de ubicación, contactos, micrófono ni almacenamiento general (Android minSdk 29 + MediaStore para exportar). Sin WebViews ni código descargado.
- **Residual**: dispositivo rooteado o copia de seguridad del SO. `android:allowBackup=false` evita las copias automáticas de Android.

## 3.19 Hallazgo verificado durante el desarrollo

**Crash nativo del decodificador JPEG de SkiaSharp 4.158.0 (win-x64).** Un JPEG con la tabla Huffman (DHT) a cero provocó una violación de acceso (`0xC0000005`) dentro de `SKCodec.Create`, que tumbó el proceso de pruebas entero (2026-11-30).

- **Impacto si ocurriera dentro de la API**: denegación de servicio del proceso y potencial corrupción de memoria explotable.
- **Mitigaciones aplicadas**:
  1. Validación estructural gestionada de JPEG/PNG en `ImageInspector`: DHT, DQT, SOF y SOS, lista blanca de modos SOF0/1/2 y campos IHDR. El caso concreto se rechaza ahora antes de llegar a Skia (prueba `Corrupt_jpeg_is_rejected_by_decoder`).
  2. La decodificación de archivos remotos ocurre **solo** en `ReelUs.ImageWorker`. Un crash ahí termina el proceso hijo y la subida se rechaza (`DecoderFailure`).
- **Pendiente**: notificar el caso a los mantenedores de SkiaSharp con un reproductor mínimo y repetir la prueba en linux-x64 y en futuras versiones.
- **App móvil**: con los carretes en Supabase (3.20), las fotos de otras personas ya **no** pasan por el saneado del servidor. La app no las decodifica con SkiaSharp: valida tamaño y firma de formato y las muestra con el decodificador del sistema. Solo SkiaSharp procesa capturas de su propia cámara.

## 3.20 Carretes compartidos en Supabase (cambio de arquitectura)

La app móvil comparte carretes con la web usando el **mismo proyecto Supabase** (Auth, PostgREST, RPC y Storage). `ReelUs.Api` deja de estar en el camino de los datos compartidos.

| Amenaza | Control | Riesgo residual |
|---|---|---|
| Acceso a carretes ajenos (BOLA) | RLS en `albums`, `album_members`, `photos`, `profiles` y `storage.objects`; las funciones `album_detail`/`albums_overview` son *security invoker* | Depende de que el esquema de la web siga correcto: las pruebas de autorización viven en ese repo |
| Saltarse límites (disparos, carrete cerrado, ruta de archivo) | `upload_photo` es la única autoridad (`for update`, ruta exacta, prórroga de 15 min acotada en servidor) | — |
| Fuerza bruta de códigos de 6 | `join_album` cuenta fallos por cuenta (10 / 15 min) | Un atacante con muchas cuentas multiplica los intentos |
| Archivo malicioso subido directamente a Storage (sin pasar por la web) | Bucket privado, `file_size_limit` 6 MiB, tipos `image/jpeg|png|webp`; el móvil valida tamaño y firma de formato y no decodifica con SkiaSharp | **Sin saneado en servidor**: un archivo manipulado llega a los decodificadores del sistema (móvil) y del navegador (web) de la gente del carrete. Se acepta mientras no exista una función que recodifique en servidor |
| Clave del proyecto en el cliente | Solo la clave pública (`anon`/publishable); prueba `S30b` impide claves `service_role`/`sb_secret_` | La clave pública permite llamar a la API como anónimo: todo lo útil exige sesión y RLS |
| Robo de sesión en el móvil | Refresh token en SecureStorage, access token solo en memoria, rotación de Supabase | — |
| Eliminación de cuenta | No disponible desde el cliente | Pendiente de una función en el proyecto de la web |

## 4. Riesgos aceptados en el MVP

1. Aislamiento del decodificador a nivel de proceso, no de contenedor/microVM.
2. Rate limiting en memoria (por instancia).
3. Sin certificate pinning.
4. Sin attestation de app (Play Integrity / App Attest).
5. Sin detección de contraseñas filtradas.
6. Un token de invitación puede reenviarse antes de usarse.
7. Los antivirus no garantizan detectar malware: el control principal es la recodificación.
