# Estado de implementación — ReelUs v1.0 (MVP)

Última actualización: 2026-11-30. Leyenda: ✅ implementado y verificado · 🟡 implementado, no verificado en ejecución · ⛔ pendiente.

## Entorno de verificación

| Elemento | Estado |
|---|---|
| .NET SDK 10.0.401; workloads android, ios, maccatalyst y maui-windows | Disponible |
| Docker / Testcontainers | **No disponible**: compose, imágenes y pruebas con PostgreSQL no ejecutados |
| Smart App Control (Windows) en modo *enforce* | **Bloquea `ReelUs.Api.dll`**: las pruebas de API y seguridad compilan pero no se pueden ejecutar en este equipo |
| Ruta del proyecto con caracteres no ASCII | `aapt2` falla; el build Android se validó vía `subst` (unidad R:) y junction de NuGet `C:\nugetpk` |
| Dispositivo físico o emulador | No usado: la cámara no se ha probado en hardware |
| Mac (iOS/Mac Catalyst) | No disponible: targets no compilados |

## Fase 0 — Preparación

| Elemento | Estado |
|---|---|
| Estructura `src/`, `tests/`, `docs/`, `deploy/`, `ReelUs.slnx` | ✅ |
| CPM (`Directory.Packages.props`), lock files, NuGet Audit (alto/crítico = error), Package Source Mapping | ✅ (restore `--locked-mode` OK) |
| `CLAUDE.md`, `docs/THREAT_MODEL.md` | ✅ |
| `.gitignore`, `.env.example` (valores ficticios), User Secrets en la API | ✅ |

## Fase 1 — Cámara local

| Elemento | Estado |
|---|---|
| App MAUI con 4 pestañas (Cámara, Galería, Álbumes, Perfil) y paleta de diseño | ✅ compila Android + Windows |
| Diseño visual heredado de Carretazo: tema claro (la desechable) y oscuro (laboratorio) intercambiables en caliente, selector Automático/Claro/Oscuro en Perfil, banda amarilla/roja, cinta perforada, rótulos mono y visor de cámara siempre oscuro | 🟡 compila Android + Windows; sin revisión visual en dispositivo | Márgenes seguros de Android (`SafeAreaEdges=Container` global): el contenido ya no queda bajo la barra de estado — comprobado en dispositivo.
| Cámara real (CommunityToolkit.Maui.Camera 7.0.0): preview, captura, frontal/trasera, flash, zoom, permisos, estados de error, pausa en background | 🟡 compila; sin prueba en hardware |
| Filtros en vivo en el visor: misma matriz de color que el revelado (`RecipeLook`), aplicada a la vista previa nativa en Android (PreviewView en modo TextureView + capa hardware con ColorMatrixColorFilter); fuga de luz, viñeta y fecha dibujadas encima con la misma geometría que la foto; el grano ya **no** se imita en el visor (solo en la foto); en iOS/Windows, velo de tono aproximado. Ojo de pez y soft focus solo al revelar (se avisa en el visor) | 🟡 probado en un Android real (visor y filtros); iOS/Windows sin probar |
| Logo de ReelUs (cámara en trazo naranja/rojo) como icono adaptativo, splash y `Resources/Images/logo.svg`, en SVG | 🟡 compila; icono revisado renderizado, sin ver en el lanzador |
| Temas: arreglada la colisión de la clave `Card` (color y estilo; el color ahora es `CardBg`) y el orden del diccionario al cambiar de tema; estilos de tema para Editor, Picker, DatePicker, TimePicker, SearchBar, CheckBox, RadioButton, ProgressBar y Slider; iconos de la barra de estado según el tema (claros en cámara y visor de fotos); acento de diálogos nativos legible en claro (`values`/`values-night`) | 🟡 compila e instalado; cambio claro/oscuro/sistema sin revisar en dispositivo |
| Panel **Carretes** (pestaña antes llamada Álbumes): locales y compartidos juntos, con filtro Todos/Locales/Compartidos; cada carrete es un bote de 35 mm dibujado (`FilmCanister`): cerrado con la lengüeta y los disparos que quedan hasta el revelado, con la tira fuera y la portada al revelarse; crear (local o compartido) y unirse con código desde el mismo panel; sin sesión o sin red, aviso y solo lo local | 🟡 probado en Android con la lista vacía y sin sesión; tarjetas con carretes reales sin revisar en dispositivo |
| Cámara simplificada: barra con flash, película activa y su descripción, y girar; zoom en pastillas sobre el visor (hasta 3) y pellizco; carrusel de películas que centra la elegida; objetivo, estilo e intensidad en un panel FX plegable | 🟡 probado en un Android real |
| Pipeline de procesado (Core) con 17 películas en 7 familias (sin filtro, analógico, cine, B/N, instantánea, desechable, digital), 3 objetivos y 5 estilos; virado de color, fuga de luz y fecha impresa como datos del perfil; grano fino; intensidad global y orden determinista | 🟡 compila; pruebas nuevas escritas pero sin ejecutar (Smart App Control las bloquea en esta máquina: pasarlas en CI) |
| Fecha en la foto, en el panel de ajustes de la cámara (FX): «Carrete» (como antes), «Sí» o «No»; si se pone, 6 formatos (`'26 12 04`, `04 12 '26`, `12 04 '26`, con hora, o solo `18:42`), cada uno con la fecha de hoy como etiqueta. `DateStampOptions`/`DateStampFormats` en Core (`RecipeLook.From`, `PhotoProcessor.Process`); el visor lo enseña al momento y refresca la hora cada 15 s | 🟡 pruebas de Core pasan en local (77/77) y compila Windows; sin probar en dispositivo |
| Procesado fuera del hilo de UI, escritura atómica y miniatura | ✅ compila; lógica cubierta en Core |

