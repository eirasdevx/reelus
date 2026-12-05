/* ==================================================================== *
 *  010 — EL REVELADO SE RESPETA TAMBIÉN EN LOS METADATOS
 *
 *  SUSTITUYE A `009_revelado_estricto.sql`, QUE NO HAY QUE EJECUTAR.
 *
 *  La 009 hacía lo correcto con las políticas, pero al reescribir
 *  `albums_overview` le quitó el desplazamiento: la dejaba en
 *  `albums_overview(p_limit int)` y publicaba la capacidad
 *  `albums_overview:v1`. El cliente de hoy la llama con dos parámetros y exige
 *  `albums_overview:v2` (`repository.ts`), así que aplicar la 009 tal cual
 *  dejaba la app con el aviso de "backend desactualizado" y la lista de
 *  carretes sin paginar. Aquí se conserva la firma de dos parámetros.
 *
 *  QUÉ ARREGLA (lo mismo que la 009, y sigue haciendo falta)
 *
 *  Hasta aquí el revelado se respetaba en los BYTES pero no en las FILAS.
 *  `photos_select_member` solo comprobaba pertenencia:
 *
 *      using (album_id in (select public.my_album_ids()))
 *
 *  Cualquier miembro de un carrete sin revelar podía pedirle a PostgREST la
 *  tabla `photos` y recibir, de las fotos AJENAS: cuántas hay, de quién es cada
 *  una, su `storage_path` y —lo que de verdad importa— el `created_at` y el
 *  `captured_at` exactos de cada disparo. Las imágenes seguían protegidas, pero
 *  la hora exacta de cada disparo es precisamente lo que permite deducir QUÉ se
 *  fotografió y CUÁNDO. Un carrete que promete que no se ve nada hasta el
 *  revelado no puede estar contando eso por la puerta de al lado.
 *
 *  DECISIONES DE PRODUCTO QUE APLICA (confirmadas)
 *    · Nadie ve ninguna foto hasta el revelado, tampoco las suyas.
 *    · La actividad previa se cuenta con NOMBRES y RECUENTOS, nunca con horas.
 *    · El cupo es POR PERSONA: `photo_limit` menos lo que ha disparado cada
 *      quien. Esta migración no lo cambia, pero hay que saberlo al leer los
 *      contadores que devuelven las dos funciones del bloque 3.
 *
 *  EFECTO QUE HAY QUE ASUMIR
 *
 *  Quien acaba de disparar sigue viendo su foto en la tira porque la conserva
 *  la cola local del dispositivo (`photo-queue.ts`), no porque el servidor se
 *  la devuelva. Cambiar de móvil antes del revelado deja a esa persona sin ver
 *  sus propios disparos hasta la fecha.
 *
 *  Y Realtime deja de avisar de los disparos ajenos antes del revelado: la
 *  suscripción a `photos` respeta la RLS. NO se arregla, es la consecuencia
 *  buscada. La actividad previa se refresca al entrar y tras cada disparo
 *  propio.
 *
 *  ORDEN DE APLICACIÓN — IMPORTANTE
 *
 *  El bloque 4 crea la función que el cliente necesita para borrar carretes sin
 *  revelar. Mientras `repository.ts` siga leyendo `photos.storage_path`
 *  directamente, esta migración deja el borrado a medias: en un carrete sin
 *  revelar no encontraría las rutas y los archivos se quedarían en el bucket
 *  sin ninguna fila que dijera cuáles eran. APLICAR SOLO cuando el cliente ya
 *  llame a `album_storage_paths()`.
 *
 *  ES IDEMPOTENTE, Y DA IGUAL SI LA 009 SE LLEGÓ A EJECUTAR. Todo va por
 *  `drop policy if exists` + `create policy` o `create or replace function`, y
 *  el bloque 0 se lleva por delante la firma que dejaba la 009.
 *
 *  PENDIENTE APARTE: `supabase/schema.sql` sigue describiendo el estado
 *  anterior. Hay que plegar esto dentro cuando se dé por bueno, o el día que
 *  alguien relance el esquema completo revertirá la migración entera.
 * ==================================================================== */


/* ==================================================================== *
 *  0. LA FIRMA QUE DEJÓ LA 009
 *
 *  Solo hace algo si la 009 llegó a ejecutarse. Si convivieran las dos
 *  —`albums_overview(int)` y `albums_overview(int,int)`—, una llamada como
 *  `albums_overview(20)` sería AMBIGUA: los dos parámetros de la segunda tienen
 *  valor por defecto, así que Postgres no sabría a cuál se refiere y respondería
 *  con un error en vez de con la lista de carretes.
 * ==================================================================== */

