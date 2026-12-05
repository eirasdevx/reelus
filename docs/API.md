# ReelUs API v1

Base: `https://api.reelus.eirasdevx.com` (configurable). Todas las rutas cuelgan de `/api/v1`.

## Convenciones

- **Autenticación**: `Authorization: Bearer <access token>` (JWT HS256, 10 min). Todo es privado salvo lo marcado como *anónimo*.
- **Sesión**: cada access token lleva `sid` (familia de sesión). Si la sesión se revoca (logout, reuse, reset de contraseña o borrado de cuenta), el token deja de valer **de inmediato** aunque no haya caducado.
- **JSON**: camelCase. Las propiedades desconocidas se rechazan con `400` (protección contra *mass assignment*).
- **Errores**: `application/problem+json` (RFC 9457) sin trazas internas; incluye `traceId`.
- **Recursos ajenos**: un álbum que no existe y uno del que no eres miembro devuelven el mismo `404`. Si eres miembro sin el rol necesario: `403`.
- **Rate limiting**: `429` con `Retry-After`. Ventanas fijas configurables (`RateLimiting:*`). Partición por usuario si está autenticado y por IP en otro caso.
- **Límites**: cuerpo general de 1 MiB; subida de 15 MiB por foto (más 1 MiB de multipart); timeout de 30 s (120 s en subida).

## Autenticación (anónimos)

| Método y ruta | Cuerpo | Respuestas | Límite |
|---|---|---|---|
| `POST /auth/register` | `{email, password(10–128), displayName(1–40)}` | `202` siempre (exista o no la cuenta); `400` política de contraseña | `register` (5/h/IP) |
| `POST /auth/verify-email` | `{email, token}` | `204`; `400` genérico | `email-verification` (10/h/IP) |
| `POST /auth/login` | `{email, password}` | `200 TokenResponse`; `401` genérico (desconocido, contraseña mala, bloqueado o sin verificar) | `login` (10/5 min/IP) |
| `POST /auth/refresh` | `{refreshToken}` | `200 TokenResponse` (rota el token); `401`. Reutilizar un token rotado revoca toda la sesión | `refresh` (30/5 min/IP) |
| `POST /auth/logout` | `{refreshToken}` | `204` siempre | `refresh` |
| `POST /auth/forgot-password` | `{email}` | `202` siempre | `password-recovery` (5/h/IP) |
| `POST /auth/reset-password` | `{email, token, newPassword}` | `204` (revoca todas las sesiones); `400` | `password-recovery` |

`TokenResponse = {accessToken, accessTokenExpiresUtc, refreshToken, refreshTokenExpiresUtc}`. El refresh token es opaco (256 bits), de un solo uso, caduca a los 14 días y la sesión dura como máximo 60 días.

Lockout de Identity: 5 fallos bloquean la cuenta 15 minutos (temporal, para que nadie pueda bloquear indefinidamente una cuenta ajena).

## Usuarios

| Método y ruta | Permiso | Cuerpo | Respuestas |
|---|---|---|---|
| `GET /users/me` | Autenticado | — | `200 {userId, email, displayName, emailVerified, createdUtc}` |
| `PATCH /users/me` | Autenticado | `{displayName}` | `200`; `400` |
| `DELETE /users/me` | Autenticado + contraseña | `{password}` | `204`; `400` contraseña incorrecta |

No existe ningún endpoint para listar o buscar usuarios. Los demás miembros solo ven tu `displayName`.

## Álbumes compartidos

| Método y ruta | Permiso | Cuerpo | Respuestas |
|---|---|---|---|
| `GET /albums` | Autenticado (solo tus álbumes) | — | `200 AlbumResponse[]` |
| `POST /albums` | Autenticado | `{name(1–60)}` | `201`; `409` cuota (50 propios) |
| `GET /albums/{albumId}` | Miembro | — | `200`; `404` |
| `PATCH /albums/{albumId}` | Owner | `{name}` | `200`; `403`; `404` |
| `DELETE /albums/{albumId}` | Owner | — | `204` (borra fotos, miembros e invitaciones) |