## Fase 2 — Galería y álbumes locales

| Elemento | Estado |
|---|---|
| SQLite (metadatos), ficheros en sandbox, nombres internos y reconciliación al arrancar | 🟡 compila |
| Galería, pantalla completa, metadatos, borrar con confirmación, exportar (Android MediaStore / Windows Imágenes / share sheet) y compartir | 🟡 compila |
| Álbumes: crear, renombrar, portada, añadir y retirar, eliminar sin borrar fotos | 🟡 compila |
| Pruebas automatizadas de servicios MAUI | ⛔ (requieren dispositivo o test host MAUI) |

## Fase 3 — API segura

| Elemento | Estado |
|---|---|
| ASP.NET Core 10, EF Core 10 + Npgsql, migración `InitialCreate` | ✅ compila; migración generada |
| Identity: registro, verificación de email, login, refresh rotatorio con detección de reuse, logout, recuperación de contraseña y borrado de cuenta | 🟡 pruebas escritas, bloqueadas por SAC |
| Autorización global + por recurso; 404/403 | 🟡 |
| Rate limiting configurable por política; proxies de confianza explícitos | 🟡 |
| ProblemDetails, cabeceras de seguridad, límites de cuerpo y timeouts | 🟡 |
| Validación de configuración en arranque (Production) | 🟡 (prueba S29 escrita) |

## Fase 4 — Álbumes compartidos

| Elemento | Estado |
|---|---|
| Álbumes, miembros e invitaciones (hash, caducidad, revocación, uso único y consumo atómico) | 🟡 |
| Subida idempotente: cuarentena → ClamAV → worker aislado → publicado; rechazo con auditoría | 🟡 |
| Worker aislado (proceso hijo, entorno vacío, heap limit, timeout) | ✅ verificado manualmente: JPEG válido → `RUS1`; .exe → `UnsupportedFormat`; truncado → `Corrupt` |
| Descarga autorizada solo `Published`, cabeceras anti contenido activo | 🟡 |
| S3 (AWS SDK) y almacenamiento en disco para desarrollo | 🟡 (S3 no probado sin Docker) |
| Mantenimiento: retención y huérfanos | 🟡 |

## Fase 5 — Integración móvil

| Elemento | Estado |
|---|---|
| Cuenta de **Supabase Auth** (la misma que en la web): login, registro con nombre, reenvío de confirmación y correo de recuperación (los enlaces abren la web); refresh token en SecureStorage, access token en memoria | 🟡 compila; sin probar contra un proyecto real |
| Carretes compartidos sobre el Supabase de la web: lista paginada, crear (fecha de revelado, disparos por persona, película, esperar a todos, aportar para mirar), unirse con código de 6, revelar, renombrar, eliminar y olvidar; subida idempotente (`upload_photo` + Storage) desde galería y desde la foto; fotos sin revelar boca abajo; descargas firmadas y validadas | 🟡 compila Android + Windows; sin probar contra un proyecto real |
| Configuración de Supabase desde `.env` / variables de entorno (`SUPABASE_URL`, `SUPABASE_ANON_KEY`, `SUPABASE_LOCAL_ANON_KEY`), generada al compilar por `Build/SupabaseConfig.targets`; la compilación falla con `sb_secret_…`, JWT `service_role`, URL no https o valores mal formados | 🟡 target probado aislado con todos los casos; falta rellenar `.env` con el proyecto real de la web |
| Eliminar la cuenta desde la app | ⛔ retirado: Supabase no lo permite desde el cliente; necesita una función o Edge Function en el proyecto de la web (y decidir qué pasa con los carretes de los que eres dueño, `owner_id on delete restrict`) |
| Disparar directamente dentro de un carrete desde la cámara (con la película fija del carrete) | ⛔ no implementado: ahora se sube desde la galería |
| HTTPS obligatorio en Release (`ApiEndpointPolicy`, network security config) | ✅ (pruebas Core + comprobación del manifiesto generado) |
| Enlaces profundos para unirse a un carrete | ⛔ no implementado (se escribe el código de 6) |

## Fase 6 — Hardening

| Elemento | Estado |
|---|---|
| Matriz S1–S30 (`tests/ReelUs.Security.Tests`) | 🟡 compila, no ejecutada (SAC) |
| CI: build, tests, Postgres/Testcontainers, NuGet vulnerable, Gitleaks, Trivy, SBOM, CodeQL y Dependabot; actions fijadas por SHA | 🟡 escrito, no ejecutado (sin remoto) |
| Dockerfile multi-etapa no root + migrator; compose con redes internas | 🟡 no construido (sin Docker) |
| Documentación (README, SECURITY, API, ARCHITECTURE, PRIVACY, DEPLOYMENT, CHECKLIST) | ✅ |

## Pendiente (backlog priorizado)

1. Ejecutar API.Tests y Security.Tests en CI o en un equipo sin Smart App Control y corregir lo que falle.
2. Probar la cámara en dispositivos Android e iOS reales (permisos, rotación, flash, zoom, interrupciones).
3. Construir y ejecutar `docker compose` (SeaweedFS, ClamAV, migrator).
4. Enlaces profundos de invitación validados (App Links / Universal Links).
5. Exportación de datos del usuario (portabilidad RGPD).
6. Transferencia de propiedad de álbum.
7. Paginación incremental en la UI de álbumes compartidos (ahora carga las 60 fotos más recientes).
8. Aislamiento del worker a nivel de contenedor (sin red, seccomp) y attestation de app (Play Integrity / App Attest).
9. Comprobación de contraseñas filtradas (HIBP k-anonymity).
10. Notificar el crash de SkiaSharp (THREAT_MODEL §3.19).
