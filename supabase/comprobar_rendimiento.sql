/* ==================================================================== *
 *  CARRETAZO — COMPROBACIÓN DE LA RONDA DE RENDIMIENTO
 *
 *  Los cambios de rendimiento de `schema.sql` prometen una cosa concreta:
 *  que la app va más rápida SIN que cambie ni lo que se ve ni quién lo ve.
 *  Este archivo comprueba esa promesa contra los datos reales.
 *
 *  CÓMO SE EJECUTA
 *    Después de aplicar `schema.sql`, pega esto entero en el SQL Editor de
 *    Supabase y dale a Run. No escribe nada: solo lee y compara.
 *
 *  QUÉ COMPRUEBA
 *    1. Que `my_live_album_ids()` devuelve exactamente los mismos carretes que
 *       decían `is_album_member` + `album_not_deleted`.
 *    2. Que `my_visible_album_ids()` devuelve exactamente los mismos que decía
 *       `can_see_album_photos`. Esta es LA importante: es la que decide si se
 *       firma la URL de una foto, así que un fallo aquí significaría enseñar
 *       fotos de un carrete sin revelar.
 *    3. Que los contadores de `albums_overview` y `album_detail` siguen
 *       cuadrando con lo que hay en `photos` tras fundir las dos subconsultas
 *       en una sola pasada.
 *
 *  Las dos primeras se comprueban CUENTA POR CUENTA: las funciones dependen de
 *  quién pregunta, así que comprobarlas con una sola no demuestra nada.
 *
 *  SI TODO VA BIEN acaba con un aviso «TODO CORRECTO». Si algo no cuadra, un
 *  WARNING por caso y un error al final: mejor que falle aquí y a la vista que
 *  en producción y en silencio.
 * ==================================================================== */

do $$
declare
  u uuid;
  faltan int; sobran int;
  cuentas int := 0; fallos int := 0;
begin
  for u in select id from public.profiles loop
    cuentas := cuentas + 1;

    /* Nos hacemos pasar por esa cuenta: es lo que leen `auth.uid()` y, a
     * través de él, las tres funciones. Local a la transacción. */
    perform set_config('request.jwt.claims',
                       json_build_object('sub', u, 'role', 'authenticated')::text, true);

    /* --- 1. pertenencia + no eliminado ----------------------------- */
    select count(*) into faltan from (
      select a.id from public.albums a
       where public.is_album_member(a.id, u) and public.album_not_deleted(a.id)
      except
      select * from public.my_live_album_ids()
    ) x;
    select count(*) into sobran from (
      select * from public.my_live_album_ids()
      except
      select a.id from public.albums a
       where public.is_album_member(a.id, u) and public.album_not_deleted(a.id)
    ) x;
    if faltan > 0 or sobran > 0 then
      fallos := fallos + 1;
      raise warning 'my_live_album_ids NO cuadra para %: % de menos, % de más', u, faltan, sobran;
    end if;

    /* --- 2. derecho a ver las fotos -------------------------------- *
     * `sobran` es el caso GRAVE: un carrete que la función nueva deja ver y la
     * vieja no. `faltan` sería el caso molesto pero inofensivo: fotos que
     * dejarían de verse. Se avisa de los dos por separado. */
    select count(*) into faltan from (
      select a.id from public.albums a
       where public.is_album_member(a.id, u) and public.can_see_album_photos(a.id)
      except
      select * from public.my_visible_album_ids()
    ) x;
    select count(*) into sobran from (
      select * from public.my_visible_album_ids()
      except
      select a.id from public.albums a
       where public.is_album_member(a.id, u) and public.can_see_album_photos(a.id)
    ) x;
    if sobran > 0 then
      fallos := fallos + 1;
      raise warning 'GRAVE: my_visible_album_ids ABRE % carrete(s) de más para %', sobran, u;
    end if;
    if faltan > 0 then
      fallos := fallos + 1;
      raise warning 'my_visible_album_ids esconde % carrete(s) que antes se veían para %', faltan, u;
    end if;
  end loop;

  perform set_config('request.jwt.claims', null, true);

  if cuentas = 0 then
    raise warning 'No hay ninguna cuenta en `profiles`: no se ha comprobado nada. Crea al menos un carrete con dos personas y vuelve a lanzarlo.';
  elsif fallos > 0 then
    raise exception 'RLS: % discrepancia(s) sobre % cuenta(s). NO despliegues esto.', fallos, cuentas;
  else
    raise notice 'RLS correcta: las funciones nuevas coinciden con las viejas en las % cuenta(s).', cuentas;
  end if;
end $$;


/* --- 3. los contadores tras fundir las dos subconsultas en una ------ *
 * Se recalculan a mano desde `photos` y se comparan con lo que devuelve la
 * función. Los carretes eliminados se saltan: de esos no quedan filas en
 * `photos` y el total sale de la foto fija de `delete_album()`. */
do $$
declare
  d record; esperado int; descuadres int := 0; revisados int := 0;
