# Privacidad técnica de ReelUs

> Documento técnico de base para el cumplimiento del RGPD y la LOPDGDD. **No** es una política de privacidad legal ni acredita cumplimiento: requiere revisión jurídica específica antes de publicar la app.

## Principios aplicados

- **Privacidad por defecto**: las fotos son privadas y locales. Nada se sube automáticamente.
- **Minimización**: sin ubicación, contactos, micrófono, analítica, publicidad, rastreadores ni reconocimiento facial.
- **Decisión expresa**: cada foto compartida requiere una confirmación explícita del usuario.

## Datos tratados

| Dato | Dónde | Finalidad | Base (orientativa) | Retención |
|---|---|---|---|---|
| Fotos locales, originales opcionales y miniaturas | Sandbox privado del dispositivo | Uso de la cámara y la galería | — (no salen del dispositivo) | Hasta que el usuario las borre o desinstale la app |
| Metadatos locales (fecha, carrete, objetivo, estilo) | SQLite en el dispositivo | Galería | — | Igual que la foto |
| Email | PostgreSQL | Cuenta, verificación y recuperación | Ejecución del servicio | Hasta borrar la cuenta |
| Hash de contraseña (Identity PBKDF2) | PostgreSQL | Autenticación | Ejecución del servicio | Hasta borrar la cuenta |
| Nombre visible | PostgreSQL | Mostrarlo a los miembros de tus álbumes | Ejecución del servicio | Hasta borrar la cuenta |
| Fotos compartidas (recodificadas, sin EXIF/GPS) y miniaturas | S3 privado | Álbumes compartidos | Ejecución del servicio / consentimiento al compartir | Hasta que su autor, el owner o la cuenta las borren |
| Original subido (temporal) | Bucket de cuarentena | Validación antimalware | Interés legítimo (seguridad) | Se borra al terminar el procesamiento; caducidad de 2 días como red de seguridad |
| Hashes de refresh token, sesiones | PostgreSQL | Seguridad de la sesión | Interés legítimo | 30 días tras caducar o revocarse |
| Hashes de invitaciones | PostgreSQL | Invitaciones | Ejecución del servicio | 30 días tras caducar o usarse |
| Eventos de auditoría (id seudónimo, tipo, recurso) | PostgreSQL + logs | Seguridad y abuso | Interés legítimo | 180 días (configurable) |
| IP | Solo en memoria para el rate limiting y en los logs de plataforma | Prevención de abuso | Interés legítimo | Según la retención de logs de la plataforma (recomendado ≤ 30 días) |

No se registran contraseñas, tokens, fotos ni cuerpos de petición.

## Eliminación

- **Foto local**: se borra del dispositivo y de todos los álbumes locales (con confirmación). Las copias compartidas no se ven afectadas.
- **Foto compartida**: su autor o el owner del álbum la eliminan. Se borran la fila y los objetos S3 al momento; si falla el borrado, la reconciliación periódica elimina los objetos huérfanos.
- **Álbum compartido**: el owner lo elimina con todas sus fotos, miembros e invitaciones.
- **Cuenta** (`DELETE /users/me`, con contraseña): borra el usuario, el perfil, las sesiones, los álbumes que posee y las fotos que ha subido. Los eventos de auditoría conservan un identificador seudónimo hasta su caducidad.
- **Copias de seguridad**: los datos eliminados permanecen en las copias hasta que rotan (máx. 35 días, recomendado). Tras restaurar una copia, se debe reaplicar la lista de cuentas eliminadas desde la auditoría (`user.account_deleted`).

## Acceso a los datos

- Solo los miembros de un álbum ven sus fotos publicadas y los nombres visibles de los demás miembros, nunca su email.
- No existen endpoints de listado de usuarios ni paneles de administración.
- Operadores: acceso a la BD y a S3 limitado a la red privada y a credenciales nominales (ver `DEPLOYMENT.md`).
- Derecho de acceso y portabilidad: pendiente de un endpoint de exportación (ver `IMPLEMENTATION_STATUS.md`). Mientras tanto, se atiende manualmente.

## Limitaciones conocidas

- Lo que un miembro descarga o guarda en su dispositivo queda fuera del control de ReelUs.
- Un código de invitación reenviado a terceros antes de usarse permite unirse al álbum.
- Las fotos se cifran en tránsito (TLS) y en reposo solo si el proveedor de almacenamiento y la BD lo tienen activado. No hay cifrado de extremo a extremo.
- En la versión Windows *unpackaged* (solo desarrollo), SecureStorage puede no estar disponible. La sesión no se guarda en lugar de guardarse de forma insegura.
