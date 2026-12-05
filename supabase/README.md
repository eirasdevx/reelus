# Base de datos Supabase (carretes compartidos)

La app y la web usan **el mismo proyecto Supabase** con **el mismo esquema**. Estos archivos son una
copia exacta de `supabase/` del repo de la web (Carretazo), para poder montar el proyecto desde aquí.

> **Si la web ya tiene su proyecto Supabase funcionando, no ejecutes nada:** usa ese mismo proyecto
> (su URL y su clave pública en el `.env`) y, como mucho, lanza `comprobar_app.sql`.

## Orden de ejecución (SQL Editor → New query → pegar entero → Run)

| # | Archivo | ¿Ejecutar? |
|---|---|---|
| 1 | `schema.sql` | **Sí**, una vez. Tablas, RLS, funciones, bucket `album-media`, tiempo real. |
| 2 | `010_revelado_estricto.sql` | **Sí**, una vez, justo después. Nadie ve fotos ni sus metadatos antes del revelado. |
| 3 | `comprobar_app.sql` | Sí. Solo lee: confirma que todo lo que usa la app está en su sitio. |
| — | `011_notificaciones_push.sql` | Opcional. Solo los avisos push de la **web** (necesita la Edge Function `avisar-revelados` del repo de la web, pg_cron y pg_net). La app no la usa. |
| — | `comprobar_rendimiento.sql` | Opcional. Solo lee; comprobación de rendimiento de la web. |

**No vuelvas a ejecutar `schema.sql` después de la 010.** Su política `photos_select_member` es la
antigua y volvería a dejar ver, en un carrete sin revelar, de quién es cada foto y a qué hora se hizo.

No están (a propósito): `009_revelado_estricto.sql` (no se ejecuta, la sustituye la 010),
`historico/` (solo registro) y `functions/` (Edge Function de la web).

## Antes y después del SQL

1. **Authentication → Providers → Email**: activo, con *Confirm email*.
2. **Authentication → URL Configuration → Site URL**: la URL de la web (los enlaces de confirmación y
   recuperación que pide la app abren la web).
3. **Project Settings → API**: copia la URL y la clave **pública** (anon / `sb_publishable_…`) al
   `.env` de la raíz (`SUPABASE_URL`, `SUPABASE_ANON_KEY`) y recompila la app.

## Mantener la copia al día

La fuente de verdad sigue siendo el repo de la web: los cambios de esquema se hacen allí y se copian
aquí **sin editar**. Para comprobar que no se han separado (desde la raíz de este repo):

```bash
W=../../../Web/carretazo/supabase   # ajusta la ruta al repo de la web
for f in schema.sql 010_revelado_estricto.sql 011_notificaciones_push.sql comprobar_rendimiento.sql; do
  cmp -s "$W/$f" "supabase/$f" && echo "OK  $f" || echo "DIFERENTE  $f"
done
```