`AlbumResponse = {id, name, myRole: Owner|Member, ownerDisplayName, memberCount, photoCount, createdUtc, updatedUtc}`.

## Miembros

| Método y ruta | Permiso | Respuestas |
|---|---|---|
| `GET /albums/{albumId}/members` | Miembro | `200 [{userId, displayName, role, joinedUtc, isMe}]` |
| `DELETE /albums/{albumId}/members/{memberId}` | Owner | `204`; `409` si es el owner; `404` |
| `POST /albums/{albumId}/leave` | Member | `204`; `409` si eres el owner (debe eliminar el álbum) |

## Invitaciones

| Método y ruta | Permiso | Cuerpo | Respuestas | Límite |
|---|---|---|---|---|
| `POST /albums/{albumId}/invitations` | Owner | `{expiresInHours?: 1–168}` (72 por defecto) | `201 {id, token, expiresUtc}`: el token se muestra **una sola vez**; `409` con 20 activas | `invitation-create` (20/h/usuario) |
| `GET /albums/{albumId}/invitations` | Owner | — | `200 [{id, createdUtc, expiresUtc, status}]` | |
| `DELETE /albums/{albumId}/invitations/{invitationId}` | Owner | — | `204`; `404` si no es de ese álbum | |
| `POST /invitations/accept` | Autenticado | `{token}` (43 caracteres base64url) | `200 {albumId, albumName}`; `404` genérico (no existe, caducada, revocada, usada o el creador ya no es owner); `409` ya eres miembro o álbum lleno | `invitation-accept` (10/10 min/usuario) |

El token tiene 256 bits CSPRNG y solo se guarda su SHA-256. Es de un solo uso y se consume con un `UPDATE` condicional atómico.

## Fotografías

| Método y ruta | Permiso | Notas |
|---|---|---|
| `GET /albums/{albumId}/photos?offset=&limit=` | Miembro | Solo `Published`. `limit` ≤ 100. `200 PagedResponse<PhotoResponse>` |
| `POST /albums/{albumId}/photos` | Miembro | `multipart/form-data`, un único campo `file`. Cabecera **`Idempotency-Key: <GUID>`** obligatoria. Límite `photo-upload` (60/h/usuario) |
| `GET /albums/{albumId}/photos/{photoId}` | Miembro | La foto debe pertenecer a ese álbum y estar `Published` |
| `GET /albums/{albumId}/photos/{photoId}/content?variant=full\|thumbnail` | Miembro | `image/jpeg`, `nosniff`, `CSP: sandbox`, `Cache-Control: private, no-store`. Límite `photo-download` (600/min/usuario) |
| `DELETE /albums/{albumId}/photos/{photoId}` | Autor u Owner | `204`; `403` |

Respuestas de subida:

| Código | Significado |
|---|---|
| `201` | Publicada |
| `200` | Reintento con la misma `Idempotency-Key` de una foto ya publicada (sin duplicados) |
| `409` | Subida en curso con esa clave, o cuota superada (2 GiB/usuario, 2000 fotos/álbum) |
| `413` | Más de 15 MiB |
| `415` | No es JPEG ni PNG por firma binaria (la extensión y el `Content-Type` se ignoran) |
| `422` | Rechazada: corrupta, dimensiones > 24 MP o > 12 000 px, malware detectado o fallo del decodificador aislado |
| `503` | Escáner o decodificador no disponible (*fail closed*); se puede reintentar con la misma clave |

`PhotoResponse = {id, albumId, uploaderDisplayName, isMine, width, height, sizeBytes, createdUtc}`.

## Sistema

| Ruta | Acceso | Notas |
|---|---|---|
| `GET /health/live` | Anónimo | Sin comprobaciones ni detalles |
| `GET /health/ready` | Solo red interna (loopback o privada) | Comprueba la BD. Responde `Healthy`/`Unhealthy` sin detalles; `404` desde fuera |
| `GET /openapi/v1.json` | Autenticado y solo si `OpenApi:Enabled=true` | Desactivado por defecto; ocultarlo **no** es una medida de seguridad |