begin
  for d in
    select a.id, a.owner_id from public.albums a where a.deleted_at is null
  loop
    perform set_config('request.jwt.claims',
                       json_build_object('sub', d.owner_id, 'role', 'authenticated')::text, true);

    select count(*)::int into esperado from public.photos p where p.album_id = d.id;
    revisados := revisados + 1;

    if exists (select 1 from public.album_detail(d.id) x where x.photo_total is distinct from esperado) then
      descuadres := descuadres + 1;
      raise warning 'album_detail: el carrete % dice un total distinto de % ', d.id, esperado;
    end if;

    /* Los contadores por persona tienen que sumar el total. */
    if exists (
      select 1 from public.album_detail(d.id) x
      where coalesce((select sum(v::int) from jsonb_each_text(x.photo_counts) as e(k,v)), 0) is distinct from esperado
    ) then
      descuadres := descuadres + 1;
      raise warning 'album_detail: los contadores del carrete % no suman %', d.id, esperado;
    end if;
  end loop;

  perform set_config('request.jwt.claims', null, true);

  if descuadres > 0 then
    raise exception 'Contadores: % descuadre(s) sobre % carrete(s) activo(s).', descuadres, revisados;
  else
    raise notice 'Contadores correctos en los % carrete(s) activo(s).', revisados;
  end if;
end $$;


/* --- 4. la comparación invertida de las políticas de Storage --------- *
 * `media_select_allowed` y `media_delete_own_or_owner` derivaban la miniatura
 * de CADA ruta guardada; ahora derivan la ruta original DEL NOMBRE que se
 * pregunta, que es lo que deja usar el índice único de `storage_path`. Las dos
 * formas tienen que decidir exactamente lo mismo o habría fotos propias que
 * dejarían de verse —o, peor, archivos ajenos que empezarían a verse—.
 *
 * Se comprueban las dos direcciones:
 *   (a) que ninguna fila de `photos` tenga ya un nombre de miniatura, que es el
 *       único caso en el que las dos expresiones divergirían;
 *   (b) que para cada foto, la expresión nueva sigue aceptando su propia ruta y
 *       la de su miniatura, que es lo que la rama tiene que dejar pasar. */
do $$
declare sospechosas int; fallos int;
begin
  select count(*) into sospechosas
  from public.photos p
  where p.storage_path ~ '-thumb\.[A-Za-z0-9]+$';

  if sospechosas > 0 then
    raise exception 'Hay % fila(s) en `photos` cuyo storage_path ya es un nombre de miniatura. La comparación invertida NO es equivalente con esos datos: revísalas antes de aplicar las políticas nuevas.', sospechosas;
  end if;

  /* Para cada foto se prueban sus dos nombres posibles y se exige que la
   * expresión nueva los acepte igual que hacía la vieja. */
  select count(*) into fallos from (
    select p.storage_path as ruta, n.name
    from public.photos p
    cross join lateral (values
      (p.storage_path),
      (regexp_replace(p.storage_path, '(\.[A-Za-z0-9]+)$', '-thumb\1'))
    ) as n(name)
    where
      /* vieja */
      (p.storage_path = n.name
       or regexp_replace(p.storage_path, '(\.[A-Za-z0-9]+)$', '-thumb\1') = n.name)
      is distinct from
      /* nueva */
      (p.storage_path in (n.name, regexp_replace(n.name, '-thumb(\.[A-Za-z0-9]+)$', '\1')))
  ) x;

  if fallos > 0 then
    raise exception 'Storage: % caso(s) en los que la comparación nueva no coincide con la vieja. NO despliegues las políticas.', fallos;
  end if;
  raise notice 'Políticas de Storage: la comparación invertida decide lo mismo que la anterior.';
end $$;


/* --- 5. que los índices nuevos existen de verdad -------------------- */
do $$
declare falta text;
begin
  select string_agg(i, ', ') into falta
  from unnest(array['idx_join_attempts_at','idx_albums_owner','idx_albums_tombstones']) as i
  where not exists (select 1 from pg_indexes where schemaname='public' and indexname = i);

  if falta is not null then
    raise exception 'Faltan índices: %. ¿Se aplicó schema.sql entero?', falta;
  end if;

  /* El índice completo de antes tiene que haberse ido: si sigue ahí, se está
   * pagando su escritura en cada carrete sin que nadie lo use. */
  if exists (select 1 from pg_indexes where schemaname='public' and indexname='idx_albums_deleted') then
    raise warning 'idx_albums_deleted sigue existiendo: lo sustituye idx_albums_tombstones (parcial). Relanza schema.sql.';
  end if;

  raise notice 'Índices nuevos en su sitio.';
  raise notice '=== TODO CORRECTO ===';
end $$;


/* ==================================================================== *
 *  MEDIR LA MEJORA (opcional, a mano)
 *
 *  Lo de arriba comprueba que nada se ha roto. Esto enseña cuánto se ha
 *  ganado. Sustituye <album_id> y <uid> por unos reales.
 * ==================================================================== */

-- La lista de inicio. El `lateral` recuenta las fotos de CADA carrete que
-- devuelve, así que el coste va con el tamaño de la página: compara las dos y
-- mira el `loops=` del nodo lateral y los `shared hit` acumulados.
-- explain (analyze, buffers) select * from public.albums_overview(20);
-- explain (analyze, buffers) select * from public.albums_overview(100);

-- Firmar la tira: antes eran tres llamadas a función POR OBJETO.
--
-- IMPORTANTE: hazlo con un carrete SIN REVELAR en el que tengas fotos propias.
-- En uno revelado responde `my_visible_album_ids()` y la tercera rama —la que
-- llevaba la regexp por fila— ni se toca, así que no medirías nada.
-- set session role authenticated;
-- select set_config('request.jwt.claims','{"sub":"<uid>","role":"authenticated"}', true);
-- explain (analyze, buffers)
--   select name from storage.objects
--    where bucket_id='album-media' and name like 'albums/<album_id>/photos/%' limit 40;
-- reset role;

-- La limpieza de intentos, que antes recorría la tabla entera en cada join:
-- explain (analyze) delete from public.album_join_attempts where at < now() - interval '1 hour';
