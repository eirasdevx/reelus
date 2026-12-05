# Despliegue seguro de ReelUs API

> `docker-compose.yml` es **solo para desarrollo**. Este documento describe el despliegue de producción. Nada de esto se ha desplegado todavía, y el dominio `api.reelus.eirasdevx.com` es una propuesta cuya existencia o registro no se ha comprobado.

## Topología recomendada

```text
Internet ──TLS 1.2+──► Reverse proxy / LB (HSTS, WAF opcional)
                              │ red privada
                        ReelUs API (N réplicas, no root, read-only FS)
                              │ red privada sin salida a internet
          ┌───────────────────┼─────────────────────┬──────────────┐
     PostgreSQL 17      S3 privado (2 buckets)   clamd (ClamAV)   SMTP (TLS)
```

- Solo el proxy expone 443. La API escucha en 8080 dentro de la red privada.
- PostgreSQL, S3 y ClamAV **nunca** son accesibles desde internet.
- ClamAV necesita salida restringida a los mirrors de firmas (freshclam).

## Imagen

```bash
docker build -f deploy/Dockerfile.api --target runtime  -t reelus-api:<version> .
docker build -f deploy/Dockerfile.api --target migrator -t reelus-migrator:<version> .
```

- Base oficial `mcr.microsoft.com/dotnet/aspnet:10.0`, usuario no root (`APP_UID`) y ficheros propiedad de root.
- En producción, fija las imágenes base por **digest** (`@sha256:...`) y deja que Dependabot las actualice.
- Ejecución: `--read-only --tmpfs /tmp --cap-drop ALL --security-opt no-new-privileges`, sin `--privileged` y sin montar el socket de Docker. Límites recomendados: 2 vCPU y 1,5 GiB (el worker de imágenes tiene un heap de 768 MiB y como mucho 2 en paralelo).
- Escanea con Trivy antes de publicar (lo hace el CI).

## Configuración obligatoria (variables o gestor de secretos)

```text
ASPNETCORE_ENVIRONMENT=Production
ConnectionStrings__Default=Host=...;Database=reelus;Username=reelus_app;Password=<secreto>;SSL Mode=VerifyFull
Jwt__Issuer=https://api.reelus.eirasdevx.com
Jwt__Audience=reelus-mobile
Jwt__SigningKey=<base64 de ≥ 32 bytes>
Storage__ServiceUrl / Storage__Region / Storage__AccessKey / Storage__SecretKey
MalwareScanning__Host=clamav
Email__SmtpHost / Email__SmtpUser / Email__SmtpPassword / Email__FromAddress
ReverseProxy__KnownProxies__0=<IP del proxy>   # o KnownNetworks__0=10.0.0.0/24
AllowedHosts=api.reelus.eirasdevx.com
```

`StartupSafety` impide arrancar con claves de ejemplo, claves JWT cortas, escáner simulado, almacenamiento en disco o SMTP sin configurar. Usa un gestor de secretos (Azure Key Vault, AWS Secrets Manager, Vault…) inyectado como variables de entorno. Nunca uses ficheros en la imagen.

## Base de datos

1. Crea los roles con `deploy/postgres/01-roles.sh` o su equivalente gestionado: `reelus_migrator` (propietario del esquema, DDL) y `reelus_app` (solo DML). Ninguno es superusuario.
2. Aplica las migraciones **como paso controlado del despliegue**, nunca desde la API:
   ```bash
   docker run --rm reelus-migrator:<version> --connection "Host=...;Username=reelus_migrator;Password=..."
   ```
   Revisa el SQL antes (`dotnet ef migrations script --idempotent`). Las migraciones destructivas requieren copia de seguridad previa y un despliegue en dos fases (expandir y contraer).
3. Activa el cifrado en reposo del proveedor, TLS (`SSL Mode=VerifyFull`) y PITR.
4. **Copias de seguridad**: diarias con PITR y retención de 35 días, copia cifrada en otra región. **Restauración**: restaurar en una instancia nueva, aplicar las migraciones pendientes, reaplicar los borrados de cuentas posteriores a la copia (auditoría `user.account_deleted`), validar con `/health/ready` y conmutar la cadena de conexión. Ensaya la restauración cada trimestre.

## Almacenamiento S3

- Dos buckets **privados** (bloqueo de acceso público activado): `reelus-quarantine` y `reelus-published`.
- Credencial de la app limitada a `Get/Put/DeleteObject` y `ListBucket` sobre esos dos buckets.
- Cifrado SSE activado. Versionado opcional; si se activa, añade caducidad de versiones no actuales (1 día) para respetar los borrados.
- Ciclo de vida: `reelus-quarantine` caduca a los 2 días y se abortan las subidas multiparte incompletas al día. Los huérfanos los elimina el `MaintenanceService` (cada hora).

## Varias instancias

- **Rate limiting**: el limitador nativo es local a cada instancia. Con N réplicas, el límite efectivo es N veces el configurado. Opciones: (a) dividir los límites entre N, (b) afinidad por IP en el balanceador, o (c) limitar también en el proxy o WAF (recomendado para login y registro).
- **Data Protection**: las claves ya se comparten vía BD (`DataProtectionKeys`).
- **Mantenimiento**: es idempotente. Puede ejecutarse en todas las réplicas o activarse solo en una (`Maintenance__Enabled=false` en el resto).

## TLS y cabeceras

- TLS 1.2+ en el proxy con certificado válido (ACME). La API añade HSTS (1 año) y redirige a HTTPS fuera de Development.
- La API solo confía en `X-Forwarded-For` y `X-Forwarded-Proto` de los proxies configurados.
- OpenAPI desactivado en Production (`OpenApi:Enabled=false`). Si se activa, exige autenticación.
- `/health/ready` solo responde a direcciones internas. Usa `/health/live` para el liveness.

## Logs

- Logs estructurados en stdout recogidos por la plataforma, con acceso restringido y retención de 30 días (auditoría en BD: 180 días).
- No activar `HttpLogging` con cabeceras ni cuerpos. No usar `EnableSensitiveDataLogging`.

## Publicación móvil

- Android: AAB firmado con keystore de producción guardado **fuera** del repositorio (secretos del CI o firma de Play App Signing). Release sin depuración.
- iOS: perfiles de distribución en el llavero del CI. ATS sin excepciones.
- La URL de la API de Release (`ApiOptions.CreateDefault`) debe ser HTTPS; lo comprueba `TransportSecurityTests`.