drop function if exists public.albums_overview(int);


/* ==================================================================== *
 *  1. LAS FILAS DE `photos` SIGUEN AL REVELADO
 *
 *  `my_visible_album_ids()` ya es exactamente la pregunta que hay que hacer:
 *  devuelve los carretes propios que están revelados, no eliminados y con la
 *  regla de "aportar para mirar" satisfecha. Es la misma función que gobierna
 *  la lectura del bucket, así que a partir de aquí las filas y los bytes dicen
 *  lo mismo — que es lo que hace que la promesa se sostenga.
 *
 *  NO se añade una rama para las fotos propias, y es deliberado: la decisión es
 *  que antes del revelado no se vea nada, tampoco lo propio.
 * ==================================================================== */

drop policy if exists photos_select_member on public.photos;
create policy photos_select_member on public.photos for select to authenticated
using (album_id in (select public.my_visible_album_ids()));


/* ==================================================================== *
 *  2. EL BUCKET, SIN LA RAMA DE LAS FOTOS PROPIAS
 *
 *  `media_select_allowed` queda idéntica salvo por la tercera rama, que
 *  desaparece. Quedan dos:
 *
 *    · la portada, que se ve siempre (es lo único que se enseña antes del
 *      revelado y es lo que pinta la lista de carretes);
 *    · todo lo demás, solo si el carrete está en `my_visible_album_ids()`.
 *
 *  El primer filtro por `my_live_album_ids()` se conserva tal cual: acota por
 *  pertenencia y descarta los carretes eliminados de una vez por consulta, en
 *  vez de llamar a una función por cada objeto que se firma.
 *
 *  La política de BORRADO no se toca. Su rama de `owner = auth.uid()` es la que
 *  permite retirar un archivo huérfano cuando el servidor rechaza un disparo
 *  después de haber subido los bytes, y eso tiene que seguir funcionando
 *  precisamente antes del revelado.
 * ==================================================================== */

drop policy if exists media_select_allowed on storage.objects;
create policy media_select_allowed on storage.objects for select to authenticated using (
  bucket_id='album-media'
  and ((storage.foldername(name))[2])::uuid in (select public.my_live_album_ids())
  and (
    (
      array_length(storage.foldername(name),1) = 2
      and name ~ ('^albums/' || (storage.foldername(name))[2] || '/cover[^/]*\.(jpg|jpeg|webp)$')
    )
    or ((storage.foldername(name))[2])::uuid in (select public.my_visible_album_ids())
  )
);


/* ==================================================================== *
 *  3. LOS CONTADORES SOBREVIVEN AL CIERRE
 *
 *  El problema: los recuentos son AGREGADOS —cuántas ha disparado cada quien—
 *  y eso hay que poder decirlo antes del revelado; es la funcionalidad de
 *  "actividad sin ver contenido". Pero salen de leer `photos`, que a partir del
 *  bloque 1 ya no se puede leer antes del revelado. Sin esto, "3/30 tuyos"
 *  pasaría a decir 0/30 y la cámara creería que quedan disparos ya gastados.
 *
 *  La salida es que las dos funciones de lectura pasen a `security definer`.
 *  Así siguen sumando sobre `photos` sin que les aplique la política, y lo
 *  único que devuelven de ahí son NÚMEROS: ni rutas, ni ids de foto, ni horas
 *  de disparo. Exactamente lo que la decisión de producto permite enseñar.
 *
 *  LO QUE HAY QUE VIGILAR AL HACER ESTO
 *
 *  `security definer` significa que la RLS de `albums` deja de proteger estas
 *  funciones: pasan a ser ellas quienes deciden. La pertenencia tiene que estar
 *  comprobada DENTRO, y por eso:
 *
 *    · `albums_overview` ya traía el `exists(... album_members me ...)` que su
 *      propio comentario describía como "redundante con la política, pero deja
 *      la intención escrita". Ya no es redundante: ahora es la única puerta.
 *    · `album_detail` NO tenía ninguna comprobación —se apoyaba entera en la
 *      política `albums_select_member`—, así que se le añade la misma. Sin ese
 *      `exists`, esta migración convertiría `album_detail(<cualquier uuid>)` en
 *      una filtración de la ficha de cualquier carrete del sistema.
 *
 *  `set search_path=public` es obligatorio aquí, no decorativo: sin él, quien
 *  llame a una función definer puede anteponer un esquema propio y hacer que
 *  `public.photos` apunte a una tabla suya.
 *
 *  Todo lo demás se conserva palabra por palabra respecto a `schema.sql`: la
 *  firma con desplazamiento, el `left join lateral` que saca los contadores y
 *  el total de UNA sola pasada por las fotos, el `case` del carrete eliminado y
 *  el orden por `created_at desc`.
 * ==================================================================== */

