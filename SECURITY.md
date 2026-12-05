# Política de seguridad de ReelUs

ReelUs gestiona fotografías personales. Nos tomamos en serio cualquier informe de seguridad.

## Versiones soportadas

| Versión | Soporte |
|---|---|
| 1.0.x (MVP) | Sí |

## Cómo notificar una vulnerabilidad

- **No** abras un issue público.
- Usa el aviso privado de GitHub (*Security → Report a vulnerability*) del repositorio, o el canal de seguridad de EIRAS DEVX que se publique en la ficha de la app.
- Incluye: componente afectado, pasos de reproducción, impacto y, si es posible, una prueba de concepto **sin datos reales de terceros**.
- Prueba solo contra tus propias cuentas y entornos, o contra un entorno local levantado con `docker compose`. Están prohibidos la denegación de servicio, la ingeniería social y el acceso a datos ajenos.

Compromisos orientativos: acuse de recibo en 3 días hábiles, evaluación inicial en 10 y corrección según severidad (crítica ≤ 7 días, alta ≤ 30). Coordinaremos la divulgación contigo.

## Gestión de vulnerabilidades

1. Triaje con CVSS v4 y el impacto sobre fotos, cuentas y sesiones.
2. Corrección en una rama privada, con prueba de regresión en `tests/ReelUs.Security.Tests`.
3. Publicación, rotación de secretos si procede y nota de seguridad.
4. Actualización de `docs/THREAT_MODEL.md` cuando cambie el riesgo.

## Gestión de dependencias

- Versiones fijadas en `Directory.Packages.props` (Central Package Management) y `packages.lock.json` en modo bloqueado en CI.
- Una única fuente NuGet con Package Source Mapping (`nuget.config`).
- NuGet Audit en cada build: los avisos **altos y críticos fallan la compilación** (`NU1903`/`NU1904` como errores).
- Dependabot semanal (NuGet, GitHub Actions y Docker). CodeQL `security-extended`. Trivy sobre la imagen. SBOM CycloneDX por build.
- GitHub Actions fijadas por SHA de commit, con `permissions: contents: read` por defecto.
- Una excepción a una vulnerabilidad alta o crítica requiere registro en `docs/SECURITY_CHECKLIST.md` con justificación, responsable y fecha de caducidad (máx. 30 días).

## Rotación de secretos

| Secreto | Procedimiento | Efecto |
|---|---|---|
| `Jwt:SigningKey` | Generar (`openssl rand -base64 48`), desplegar y reiniciar | Invalida todos los access tokens (10 min); los refresh tokens siguen siendo válidos porque son opacos y van en BD. |
| Contraseña de `reelus_app` | `ALTER ROLE reelus_app PASSWORD ...`, actualizar el secreto y reiniciar | — |
| Contraseña de `reelus_migrator` | Igual; solo la usa el job de migraciones | — |
| Credenciales S3 de la app | Crear una clave nueva, desplegar y revocar la antigua | — |
| SMTP | Rotar en el proveedor y actualizar el secreto | — |
| Sesiones de un usuario | Restablecer contraseña o eliminar la cuenta revoca todas | — |
| Sesiones globales (incidente) | `UPDATE "RefreshSessions" SET "RevokedUtc" = now() WHERE "RevokedUtc" IS NULL;` | Todos deben volver a iniciar sesión |

Las claves de Data Protection (tokens de verificación y restablecimiento) se guardan en la tabla `DataProtectionKeys` y se rotan automáticamente cada 90 días.

## Alcance y limitaciones

ReelUs **no** es 100 % seguro, invulnerable ni inmune al malware. Los riesgos residuales conocidos están en `docs/THREAT_MODEL.md`, sección 4.
