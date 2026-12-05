/* ==================================================================== *
 *  REELUS — COMPROBACIÓN DE QUE EL PROYECTO SUPABASE SIRVE A LA APP
 *
 *  Solo lee: no crea ni cambia nada. Ejecútalo en el SQL Editor DESPUÉS de
 *  `schema.sql` y `010_revelado_estricto.sql`. Puede lanzarse cuantas veces
 *  haga falta.
 *
 *  Es UNA sola consulta a propósito: el SQL Editor de Supabase solo enseña el
 *  resultado de la última. Sale una fila por comprobación; todas deben tener
 *  ok = true. Si alguna sale false, la columna `detalle` dice qué falta.
 * ==================================================================== */

with
esquema as (
  select coalesce((public.app_schema_check() ->> 'schema_version')::int, 0) as version
),
bucket as (
  select (select public from storage.buckets where id = 'album-media') as publico
),
funciones as (
  select coalesce(string_agg(f, ', ' order by f), '') as faltan
  from unnest(array[
    'create_album', 'join_album', 'upload_photo', 'albums_overview', 'album_photos',
    'album_detail', 'reveal_album', 'delete_album', 'forget_album', 'purge_my_deleted_albums'
  ]) as f
  where not exists (
    select 1 from pg_proc p
    where p.pronamespace = 'public'::regnamespace and p.proname = f
  )
),
tablas as (
  select coalesce(string_agg(t, ', ' order by t), '') as sin_rls
  from unnest(array['profiles', 'albums', 'album_members', 'photos']) as t
  where not exists (
    select 1 from pg_class c
    where c.relnamespace = 'public'::regnamespace and c.relname = t and c.relrowsecurity
  )
)
select 1 as n, 'Versión del esquema = 4 (010 aplicada)' as comprobacion,
       (select version >= 4 from esquema) as ok,
       'versión ' || (select version from esquema)
         || case when (select version from esquema) = 3 then ' → falta ejecutar 010_revelado_estricto.sql' else '' end as detalle
union all
select 2, 'Bucket album-media existe y es privado',
       (select publico is false from bucket),
       case (select publico from bucket)
         when false then 'privado'
         when true  then 'ES PÚBLICO → vuelve a ejecutar la parte de Storage'
         else 'no existe → falta schema.sql' end
union all
select 3, 'Funciones que llama la app',
       (select faltan = '' from funciones),
       case when (select faltan from funciones) = '' then 'las 10 están'
            else 'faltan: ' || (select faltan from funciones) end
union all
select 4, 'RLS activada en profiles, albums, album_members, photos',
       (select sin_rls = '' from tablas),
       case when (select sin_rls from tablas) = '' then 'activada en las 4'
            else 'sin RLS o sin tabla: ' || (select sin_rls from tablas) end
order by n;