create or replace function public.albums_overview(p_limit int default 20, p_offset int default 0)
returns table(
  id uuid, code text, name text, description text,
  owner_id uuid, owner_name text,
  reveal_at timestamptz, photo_limit int, film text,
  allow_incomplete boolean, require_photo_to_view boolean,
  date_stamp text, camera text, cover_path text,
  created_at timestamptz, deleted_at timestamptz,
  members jsonb, photo_counts jsonb, photo_total int
)
language sql stable security definer set search_path=public as $$
  select
    a.id, a.code::text, a.name::text, a.description::text,
    a.owner_id, own.name::text,
    a.reveal_at, a.photo_limit, a.film::text,
    a.allow_incomplete, a.require_photo_to_view,
    a.date_stamp::text, a.camera::text, a.cover_path,
    a.created_at, a.deleted_at,
    coalesce((
      select jsonb_agg(jsonb_build_object('uid', m.user_id, 'name', p.name, 'at', m.joined_at)
                       order by m.joined_at)
      from public.album_members m
      join public.profiles p on p.id = m.user_id
      where m.album_id = a.id
    ), '[]'::jsonb),
    coalesce(c.counts, '{}'::jsonb),
    case when a.deleted_at is null then c.total else a.deleted_photos end
  from public.albums a
  join public.profiles own on own.id = a.owner_id
  left join lateral (
    select jsonb_object_agg(t.user_id::text, t.n) as counts,
           coalesce(sum(t.n), 0)::int as total
    from (
      select ph.user_id, count(*) as n
      from public.photos ph
      where ph.album_id = a.id
      group by ph.user_id
    ) t
  ) c on true
  /* LA ÚNICA PUERTA. Con `security definer` esto ya no es una anotación de
   * intenciones: es lo que impide que la función enseñe carretes ajenos. */
  where exists (
    select 1 from public.album_members me
    where me.album_id = a.id and me.user_id = (select auth.uid())
  )
  order by a.created_at desc
  offset greatest(0, coalesce(p_offset, 0))
  limit greatest(1, least(coalesce(p_limit, 20), 200));
$$;

create or replace function public.album_detail(p_album_id uuid)
returns table(
  id uuid, code text, name text, description text,
  owner_id uuid, owner_name text,
  reveal_at timestamptz, photo_limit int, film text,
  allow_incomplete boolean, require_photo_to_view boolean,
  date_stamp text, camera text, cover_path text,
  created_at timestamptz, deleted_at timestamptz,
  members jsonb, photo_counts jsonb, photo_total int
)
language sql stable security definer set search_path=public as $$
  select
    a.id, a.code::text, a.name::text, a.description::text,
    a.owner_id, own.name::text,
    a.reveal_at, a.photo_limit, a.film::text,
    a.allow_incomplete, a.require_photo_to_view,
    a.date_stamp::text, a.camera::text, a.cover_path,
    a.created_at, a.deleted_at,
    coalesce((
      select jsonb_agg(jsonb_build_object('uid', m.user_id, 'name', p.name, 'at', m.joined_at)
                       order by m.joined_at)
      from public.album_members m
      join public.profiles p on p.id = m.user_id
      where m.album_id = a.id
    ), '[]'::jsonb),
    coalesce(c.counts, '{}'::jsonb),
    case when a.deleted_at is null then c.total else a.deleted_photos end
  from public.albums a
  join public.profiles own on own.id = a.owner_id
  left join lateral (
    select jsonb_object_agg(t.user_id::text, t.n) as counts,
           coalesce(sum(t.n), 0)::int as total
    from (
      select ph.user_id, count(*) as n
      from public.photos ph
      where ph.album_id = a.id
      group by ph.user_id
    ) t
  ) c on true
  where a.id = p_album_id
    /* NUEVO Y OBLIGATORIO. Antes esta función era `security invoker` y la
     * política `albums_select_member` hacía este trabajo. Al pasar a definer,
     * sin este `exists` cualquiera podría pedir la ficha de cualquier carrete
     * con solo tener su uuid. */
    and exists (
      select 1 from public.album_members me
      where me.album_id = a.id and me.user_id = (select auth.uid())
    );
$$;

/* Los permisos no cambian, pero se repiten aquí porque el `drop` del bloque 0
 * se lleva los suyos si la 009 había llegado a crear la firma de un parámetro. */
grant execute on function public.albums_overview(int,int) to authenticated;
grant execute on function public.album_detail(uuid) to authenticated;


