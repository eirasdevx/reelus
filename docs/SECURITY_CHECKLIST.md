# Checklist de seguridad antes de cada publicación

Marca cada punto con evidencia (enlace al run de CI, captura o comando). Si un punto no se cumple, la publicación queda **bloqueada**, salvo una excepción registrada al final de este documento.

## Código y pruebas

- [ ] CI `ci` en verde: Core, API (SQLite y PostgreSQL) y Security (S1–S30).
- [ ] CodeQL sin alertas nuevas de severidad media o superior.
- [ ] Ningún endpoint nuevo sin prueba de autorización (dos usuarios A/B, miembro/owner).
- [ ] Ningún endpoint nuevo marcado `AllowAnonymous` sin justificación en `docs/API.md`.
- [ ] Ninguna entidad EF devuelta directamente; DTOs nuevos en `ReelUs.Contracts`.
- [ ] Ningún uso de `FromSqlRaw`/`ExecuteSqlRaw` con interpolación de entrada de usuario.
- [ ] Ningún log nuevo con datos sensibles (S25 en verde).

## Dependencias y cadena de suministro

- [ ] NuGet Audit sin avisos altos ni críticos (`dotnet list package --vulnerable --include-transitive`).
- [ ] Lock files actualizados y restauración `--locked-mode` en verde.
- [ ] PRs de Dependabot revisados.
- [ ] Trivy sin HIGH/CRITICAL corregibles en la imagen.
- [ ] SBOM generado y archivado con la versión.
- [ ] Gitleaks sin hallazgos.
- [ ] Acciones de GitHub fijadas por SHA.

## Configuración de producción

- [ ] `ASPNETCORE_ENVIRONMENT=Production` y la API arranca (StartupSafety pasa).
- [ ] Secretos en el gestor de secretos y rotados si hubo exposición.
- [ ] `AllowedHosts` restringido al dominio real.
- [ ] `ReverseProxy:KnownProxies/KnownNetworks` coincide con la infraestructura.
- [ ] `OpenApi:Enabled=false` (o protegido).
- [ ] Buckets S3 privados (comprobado con una petición anónima, que debe devolver 403).
- [ ] PostgreSQL y ClamAV sin exposición pública (escaneo externo de puertos).
- [ ] ClamAV con firmas de menos de 24 h.
- [ ] Copias de seguridad recientes y última restauración ensayada hace menos de 90 días.

## App móvil

- [ ] Build de Release firmado, sin depuración y con URL de API HTTPS.
- [ ] Manifiesto con solo los permisos `CAMERA`, `INTERNET` y `ACCESS_NETWORK_STATE`; `allowBackup=false`.
- [ ] `network_security_config` de Release sin cleartext (S30).
- [ ] Sin SDK de publicidad ni analítica; sin WebViews.
- [ ] Probado en dispositivo real: permisos denegados, sin cámara, rotación, interrupción y modo avión.

## Documentación

- [ ] `docs/THREAT_MODEL.md` revisado si cambió la superficie.
- [ ] `docs/IMPLEMENTATION_STATUS.md` refleja el estado real.
- [ ] Versiones de OWASP (API Top 10, ASVS, MASVS, MASTG) revisadas.

## Excepciones temporales registradas

| Fecha | Elemento | Justificación | Responsable | Caduca |
|---|---|---|---|---|
| — | — | — | — | — |