/* ==================================================================== *
 *  4. LAS RUTAS PARA PODER BORRAR UN CARRETE SIN REVELAR
 *
 *  `deleteAlbum` borra primero los ARCHIVOS y solo después llama a
 *  `delete_album()`, porque Storage no se puede vaciar desde SQL y porque una
 *  vez borradas las filas ya nadie sabe qué archivos había que retirar. Para
 *  recoger esas rutas leía `photos.storage_path` desde el cliente, cosa que a
 *  partir del bloque 1 no puede hacer antes del revelado.
 *
 *  Esta función devuelve esas rutas, y SOLO eso, y solo a quien creó el
 *  carrete —que es exactamente quien puede eliminarlo, según `delete_album()`—.
 *  No sirve para ver nada: una ruta sin firma no abre ningún archivo, y firmarla
 *  sigue pasando por `media_select_allowed`.
 *
 *  Se pagina igual que antes para no traerse de golpe las rutas de un carrete
 *  de miles de fotos.
 *
 *  Devuelve solo la ruta de la foto grande; la de la miniatura la deriva el
 *  cliente añadiendo `-thumb` antes de la extensión, como ya hacía.
 * ==================================================================== */

create or replace function public.album_storage_paths(
  p_album_id uuid, p_offset int default 0, p_limit int default 500)
returns setof text
language sql stable security definer set search_path=public as $$
  select p.storage_path
  from public.photos p
  where p.album_id = p_album_id
    and public.is_album_owner(p_album_id)
  order by p.created_at, p.id
  offset greatest(0, coalesce(p_offset, 0))
  limit greatest(1, least(coalesce(p_limit, 500), 1000));
$$;

grant execute on function public.album_storage_paths(uuid,int,int) to authenticated;


/* ==================================================================== *
 *  5. LA VERSIÓN DEL ESQUEMA
 *
 *  El cliente comprueba `schema_version` y la lista de capacidades al arrancar
 *  (`checkBackendCompatibility`) y avisa si el backend se ha quedado atrás.
 *
 *  Sube a 4 —no a 3— para que la comprobación distinga esta migración de la
 *  009, que también publicaba 3. Subirla no rompe al cliente actual: compara
 *  con `<`, así que un backend más nuevo le vale, y las cinco capacidades que
 *  exige hoy siguen todas en la lista. Es la versión del cliente que use
 *  `album_storage_paths` la que subirá su REQUIRED_SCHEMA_VERSION a 4.
 * ==================================================================== */

create or replace function public.app_schema_check()
returns jsonb language sql stable set search_path=public as $$
  select jsonb_build_object(
    'ok', true,
    'schema_version', 4,
    'capabilities', jsonb_build_array(
      'albums_overview:v2',
      'album_detail:v1',
      'album_photos:v1',
      'join_album:jsonb',
      'upload_photo:capture_id:v1',
      'album_storage_paths:v1',
      'photos_hidden_until_reveal:v1'
    )
  );
$$;


/* ==================================================================== *
 *  CÓMO COMPROBAR QUE ESTO HACE LO QUE DICE
 *
 *  Con un usuario AUTENTICADO DE VERDAD, nunca con la service key: la service
 *  key ignora la RLS y da falsos positivos en las cinco comprobaciones.
 *
 *  Desde el SQL Editor se puede simular la sesión de una cuenta concreta:
 *
 *      set local role authenticated;
 *      set local request.jwt.claims = '{"sub":"<uuid-del-usuario>","role":"authenticated"}';
 *
 *  1. En un carrete SIN revelar del que ese usuario es miembro:
 *         select count(*) from public.photos where album_id = '<uuid>';
 *     Debe dar 0, también si esa persona ha disparado.
 *
 *  2. Los contadores tienen que seguir saliendo:
 *         select photo_counts, photo_total from public.album_detail('<uuid>');
 *     Debe traer los recuentos reales por persona y el total.
 *
 *  3. La ficha de un carrete AJENO tiene que venir vacía:
 *         select count(*) from public.album_detail('<uuid-de-otro-carrete>');
 *     Debe dar 0. Si diera 1, falta el `exists` del bloque 3.
 *
 *  4. La lista sigue paginando —esto es lo que la 009 rompía—:
 *         select count(*) from public.albums_overview(20, 0);
 *     Debe responder sin error de función ambigua ni de función inexistente.
 *
 *  5. Ya revelado, la lectura vuelve:
 *         select count(*) from public.photos where album_id = '<uuid-revelado>';
 *     Debe dar el número real de fotos.
 * ==================================================================== */
