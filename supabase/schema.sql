/* ==================================================================== *
 *  CARRETAZO — ESQUEMA COMPLETO
 *
 *  Un solo archivo con el estado final de la base. Sustituye a las ocho
 *  migraciones incrementales, que quedan en `supabase/historico/` solo como
 *  registro de cómo se llegó hasta aquí: no hay que ejecutarlas.
 *
 *  CÓMO SE EJECUTA
 *    Pégalo entero en el SQL Editor de Supabase y dale a Run. Una vez.
 *
 *  ES IDEMPOTENTE Y NO BORRA DATOS
 *    Se puede volver a lanzar tantas veces como haga falta: las tablas se
 *    crean solo si faltan, las columnas se añaden solo si faltan, y las
 *    políticas y funciones se reemplazan. Los carretes y las fotos que ya
 *    existan siguen donde están.
 *
 *    Lo único que borra son las tablas de las notificaciones push, que ya no
 *    forman parte de la app (ver el bloque 1).
 *
 *    Si lo que quieres es empezar de cero de verdad —sin carretes, sin fotos,
 *    sin cuentas—, tienes el borrado completo comentado al final del archivo.
 *
 *  QUÉ NO HACE ESTE ARCHIVO
 *    · No crea las cuentas: eso es Authentication → Providers → Email, con la
 *      confirmación por correo activada.
 *    · No vacía el bucket. Borrar filas de `photos` no retira los archivos:
 *      Storage se limpia desde la app o desde el panel.
 *
 *  ORDEN DE LOS BLOQUES (importa: cada uno usa lo del anterior)
 *    1. Limpieza de lo que ya no existe
 *    2. Tablas e índices
 *    3. Funciones de consulta (las que preguntan las políticas)
 *    4. Permisos de tabla
 *    5. RLS y políticas
 *    6. Funciones de negocio
 *    7. Almacenamiento
 *    8. Tiempo real
 * ==================================================================== */

create extension if not exists pgcrypto;


/* ==================================================================== *
 *  1. LIMPIEZA DE LO QUE YA NO EXISTE
 *
 *  Las notificaciones push se retiraron: la app no emite avisos de ningún
 *  tipo. Si el proyecto viene de una versión anterior, esto se lleva sus dos
 *  tablas y sus tres funciones de servicio.
 *
 *  OJO: si además llegaste a programar el barrido del revelado con pg_cron,
 *  quítalo antes o seguirá llamando a una función que ya no está:
 *      select cron.unschedule('avisar-revelados');
 * ==================================================================== */

drop function if exists public.push_targets(uuid, uuid);
drop function if exists public.claim_notification(uuid, text, interval);
drop function if exists public.albums_pending_reveal_notice();
/* Las tablas antiguas de notificaciones se dejan intactas si existen. Ya no se
 * usan ni se conceden permisos desde este esquema, pero conservarlas evita
 * destruir datos históricos al relanzar una migración de mantenimiento. */

/* `create_album` fue ganando parámetros por el camino. Las firmas viejas hay
 * que soltarlas: si se quedasen, la llamada desde la app sería ambigua y
 * Postgres no sabría a cuál de ellas se refiere. */
drop function if exists public.create_album(text,text,timestamptz,int,text,boolean);
drop function if exists public.create_album(text,text,timestamptz,int,text,boolean,boolean,text);

/* Estas dos se recrean más abajo. Se sueltan antes porque devuelven una tabla
 * y `create or replace` no puede cambiar la forma de lo que devuelve. */
drop function if exists public.albums_overview(int);
drop function if exists public.create_album(text,text,timestamptz,int,text,boolean,boolean,text,text);

/* `albums_overview` pasa a recibir también el desplazamiento. La firma vieja de
 * un solo parámetro TIENE que irse —la suelta la línea de arriba—: como la
 * nueva lleva los dos con valor por defecto, si las dos convivieran una llamada
 * `albums_overview(20)` sería ambigua y Postgres no sabría a cuál se refiere.
 * Por eso además el cliente comprueba `albums_overview:v2` antes de usarla. */

/* `upload_photo` cambia de parámetros: ahora recibe el identificador de captura
 * del cliente y la hora del disparo. La firma vieja se suelta o la llamada
 * quedaría ambigua. `join_album` pasa a devolver un objeto en vez de un uuid, y
 * eso `create or replace` tampoco lo puede cambiar. */
drop function if exists public.upload_photo(uuid,uuid,text,text);
drop function if exists public.join_album(text);


/* ==================================================================== *
 *  2. TABLAS E ÍNDICES
 * ==================================================================== */

/* El nombre con el que apareces en los carretes. Cuelga de auth.users: si se
 * borra la cuenta, se borra el perfil, y con él todo lo demás por cascada. */
create table if not exists public.profiles (
  id uuid primary key references auth.users(id) on delete cascade,
  name varchar(24) not null check (char_length(trim(name)) between 1 and 24),
  created_at timestamptz not null default now()
);

/* Un carrete.
 *
 * `code` es lo que se pasa a la gente para que entre. El alfabeto no tiene I,
 * O, 0 ni 1: dictado en voz alta o copiado a mano, esos cuatro se confunden.
 *
 * `deleted_at` marca los carretes eliminados. La fila sobrevive un tiempo para
 * poder enseñar el aviso de "carrete eliminado" a quien estaba dentro, en vez
 * de que el álbum desaparezca de su lista sin explicación. `deleted_photos`
 * guarda cuántas fotos tenía en ese momento, porque sus filas ya no están y el
 * aviso necesita poder decir cuántos disparos se han perdido.
 *
 * `owner_id` es `on delete restrict` a propósito: borrar la cuenta de quien
 * creó un carrete dejaría a los demás con un álbum sin dueño. */
create table if not exists public.albums (
  id uuid primary key default gen_random_uuid(),
  code varchar(6) not null unique check (code ~ '^[A-HJ-NP-Z2-9]{6}$'),
  name varchar(40) not null,
  description varchar(280) not null default '',
  owner_id uuid not null references public.profiles(id) on delete restrict,
  reveal_at timestamptz not null,
  photo_limit integer not null default 30 check (photo_limit between 1 and 100),
  film varchar(20) not null default 'libre',
  allow_incomplete boolean not null default true,
  require_photo_to_view boolean not null default false,
  date_stamp varchar(20) not null default 'clasico',
  camera varchar(10) not null default 'trasera',
  cover_path text,
  created_at timestamptz not null default now(),
  deleted_at timestamptz,
  deleted_photos int not null default 0
);

/* Las columnas que llegaron después de la primera versión. En una base nueva
 * el `create table` de arriba ya las trae y esto no hace nada; en una que
 * viene de antes, es lo que la pone al día. */
alter table public.albums add column if not exists require_photo_to_view boolean not null default false;
alter table public.albums add column if not exists date_stamp varchar(20) not null default 'clasico';
alter table public.albums add column if not exists camera varchar(10) not null default 'trasera';
alter table public.albums add column if not exists deleted_at timestamptz;
alter table public.albums add column if not exists deleted_photos int not null default 0;

/* Los checks van por drop + add: así valen tanto para una tabla recién creada
 * como para una que ya tenía una versión anterior de la regla. */
alter table public.albums drop constraint if exists albums_date_stamp_check;
alter table public.albums add constraint albums_date_stamp_check
  check (date_stamp in ('clasico','dia_mes','barras','punto','hora','ninguno'));

alter table public.albums drop constraint if exists albums_camera_check;
alter table public.albums add constraint albums_camera_check
  check (camera in ('trasera','frontal','libre'));

/* Quién está en cada carrete. */
create table if not exists public.album_members (
  album_id uuid not null references public.albums(id) on delete cascade,
  user_id uuid not null references public.profiles(id) on delete cascade,
  role text not null default 'member' check (role in ('owner','member')),
  joined_at timestamptz not null default now(),
  primary key (album_id,user_id)
);

/* Una foto.
 *
 * `id` lo pone el cliente (es el uuid del nombre del archivo) y `storage_path`
 * es único: la misma ruta no puede tener dos filas.
 *
 * `client_capture_id` es EL SEGURO CONTRA DUPLICADOS. El cliente lo genera
 * antes del primer intento de subida y lo conserva en todos los reintentos, así
 * que este escenario deja de crear dos fotografías:
 *
 *     el cliente sube  →  Postgres guarda  →  se pierde la respuesta
 *     →  el cliente cree que falló  →  reintenta  →  conflicto, no fila nueva
 *
 * `captured_at` es cuando se DISPARÓ (lo dice el dispositivo, así que se acota
 * al insertar) frente a `created_at`, que es cuando lo aceptó el servidor. Con
 * una foto que estuvo horas en la cola sin cobertura, las dos fechas no tienen
 * nada que ver: la primera es la que se graba en la esquina de la imagen, la
 * segunda es la que ordena y numera la tira. */
create table if not exists public.photos (
  id uuid primary key,
  album_id uuid not null references public.albums(id) on delete cascade,
  user_id uuid not null references public.profiles(id) on delete cascade,
  storage_path text not null unique,
  film varchar(20) not null,
  client_capture_id uuid,
  captured_at timestamptz,
  created_at timestamptz not null default now()
);

/* En una base que viene de antes: las columnas se añaden y se rellenan con lo
 * que ya se sabía. El id de la foto ERA el uuid que generaba el cliente, así
 * que las fotos antiguas ya tienen su identificador de captura, es su propio
 * id. La hora del disparo de entonces es la de llegada: no había otra. */
alter table public.photos add column if not exists client_capture_id uuid;
alter table public.photos add column if not exists captured_at timestamptz;
update public.photos set client_capture_id = id where client_capture_id is null;
update public.photos set captured_at = created_at where captured_at is null;
alter table public.photos alter column client_capture_id set not null;
alter table public.photos alter column captured_at set not null;
alter table public.photos alter column captured_at set default now();

/* La restricción que hace imposible el duplicado. Va por drop + add para que
 * valga igual en una base nueva que en una que ya la tuviera. */
alter table public.photos drop constraint if exists photos_capture_unique;
alter table public.photos add constraint photos_capture_unique unique (album_id, client_capture_id);

/* `idx_photos_album_user` es el que sostiene los contadores por persona, que
 * es la consulta que más se repite: cuántas ha subido cada uno. */
create index if not exists idx_album_members_user on public.album_members(user_id);
create index if not exists idx_photos_album on public.photos(album_id,created_at);
create index if not exists idx_photos_album_user on public.photos(album_id,user_id);

/* Solo las lápidas, y por eso cambia de nombre: el `idx_albums_deleted` de
 * antes indexaba TODAS las filas, y como la inmensa mayoría tiene `deleted_at`
 * a null, para la consulta que pregunta por null el planificador recorre la
 * tabla igualmente —esas entradas solo costaban escritura—. Quien lo usa de
 * verdad es `purge_my_deleted_albums()`, que busca justo lo contrario.
 *
 * El nombre nuevo es lo que mantiene el archivo idempotente: con el mismo, el
 * `if not exists` se encontraría el índice viejo y no lo sustituiría nunca. En
 * la segunda ejecución el `drop` ya no encuentra nada y el `create` tampoco
 * hace falta. */
drop index if exists public.idx_albums_deleted;
create index if not exists idx_albums_tombstones on public.albums(deleted_at) where deleted_at is not null;

/* `owner_id` es una clave ajena `on delete restrict`: sin índice, Postgres tiene
 * que recorrer `albums` entera cada vez que se borra una cuenta para comprobar
 * que no queda ningún carrete suyo. `albums` se escribe poco, así que el índice
 * sale gratis.
 *
 * NO se indexa `photos.user_id` a propósito, aunque también sea clave ajena. Ahí
 * el único beneficiado sería ese mismo borrado de cuenta —cosa rarísima— y el
 * precio lo pagaría el INSERT de cada fotografía, que es la escritura más
 * frecuente de la app. `idx_photos_album_user` ya cubre todas las consultas
 * reales, que siempre filtran por carrete. */
create index if not exists idx_albums_owner on public.albums(owner_id);

/* Intentos de entrar con un código. Existe solo para frenar la fuerza bruta
 * (ver `join_album`): nadie tiene permisos sobre ella, se escribe desde una
 * función `security definer` y se limpia sola. */
/* Sin clave ajena a `profiles` a propósito: esta tabla tiene que poder anotar
 * el intento de una cuenta que todavía no ha elegido nombre, y una fila suelta
 * de más no le hace daño a nadie —se borra sola al cabo de una hora—. */
create table if not exists public.album_join_attempts (
  user_id uuid not null,
  at timestamptz not null default now(),
  ok boolean not null
);
create index if not exists idx_join_attempts_user on public.album_join_attempts(user_id, at desc);
/* El de arriba sirve para CONTAR los fallos de una cuenta, que siempre filtra
 * por `user_id`. La limpieza por antigüedad no menciona `user_id`, así que no
 * puede usarlo: sin este segundo índice, cada intento de entrar recorría la
 * tabla entera. */
create index if not exists idx_join_attempts_at on public.album_join_attempts(at);


/* ==================================================================== *
 *  3. FUNCIONES DE CONSULTA
 *
 *  Las preguntas que hacen las políticas. Todas son `security definer`
 *  porque tienen que poder leer filas que quien pregunta no ve por RLS: una
 *  política de almacenamiento necesita saber si un carrete está revelado
 *  aunque el carrete no sea suyo.
 *
 *  El `set search_path=public` no es decorativo: sin él, quien llame a la
 *  función podría colocar un esquema propio delante y hacer que estos nombres
 *  apunten a sus tablas en vez de a las nuestras.
 *
 *  Van antes de las políticas porque las políticas las nombran, y antes de
 *  `can_see_album_photos` porque esa las usa a las dos.
 * ==================================================================== */

/* ¿A qué carretes pertenezco?
 *
 * Esta es la función que sostiene el rendimiento de la RLS. Una política
 * escrita como `is_album_member(album_id)` obliga a Postgres a LLAMAR a una
 * función por CADA fila comprobada: leer una página de cuarenta fotos eran
 * cuarenta consultas a `album_members`. Escrita como
 * `album_id in (select public.my_album_ids())`, Postgres evalúa la lista una
 * sola vez por consulta —la función es `stable` y no depende de la fila— y
 * después solo mira si el id está dentro.
 *
 * Es `security definer` a propósito: si leyera `album_members` con los permisos
 * de quien pregunta, se aplicaría la RLS de esa tabla, que es justamente la que
 * se está intentando resolver.
 *
 * `(select auth.uid())` y no `auth.uid()` a secas: entre paréntesis Postgres lo
 * trata como una constante de la consulta y lo calcula una vez. */
create or replace function public.my_album_ids()
returns setof uuid language sql stable security definer set search_path=public as $$
  select album_id from public.album_members where user_id = (select auth.uid());
$$;

/* Lo mismo, pero sin los carretes eliminados.
 *
 * Existe por las políticas de ALMACENAMIENTO. Allí el mismo truco de arriba no
 * se podía aplicar: `is_album_member(((storage.foldername(name))[2])::uuid)`
 * recibe un argumento que sale de LA PROPIA FILA, así que Postgres no puede
 * sacarlo de la consulta y calcularlo una vez —lo llama una vez por objeto—.
 * Firmar la tira de cuarenta miniaturas de un carrete evaluaba cuarenta veces
 * `is_album_member` y otras cuarenta `album_not_deleted`, para responder una
 * pregunta cuya respuesta es la misma en las cuarenta: todas las rutas son del
 * mismo álbum.
 *
 * Con la pertenencia y el borrado ya resueltos en un conjunto, la comprobación
 * por fila vuelve a ser mirar si un uuid está dentro.
 *
 * EQUIVALENCIA: devuelve exactamente los álbumes para los que
 * `is_album_member(x) and album_not_deleted(x)` decía que sí. */
create or replace function public.my_live_album_ids()
returns setof uuid language sql stable security definer set search_path=public as $$
  select m.album_id
  from public.album_members m
  join public.albums a on a.id = m.album_id
  where m.user_id = (select auth.uid())
    and a.deleted_at is null;
$$;

create or replace function public.is_album_member(p_album_id uuid, p_user_id uuid default auth.uid())
returns boolean language sql stable security definer set search_path=public as $$
  select exists(select 1 from public.album_members where album_id=p_album_id and user_id=p_user_id);
$$;

/* ¿Compartimos algún carrete? Es la condición que deja ver el nombre de otra
 * persona sin que la lista de usuarios de la app se pueda recorrer desde
 * fuera. */
create or replace function public.shares_album_with(p_user_id uuid)
returns boolean language sql stable security definer set search_path=public as $$
  select exists(
    select 1 from public.album_members theirs
    where theirs.user_id = p_user_id
      and theirs.album_id in (
        select mine.album_id from public.album_members mine where mine.user_id = (select auth.uid())
      )
  );
$$;

create or replace function public.is_album_owner(p_album_id uuid, p_user_id uuid default auth.uid())
returns boolean language sql stable security definer set search_path=public as $$
  select exists(select 1 from public.albums where id=p_album_id and owner_id=p_user_id);
$$;

create or replace function public.album_not_deleted(p_album_id uuid)
returns boolean language sql stable security definer set search_path=public as $$
  select exists(select 1 from public.albums where id=p_album_id and deleted_at is null);
$$;

/* ¿Está revelado?
 *
 * Dos condiciones: que haya llegado la fecha, y que —si el carrete pide
 * esperar a todo el mundo— no quede nadie sin haber disparado. Ese segundo
 * `not exists` es el que mantiene el álbum cerrado por una sola persona. */
create or replace function public.album_is_revealed(p_album_id uuid)
returns boolean language sql stable security definer set search_path=public as $$
  select coalesce((
    select now() >= a.reveal_at and (
      a.allow_incomplete or not exists (
        select 1 from public.album_members am
        where am.album_id=a.id
        and not exists(select 1 from public.photos p where p.album_id=a.id and p.user_id=am.user_id)
      )
    ) from public.albums a where a.id=p_album_id
  ),false);
$$;

/* ¿Tengo derecho a ver las fotos de los demás?
 *
 * Revelado + no eliminado + la regla de "aportar para mirar". Esta es la
 * puerta de verdad: si dijera sí, el almacenamiento firma la URL; si dice no,
 * no la firma, y da igual lo que enseñe o esconda la interfaz. */
create or replace function public.can_see_album_photos(p_album_id uuid)
returns boolean language sql stable security definer set search_path=public as $$
  select public.album_not_deleted(p_album_id) and public.album_is_revealed(p_album_id) and (
    not coalesce((select require_photo_to_view from public.albums where id=p_album_id), false)
    or exists (
      select 1 from public.photos p
      where p.album_id = p_album_id and p.user_id = (select auth.uid())
    )
  );
$$;

/* Los carretes MÍOS cuyas fotos puedo ver, resuelto de una vez.
 *
 * Es `can_see_album_photos` acotada a mis álbumes y escrita como CONJUNTO en
 * lugar de como pregunta suelta, por la misma razón que `my_live_album_ids`: en
 * la política de almacenamiento el argumento salía de la fila y la llamada se
 * repetía por objeto. Y era la cara de las tres, porque por dentro llama a
 * `album_is_revealed`, que recorre los miembros del carrete y por cada uno sonda
 * `photos`: en un álbum de diez personas, firmar cuarenta miniaturas salían unas
 * cuatrocientas sondas para una respuesta única.
 *
 * Aquí las mismas condiciones van escritas como joins y anti-joins, que es lo
 * que el planificador sabe resolver de una pasada.
 *
 * EQUIVALENCIA, condición por condición, con `can_see_album_photos`:
 *   · album_not_deleted    → a.deleted_at is null
 *   · album_is_revealed    → now() >= a.reveal_at, y o bien admite incompletos
 *                            o no queda ningún miembro sin ninguna foto
 *   · aportar para mirar   → not a.require_photo_to_view, o tengo foto propia
 * La pertenencia sobra para el resultado —en la política va en conjunción con
 * `my_live_album_ids`— pero se deja: es lo que mantiene el conjunto pequeño. */
create or replace function public.my_visible_album_ids()
returns setof uuid language sql stable security definer set search_path=public as $$
  select a.id
  from public.albums a
  join public.album_members me on me.album_id = a.id and me.user_id = (select auth.uid())
  where a.deleted_at is null
    and now() >= a.reveal_at
    and (
      a.allow_incomplete
      or not exists (
        select 1 from public.album_members am
        where am.album_id = a.id
          and not exists (
            select 1 from public.photos p
            where p.album_id = a.id and p.user_id = am.user_id
          )
      )
    )
    and (
      not a.require_photo_to_view
      or exists (
        select 1 from public.photos p
        where p.album_id = a.id and p.user_id = (select auth.uid())
      )
    );
$$;

grant execute on function public.my_album_ids() to authenticated;
grant execute on function public.my_live_album_ids() to authenticated;
grant execute on function public.my_visible_album_ids() to authenticated;
grant execute on function public.shares_album_with(uuid) to authenticated;
grant execute on function public.is_album_member(uuid,uuid) to authenticated;
grant execute on function public.is_album_owner(uuid,uuid) to authenticated;
grant execute on function public.album_not_deleted(uuid) to authenticated;
grant execute on function public.album_is_revealed(uuid) to authenticated;
grant execute on function public.can_see_album_photos(uuid) to authenticated;


/* ==================================================================== *
 *  4. PERMISOS DE TABLA
 *
 *  Las políticas del bloque 5 no bastan por sí solas: PostgREST comprueba
 *  primero los privilegios de tabla, así que sin estos GRANT toda consulta
 *  responde 42501 "permission denied for table ...". Esto es el filtro
 *  grueso; quien decide fila a fila es la RLS.
 * ==================================================================== */

grant usage on schema public to authenticated;

-- El perfil propio se lee, se crea y se renombra desde el cliente.
grant select, insert, update on public.profiles to authenticated;

-- Los carretes se leen, y quien lo creó edita su ficha.
grant select, update on public.albums to authenticated;

/* Sin DELETE, y es a propósito: si el cliente pudiera borrar la fila
 * directamente, quien creó el carrete se saltaría el aviso a los demás. La
 * única puerta es delete_album(), y la fila solo desaparece del todo desde
 * forget_album() o purge_my_deleted_albums(). */
revoke delete on public.albums from authenticated;

-- Miembros y fotos solo se leen: se dan de alta por join_album() y upload_photo().
grant select on public.album_members to authenticated;
grant select on public.photos to authenticated;


/* ==================================================================== *
 *  5. RLS Y POLÍTICAS
 * ==================================================================== */

alter table public.profiles enable row level security;
alter table public.albums enable row level security;
alter table public.album_members enable row level security;
alter table public.photos enable row level security;

alter table public.album_join_attempts enable row level security;

/* NOTA DE RENDIMIENTO, VÁLIDA PARA TODO EL BLOQUE
 *
 * Dos reglas, y las dos cambian el coste sin tocar la seguridad:
 *
 *   1. `(select auth.uid())` en vez de `auth.uid()`. Entre paréntesis pasa a
 *      ser un InitPlan: se calcula UNA vez por consulta en lugar de una vez por
 *      fila comprobada.
 *   2. `x in (select public.my_album_ids())` en vez de `is_album_member(x)`.
 *      Una llamada a función dentro de un USING se evalúa fila a fila: leer una
 *      página de cuarenta fotos hacía cuarenta consultas a `album_members`.
 *      Con la lista de carretes propios resuelta una sola vez, la comprobación
 *      por fila es mirar si un uuid está en un conjunto ya calculado.
 *
 * Lo que se puede ver NO cambia: `my_album_ids()` devuelve exactamente los
 * carretes de los que `is_album_member` diría que sí. */

/* Un perfil se ve si es el tuyo o si compartís algún carrete. Sin la segunda
 * mitad no se podrían pintar los nombres de la gente del álbum; con ella, la
 * lista de usuarios de la app no se puede recorrer desde fuera. */
drop policy if exists profiles_select_related on public.profiles;
create policy profiles_select_related on public.profiles for select to authenticated
using (
  id = (select auth.uid())
  or public.shares_album_with(profiles.id)
);

drop policy if exists profiles_insert_self on public.profiles;
create policy profiles_insert_self on public.profiles for insert to authenticated
with check (id = (select auth.uid()));

drop policy if exists profiles_update_self on public.profiles;
create policy profiles_update_self on public.profiles for update to authenticated
using (id = (select auth.uid())) with check (id = (select auth.uid()));

drop policy if exists albums_select_member on public.albums;
create policy albums_select_member on public.albums for select to authenticated
using (id in (select public.my_album_ids()));

/* La ficha de un carrete eliminado ya no se toca. */
drop policy if exists albums_update_owner on public.albums;
create policy albums_update_owner on public.albums for update to authenticated
using (owner_id = (select auth.uid()) and deleted_at is null) with check (owner_id = (select auth.uid()));

/* No hay política de DELETE: el privilegio está revocado en el bloque 4. */
drop policy if exists albums_delete_owner on public.albums;

drop policy if exists members_select_member on public.album_members;
create policy members_select_member on public.album_members for select to authenticated
using (album_id in (select public.my_album_ids()));

drop policy if exists photos_select_member on public.photos;
create policy photos_select_member on public.photos for select to authenticated
using (album_id in (select public.my_album_ids()));


/* ==================================================================== *
 *  6. FUNCIONES DE NEGOCIO
 *
 *  Aquí viven las reglas del carrete. Están en la base y no en la app a
 *  propósito: cualquiera puede llamar a PostgREST a mano, así que un límite
 *  que solo compruebe la interfaz no es un límite.
 * ==================================================================== */

/* Un código de seis que no choque con ninguno existente. */
create or replace function public.generate_album_code()
returns text language plpgsql volatile set search_path=public as $$
declare chars constant text := 'ABCDEFGHJKLMNPQRSTUVWXYZ23456789'; candidate text;
begin
  loop
    candidate := '';
    for i in 1..6 loop candidate := candidate || substr(chars,1+floor(random()*length(chars))::int,1); end loop;
    exit when not exists(select 1 from public.albums where code=candidate);
  end loop;
  return candidate;
end; $$;

/* Crear carrete. Va por función y no por INSERT porque hay que generar el
 * código y meter a quien lo crea como miembro en el mismo movimiento. */
create or replace function public.create_album(
  p_name text, p_description text, p_reveal_at timestamptz, p_photo_limit int,
  p_film text, p_allow_incomplete boolean,
  p_require_photo_to_view boolean default false, p_date_stamp text default 'clasico',
  p_camera text default 'trasera')
returns table(album_id uuid, code text) language plpgsql security definer set search_path=public as $$
declare new_id uuid:=gen_random_uuid(); new_code text;
begin
  if auth.uid() is null then raise exception 'No autenticado'; end if;
  if not exists(select 1 from public.profiles where id=auth.uid()) then raise exception 'Completa tu perfil'; end if;
  new_code:=public.generate_album_code();
  insert into public.albums(id,code,name,description,owner_id,reveal_at,photo_limit,film,allow_incomplete,require_photo_to_view,date_stamp,camera)
  values(new_id,new_code,trim(p_name),coalesce(p_description,''),auth.uid(),p_reveal_at,p_photo_limit,p_film,p_allow_incomplete,
         coalesce(p_require_photo_to_view,false),coalesce(p_date_stamp,'clasico'),coalesce(p_camera,'trasera'));
  insert into public.album_members(album_id,user_id,role) values(new_id,auth.uid(),'owner');
  return query select new_id,new_code;
end; $$;

/* Entrar con el código. Un carrete eliminado no admite gente nueva.
 *
 * FUERZA BRUTA. Un código son seis caracteres de un alfabeto de 32: unos mil
 * millones de combinaciones, que suena a mucho hasta que se cae en que un
 * script puede probar códigos tan rápido como responda la API, y que lo que
 * busca no es UN carrete concreto sino CUALQUIERA —y con unos pocos miles de
 * carretes vivos, acertar por casualidad deja de ser improbable—.
 *
 * Aquí se cuentan los intentos FALLIDOS de cada cuenta: pasados diez en un
 * cuarto de hora, esa cuenta deja de poder probar durante un rato. Quien entra
 * con un código que le han pasado no lo nota nunca (los aciertos no cuentan) y
 * un barrido automático se queda en diez intentos por cuenta creada, que es un
 * coste que ya no compensa.
 *
 * DEVUELVE UN OBJETO EN VEZ DE LANZAR, y no es un capricho: una función
 * PL/pgSQL corre dentro de la transacción de quien la llama, así que un
 * `raise exception` deshace TAMBIÉN el apunte del intento fallido —y un
 * contador que se borra solo cada vez que falla no frena nada—. El mensaje se
 * escribe en el cliente a partir del código de error. */
create or replace function public.join_album(p_code text)
returns jsonb language plpgsql security definer set search_path=public as $$
declare target uuid; gone timestamptz; fallos int; me uuid := (select auth.uid());
begin
  if me is null then raise exception 'No autenticado'; end if;

  /* La limpieza NO va en cada llamada. Corría siempre, y es un DELETE sobre una
   * tabla global que comparten todas las cuentas, en el camino crítico de cada
   * intento de entrar: bajo concurrencia esos borrados compiten por las mismas
   * filas. Justo lo que peor sienta cuando lo que hay al otro lado es el barrido
   * de códigos que esta tabla existe para frenar.
   *
   * Una de cada cincuenta basta para que la tabla no crezca. El contador de
   * fallos no depende de esto: filtra por sus quince minutos por su cuenta, así
   * que el límite se aplica igual aunque la limpieza no haya corrido. */
  if random() < 0.02 then
    delete from public.album_join_attempts where at < now() - interval '1 hour';
  end if;

  select count(*) into fallos from public.album_join_attempts
   where user_id = me and not ok and at > now() - interval '15 minutes';
  if fallos >= 10 then
    return jsonb_build_object('ok', false, 'error', 'rate_limit');
  end if;

  select id,deleted_at into target,gone from public.albums where code=upper(trim(p_code));

  if target is null then
    insert into public.album_join_attempts(user_id, ok) values (me, false);
    return jsonb_build_object('ok', false, 'error', 'not_found');
  end if;
  if gone is not null then
    insert into public.album_join_attempts(user_id, ok) values (me, false);
    return jsonb_build_object('ok', false, 'error', 'deleted');
  end if;

  insert into public.album_join_attempts(user_id, ok) values (me, true);
  insert into public.album_members(album_id,user_id,role) values(target,me,'member') on conflict do nothing;
  return jsonb_build_object('ok', true, 'album_id', target);
end; $$;

/* El guardián del disparo. Es la ÚNICA autoridad sobre cuántas fotos caben:
 * la interfaz solo pinta el contador, y cualquiera puede llamar a PostgREST a
 * mano, así que un límite comprobado en React no es un límite.
 *
 *   · Que pertenezcas al carrete.
 *   · Que no esté eliminado.
 *   · Que no hayas gastado tu límite. El `for update` bloquea la fila del
 *     álbum mientras se cuenta: sin él, dos disparos a la vez —dos pestañas,
 *     dos dispositivos, un doble toque— leerían los dos el mismo contador y se
 *     colaría uno de más.
 *   · Que el carrete no esté cerrado. Con dos excepciones, abajo.
 *   · Que la ruta del archivo sea exactamente la que le toca. Así el cliente
 *     no puede apuntar una fila a un archivo de otro carrete.
 *
 * IDEMPOTENTE. Lo primero que hace es mirar si esa captura ya entró, y si ya
 * está devuelve la misma fotografía sin tocar nada. Eso convierte en inofensivo
 * el escenario que antes creaba duplicados —o algo peor: el cliente subía la
 * foto, Postgres la guardaba, la respuesta se perdía por el camino, el cliente
 * daba el disparo por fallido y reintentaba—. La comprobación va ANTES del
 * límite a propósito: un reintento no puede gastar un segundo disparo.
 *
 * EL DISPARO DE MEDIANOCHE. Foto hecha a las 23:59, carrete cerrado a las
 * 00:00, conexión de vuelta a las 00:03. Se acepta, con dos condiciones que se
 * comprueban aquí y no en el dispositivo: que el SERVIDOR vea que han pasado
 * menos de quince minutos desde el cierre, y que la hora de disparo declarada
 * sea anterior al cierre. La primera acota el abuso a esa ventana pase lo que
 * pase con el reloj del móvil; la segunda es solo coherencia. Pasados los
 * quince minutos no entra nada, se declare la hora que se declare.
 *
 * `captured_at` viene del dispositivo y por eso se acota: nunca en el futuro,
 * nunca más de treinta días atrás. Ordenar la tira por él sería regalarle a
 * cualquiera el poder de colocar su foto donde quisiera; la tira va por
 * `created_at`, que lo pone Postgres.
 */
create or replace function public.upload_photo(
  p_album_id uuid, p_capture_id uuid, p_storage_path text, p_film text,
  p_captured_at timestamptz default null)
returns jsonb language plpgsql security definer set search_path=public as $$
declare
  /* `record` y no `public.albums`: abajo solo se piden las cuatro columnas que
   * esta función usa, no la fila entera. Si algún día hace falta otra, hay que
   * añadirla AL SELECT además de usarla aquí; con `record` el fallo sale al
   * ejecutar, no al crear la función. */
  a record; mine int; missing_me boolean; shot timestamptz;
  me uuid := (select auth.uid()); found_id uuid; result jsonb;
begin
  if me is null then raise exception 'No autenticado'; end if;
  if not public.is_album_member(p_album_id) then raise exception 'No perteneces a este carrete'; end if;

  /* ¿Ya entró esta captura? Entonces esto es un reintento y no hay nada que
   * decidir: se devuelve la fotografía que ya existe. */
  select p.id into found_id from public.photos p
   where p.album_id = p_album_id and p.client_capture_id = p_capture_id;
  if found_id is not null then
    select jsonb_build_object('id',p.id,'user_id',p.user_id,'user_name',pr.name,
                              'created_at',p.created_at,'captured_at',p.captured_at,'duplicate',true)
      into result
      from public.photos p join public.profiles pr on pr.id=p.user_id
     where p.id = found_id;
    return result;
  end if;

  /* Las cuatro columnas que deciden, no las dieciocho de la fila: `description`
   * y `cover_path` no pintan nada aquí. El `for update` sigue siendo lo que
   * impide que dos disparos simultáneos lean el mismo contador y se cuele uno
   * de más, y por eso no se toca: serializa las subidas de un mismo carrete a
   * propósito. */
  select deleted_at, photo_limit, reveal_at, allow_incomplete
    into a from public.albums where id=p_album_id for update;
  if a.deleted_at is not null then raise exception 'Este carrete se ha eliminado'; end if;

  select count(*) into mine from public.photos where album_id=p_album_id and user_id=me;
  if mine>=a.photo_limit then raise exception 'Has alcanzado el límite de fotografías'; end if;
  missing_me := mine=0;

  shot := coalesce(p_captured_at, now());
  if shot > now() then shot := now(); end if;
  if shot < now() - interval '30 days' then shot := now() - interval '30 days'; end if;

  if now() >= a.reveal_at
     -- prórroga: el álbum espera a todo el mundo y tú eres quien falta
     and not (not a.allow_incomplete and missing_me and not public.album_is_revealed(p_album_id))
     -- subida tardía de algo disparado antes del cierre
     and not (shot < a.reveal_at and now() < a.reveal_at + interval '15 minutes')
  then
    raise exception 'El carrete está cerrado';
  end if;

  if p_storage_path <> format('albums/%s/photos/%s.jpg',p_album_id,p_capture_id)
     and p_storage_path <> format('albums/%s/photos/%s.webp',p_album_id,p_capture_id) then
    raise exception 'Ruta de archivo no válida';
  end if;

  /* `do nothing` y no un insert a pelo: dos reintentos que lleguen a la vez
   * pasarían los dos la comprobación de arriba y el segundo reventaría con un
   * error de clave duplicada que el cliente leería como "ha fallado". */
  insert into public.photos(id,album_id,user_id,storage_path,film,client_capture_id,captured_at)
  values(p_capture_id,p_album_id,me,p_storage_path,p_film,p_capture_id,shot)
  on conflict (album_id, client_capture_id) do nothing;

  select jsonb_build_object('id',p.id,'user_id',p.user_id,'user_name',pr.name,
                            'created_at',p.created_at,'captured_at',p.captured_at,'duplicate',false)
    into result
    from public.photos p join public.profiles pr on pr.id=p.user_id
   where p.album_id = p_album_id and p.client_capture_id = p_capture_id;
  return result;
end; $$;

/* Revelar a mano, antes de la fecha. Solo quien creó el carrete, y de paso se
 * levanta la espera: si se revela ahora, no se espera ya a nadie. */
create or replace function public.reveal_album(p_album_id uuid)
returns void language plpgsql security definer set search_path=public as $$
begin
  if not public.is_album_owner(p_album_id) then raise exception 'Solo el propietario puede revelar el carrete'; end if;
  if not public.album_not_deleted(p_album_id) then raise exception 'Este carrete se ha eliminado'; end if;
  update public.albums set reveal_at=now(),allow_incomplete=true where id=p_album_id;
end; $$;

/* Eliminar.
 *
 * Se guarda cuántas fotos había, se marca el carrete y se van las filas de
 * `photos`. Los ARCHIVOS los borra el cliente ANTES de llamar aquí, porque
 * Storage no se puede vaciar desde SQL —borrar de `storage.objects` no retira
 * el archivo— y porque sin las filas ya nadie sabría qué archivos había que
 * retirar. Si esa limpieza falla, el cliente no llega a llamar a esta
 * función: las filas siguen ahí y el borrado se puede reintentar.
 *
 * La fila del carrete no se borra todavía. Hacerlo de golpe haría desaparecer
 * el álbum de la lista de todo el mundo sin explicar nada; queda como lápida
 * hasta que la última persona lo quita de su lista (forget_album) o pasa el
 * plazo (purge_my_deleted_albums). Mientras está marcada, no se puede hacer
 * nada con ella: ni ver fotos, ni subir, ni editar, ni revelar, ni entrar. */
create or replace function public.delete_album(p_album_id uuid)
returns void language plpgsql security definer set search_path=public as $$
declare total int;
begin
  if not public.is_album_owner(p_album_id) then
    raise exception 'Solo quien creó el carrete puede eliminarlo';
  end if;

  select count(*) into total from public.photos where album_id = p_album_id;

  update public.albums
     set deleted_at = coalesce(deleted_at, now()),
         deleted_photos = greatest(deleted_photos, total)
   where id = p_album_id;

  delete from public.photos where album_id = p_album_id;
end; $$;

/* Quitarse de la lista un carrete ya eliminado.
 *
 * Con los activos no vale: salirse de un carrete vivo es otra decisión y
 * tendría que resolver qué pasa con las fotos ya subidas. Cuando se marcha la
 * última persona, la fila se borra de verdad. */
create or replace function public.forget_album(p_album_id uuid)
returns void language plpgsql security definer set search_path=public as $$
begin
  if not exists(select 1 from public.albums where id=p_album_id and deleted_at is not null) then
    raise exception 'Este carrete sigue activo';
  end if;
  delete from public.album_members where album_id=p_album_id and user_id=auth.uid();
  if not exists(select 1 from public.album_members where album_id=p_album_id) then
    delete from public.albums where id=p_album_id;
  end if;
end; $$;

/* Las lápidas tampoco son para siempre.
 *
 * Pasado el plazo el aviso ya ha cumplido, así que la fila se va de verdad y
 * con ella sus miembros por cascada. Los archivos ya no estaban. Solo toca
 * carretes eliminados en los que participo, y la llama la app una vez por
 * sesión: así la limpieza no necesita ningún cron.
 *
 * Es security definer porque `authenticated` no tiene DELETE sobre `albums`. */
create or replace function public.purge_my_deleted_albums(p_older_than interval default '30 days')
returns int language plpgsql security definer set search_path=public as $$
declare gone int;
begin
  if auth.uid() is null then raise exception 'No autenticado'; end if;

  with borrados as (
    delete from public.albums a
     where a.deleted_at is not null
       and a.deleted_at < now() - p_older_than
       and exists (
         select 1 from public.album_members m
         where m.album_id = a.id and m.user_id = (select auth.uid())
       )
    returning 1
  )
  select count(*)::int into gone from borrados;

  return gone;
end; $$;

/* La lista de inicio.
 *
 * Existe por una razón de tráfico. La pantalla de inicio solo pinta
 * contadores —"12 disparos · 3/30 tuyos"—, y para eso el select anidado de
 * PostgREST devolvía una fila por cada foto de CADA carrete de la lista: con
 * veinte carretes de trescientas fotos, seis mil filas para escribir unos
 * números. Aquí los contadores los suma Postgres y vuelven como jsonb, así
 * que la respuesta crece con la GENTE del carrete, no con sus FOTOS.
 *
 * Es security INVOKER (el modo por defecto, sin `security definer`) a
 * propósito: así sigue mandando la RLS de siempre y esta función no puede
 * enseñar un carrete que su dueño no vería. El `exists` del final es
 * redundante con la política `albums_select_member`, pero deja la intención
 * escrita.
 *
 * Todas las referencias van cualificadas con su alias (`a.`, `own.`, `m.`…)
 * porque los nombres de `returns table` se comportan como parámetros y
 * taparían a las columnas del mismo nombre.
 *
 * VA POR PÁGINAS, y el tamaño por defecto bajó de 100 a 20. Antes tenía tope
 * pero no desplazamiento, y eso costaba dos cosas: quien pasara de cien
 * carretes perdía los más antiguos SIN NINGÚN AVISO —no había "ver más" al que
 * llegar, simplemente no estaban—, y sobre todo, cada carrete de la lista
 * arrastra su propio recuento de fotos en el `lateral` de abajo. Ese recuento
 * crece con las fotos acumuladas en toda la vida de la cuenta, no con lo que la
 * pantalla enseña: un carrete de hace dos años que ya nadie abre se pagaba
 * entero en cada visita a inicio. Con veinte por página se paga una quinta
 * parte, y lo que no se mira no se cuenta.
 *
 * OJO CON EL DESPLAZAMIENTO, que aquí no es tan estable como en `album_photos`.
 * La tira de fotos solo crece POR EL FINAL, así que paginar por desplazamiento
 * no descoloca nada. Esta lista va por `created_at desc` y un carrete nuevo
 * entra POR ARRIBA: crear uno mientras se pasa página desplaza todo lo demás y
 * puede repetir una fila. Por eso el cliente descarta por id al añadir la
 * página (ver `listAlbums`). Si algún día molesta de verdad, la solución es un
 * cursor sobre `created_at` en lugar del desplazamiento. */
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
language sql stable set search_path=public as $$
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
    /* De un carrete eliminado no quedan filas en `photos`: el total sale de la
     * foto fija que guardó delete_album(). */
    case when a.deleted_at is null then c.total else a.deleted_photos end
  from public.albums a
  join public.profiles own on own.id = a.owner_id
  /* Los contadores por persona y el total salen de UNA sola pasada por las
   * fotos del carrete. Antes eran dos subconsultas independientes que recorrían
   * la misma partición de `photos` una detrás de otra para sacar dos números que
   * salen del mismo agrupamiento: con cien carretes en la lista, doscientos
   * recorridos donde bastaban cien. El total es la suma de los contadores.
   *
   * El agregado sin `group by` devuelve siempre una fila, también cuando el
   * carrete no tiene ninguna foto; en ese caso vienen a null y de ahí los dos
   * `coalesce`: un carrete recién creado tiene que decir 0, no vacío. */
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
  where exists (
    select 1 from public.album_members me
    where me.album_id = a.id and me.user_id = (select auth.uid())
  )
  order by a.created_at desc
  offset greatest(0, coalesce(p_offset, 0))
  limit greatest(1, least(coalesce(p_limit, 20), 200));
$$;

/* La ficha de UN carrete, con la misma forma que una fila de la lista.
 *
 * Antes esto era un select anidado de PostgREST que se traía el álbum, sus
 * miembros y UNA FILA POR CADA FOTOGRAFÍA. Abrir un carrete de trescientas
 * fotos bajaba trescientas filas para pintar una pantalla donde caben seis, y
 * volvía a bajarlas enteras cada vez que Realtime avisaba de cualquier cosa.
 * Aquí vuelven los contadores ya sumados y ninguna foto: la tira se pide
 * aparte, por páginas y solo hasta donde se llegue a mirar.
 *
 * `security invoker` (el modo por defecto): manda la RLS de siempre, así que
 * esta función no puede enseñar un carrete que no sea tuyo. */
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
language sql stable set search_path=public as $$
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
  /* Una sola pasada por las fotos, igual que en `albums_overview`: los dos
   * números salen del mismo agrupamiento. Que las dos funciones lo calculen por
   * el mismo camino no es solo limpieza —es lo que garantiza que la lista y la
   * ficha de un carrete no puedan discrepar. */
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
  where a.id = p_album_id;
$$;

/* Una página de la tira.
 *
 * El orden es `created_at` —la hora a la que Postgres aceptó la foto—, que no
 * retrocede nunca: las fotos solo se añaden AL FINAL, así que paginar por
 * desplazamiento es estable aunque haya gente disparando mientras se pasa
 * página, y el número de fotograma sale de sumar el desplazamiento. Ordenar por
 * `captured_at` sería dejar que el reloj de un móvil colocara su foto donde
 * quisiera. */
create or replace function public.album_photos(p_album_id uuid, p_offset int default 0, p_limit int default 40)
returns table(
  id uuid, user_id uuid, storage_path text, film text,
  created_at timestamptz, captured_at timestamptz, client_capture_id uuid
)
language sql stable set search_path=public as $$
  select p.id, p.user_id, p.storage_path, p.film::text, p.created_at, p.captured_at, p.client_capture_id
  from public.photos p
  where p.album_id = p_album_id
  order by p.created_at, p.id
  offset greatest(0, coalesce(p_offset, 0))
  limit greatest(1, least(coalesce(p_limit, 40), 200));
$$;

/* Comprobación ligera para que el frontend distinga "backend desactualizado"
 * de un fallo de red o de una consulta concreta. */
create or replace function public.app_schema_check()
returns jsonb language sql stable set search_path=public as $$
  select jsonb_build_object(
    'ok', true,
    'schema_version', 3,
    'capabilities', jsonb_build_array(
      /* v2 = acepta desplazamiento. La app pide esta capacidad, así que un
       * frontend nuevo contra un backend sin actualizar se encuentra el aviso
       * de "backend desactualizado" en vez de un error de función no
       * encontrada, que es lo que pasaría al llamarla con dos parámetros. */
      'albums_overview:v2',
      'album_detail:v1',
      'album_photos:v1',
      'join_album:jsonb',
      'upload_photo:capture_id:v1'
    )
  );
$$;

/* `generate_album_code()` no se concede: solo la llama create_album() desde
 * dentro, y esa es security definer. El cliente no tiene nada que hacer ahí. */
grant execute on function public.create_album(text,text,timestamptz,int,text,boolean,boolean,text,text) to authenticated;
grant execute on function public.join_album(text) to authenticated;
grant execute on function public.upload_photo(uuid,uuid,text,text,timestamptz) to authenticated;
grant execute on function public.album_detail(uuid) to authenticated;
grant execute on function public.album_photos(uuid,int,int) to authenticated;
grant execute on function public.app_schema_check() to authenticated;
grant execute on function public.reveal_album(uuid) to authenticated;
grant execute on function public.delete_album(uuid) to authenticated;
grant execute on function public.forget_album(uuid) to authenticated;
grant execute on function public.purge_my_deleted_albums(interval) to authenticated;
grant execute on function public.albums_overview(int,int) to authenticated;


/* ==================================================================== *
 *  7. ALMACENAMIENTO
 *
 *  Bucket PRIVADO. Nada se sirve público: cada archivo se pide con una URL
 *  firmada, y firmarla pasa por estas políticas.
 *
 *  La estructura de nombres es la que interpretan las políticas, así que no
 *  es decorativa:
 *      albums/<id>/photos/<uuid>.webp          la foto
 *      albums/<id>/photos/<uuid>-thumb.webp    su miniatura
 *      albums/<id>/cover-<ts>.webp             la portada
 *
 *  La extensión puede ser `.webp` (lo que graba la app hoy) o `.jpg` (lo que
 *  grabó hasta la migración a WebP, y lo que sigue grabando donde el navegador
 *  no sabe codificar WebP). Las dos conviven: nada de lo que ya está subido se
 *  toca ni se convierte.
 *
 *  `storage.foldername(name)` devuelve solo las CARPETAS, sin el archivo. Para
 *  una foto son {albums,<id>,photos} y para una portada {albums,<id>}: ese
 *  `array_length(...) = 2` es lo que distingue una portada de cualquier ruta
 *  más profunda que quisiera colarse como tal.
 *
 *  La portada lleva marca de tiempo en el nombre porque así es inmutable y se
 *  puede cachear un año. Con el `cover.jpg` fijo de antes había que revalidarla
 *  en cada visita a la lista. Se siguen aceptando los nombres antiguos.
 * ==================================================================== */

insert into storage.buckets(id,name,public,file_size_limit,allowed_mime_types)
values('album-media','album-media',false,6291456,array['image/jpeg','image/png','image/webp'])
on conflict(id) do update set public=false,file_size_limit=excluded.file_size_limit,allowed_mime_types=excluded.allowed_mime_types;

/* Subir: fotos, cualquiera del carrete; portada, solo quien lo creó. Y en
 * ningún caso a un carrete eliminado. */
drop policy if exists media_insert_member on storage.objects;
create policy media_insert_member on storage.objects for insert to authenticated with check (
  bucket_id='album-media' and (storage.foldername(name))[1]='albums'
  and public.is_album_member(((storage.foldername(name))[2])::uuid)
  and public.album_not_deleted(((storage.foldername(name))[2])::uuid)
  and (
    ((storage.foldername(name))[3]='photos')
    or (
      array_length(storage.foldername(name),1) = 2
      and name ~ ('^albums/' || (storage.foldername(name))[2] || '/cover[^/]*\.(jpg|jpeg|webp)$')
      and public.is_album_owner(((storage.foldername(name))[2])::uuid)
    )
  )
);

drop policy if exists media_update_owner_cover on storage.objects;
create policy media_update_owner_cover on storage.objects for update to authenticated using (
  bucket_id='album-media'
  and array_length(storage.foldername(name),1) = 2
  and name ~ ('^albums/' || (storage.foldername(name))[2] || '/cover[^/]*\.(jpg|jpeg|webp)$')
  and public.is_album_owner(((storage.foldername(name))[2])::uuid)
);

/* Leer. Esta es la política que sostiene toda la idea de la app:
 *
 *   · la portada se ve siempre (es lo único que se enseña antes del revelado),
 *   · las demás fotos solo si can_see_album_photos() dice que sí,
 *   · y tus propias fotos siempre, aunque el carrete no esté revelado.
 *
 * De un carrete eliminado no se firma nada, ni la portada ni las fotos
 * propias. */
/* NOTA DE RENDIMIENTO. Las dos primeras condiciones iban escritas como
 * `is_album_member(...)`, `album_not_deleted(...)` y `can_see_album_photos(...)`,
 * con el id del carrete sacado de la propia fila. Eso obligaba a Postgres a
 * llamarlas UNA VEZ POR OBJETO: firmar la tira de cuarenta miniaturas eran
 * ciento veinte llamadas —y `can_see_album_photos` recorre por dentro los
 * miembros del álbum sondando `photos` por cada uno— para responder tres
 * preguntas cuya respuesta es idéntica en las cuarenta filas, porque todas las
 * rutas son del mismo carrete.
 *
 * Escritas como `x in (select ...)`, los conjuntos se calculan una sola vez por
 * consulta y la comprobación por fila pasa a ser mirar si un uuid está dentro.
 * Es el mismo cambio que la nota del bloque 5 explica para las políticas de
 * tabla; aquí no se había podido aplicar por el argumento dependiente de la
 * fila, y lo que lo desbloquea es tener los conjuntos ya hechos (bloque 3).
 *
 * LO QUE SE PUEDE VER NO CAMBIA: `my_live_album_ids()` devuelve los álbumes
 * para los que `is_album_member and album_not_deleted` decía que sí, y
 * `my_visible_album_ids()` aquellos para los que lo decía `can_see_album_photos`.
 *
 * La tercera rama —tus propias fotos— sí depende del objeto y no se puede sacar
 * de la consulta, pero se le dio la vuelta a la comparación (ver su comentario
 * abajo): se sigue evaluando una vez por objeto, solo que ahora cada evaluación
 * es una búsqueda por índice en vez de una regexp por cada foto tuya. */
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
    /* Tus propias fotos siempre, aunque el carrete no esté revelado. Vale
     * también para la miniatura, que no tiene fila propia en `photos`: se
     * comprueba la ruta de la foto grande de la que cuelga. El filtro por
     * álbum no es decorativo, es lo que deja usar idx_photos_album_user en vez
     * de recorrer todas tus fotos de todos tus carretes.
     *
     * LA COMPARACIÓN VA DEL REVÉS A PROPÓSITO. Antes se derivaba la miniatura
     * de CADA ruta guardada —`regexp_replace(p.storage_path, ...) = name`—, y
     * con la función encima de la columna el índice único de `storage_path` no
     * se puede usar: había que traer del montón todas tus fotos del carrete y
     * ejecutar una regexp por cada una. Como esta rama se evalúa una vez por
     * objeto, y en un carrete sin revelar es la ÚNICA que puede decir que sí,
     * firmar una tira de cuarenta miniaturas con cien fotos tuyas salían hasta
     * cuatro mil regexps para responder cuarenta veces la misma pregunta.
     *
     * Ahora se deriva la ruta original DEL NOMBRE que preguntan, que es una
     * constante en cada comprobación: la condición vuelve a ser una igualdad y
     * entra por `photos_storage_path_key`.
     *
     * EQUIVALENCIA: si `name` no acaba en `-thumb.<ext>` la regexp lo deja tal
     * cual y la segunda alternativa colapsa en la primera, que es el caso de la
     * foto grande. El único caso que divergiría sería una fila de `photos` cuyo
     * propio `storage_path` terminase en `-thumb.<ext>`, y esas filas no
     * existen: las miniaturas nunca tienen fila (ver `thumbPathFor`). */
    or exists(
      select 1 from public.photos p
      where p.album_id = ((storage.foldername(name))[2])::uuid
        and p.user_id = (select auth.uid())
        and p.storage_path in (
              name,
              regexp_replace(name, '-thumb(\.[A-Za-z0-9]+)$', '\1')
            )
    )
  )
);

/* Borrar: quien creó el carrete, lo que sea (es lo que permite vaciarlo al
 * eliminarlo, miniaturas incluidas, que no tienen fila en `photos`); y
 * cualquiera, sus propios archivos.
 *
 * La condición sobre `owner` —la columna que guarda quién subió el objeto— es
 * la que permite RETIRAR UN ARCHIVO HUÉRFANO. Sin ella, cuando el servidor
 * rechazaba un disparo después de haber subido los bytes (carrete cerrado,
 * límite gastado), el archivo se quedaba en el bucket para siempre: no tenía
 * fila en `photos`, así que su propio autor no podía borrarlo. Solo alcanza a
 * la carpeta `photos/` de un carrete al que se pertenece y solo a lo que uno
 * mismo subió, así que no abre nada que no estuviera ya abierto. Si en alguna
 * versión de Storage `owner` viniera vacío, esta rama simplemente no se cumple
 * y todo lo demás sigue funcionando igual: solo se pierde esa limpieza.
 *
 * Aquí no se comprueba `album_not_deleted` a propósito: hay que poder limpiar
 * los archivos de un carrete ya marcado. */
drop policy if exists media_delete_own_or_owner on storage.objects;
create policy media_delete_own_or_owner on storage.objects for delete to authenticated using (
  bucket_id='album-media' and (
    public.is_album_owner(((storage.foldername(name))[2])::uuid)
    /* Misma inversión que en `media_select_allowed`, y por el mismo motivo: la
     * regexp va sobre `name` para que la comparación entre por el índice único
     * de `storage_path`. Aquí pesa menos —borrar es raro y va por tandas— pero
     * las dos políticas tienen que decir exactamente lo mismo, o habría
     * archivos que se pueden ver y no se pueden retirar. */
    or exists(
      select 1 from public.photos p
      where p.album_id = ((storage.foldername(name))[2])::uuid
        and p.user_id = (select auth.uid())
        and p.storage_path in (
              name,
              regexp_replace(name, '-thumb(\.[A-Za-z0-9]+)$', '\1')
            )
    )
    or (
      owner = (select auth.uid())
      and (storage.foldername(name))[3] = 'photos'
      and public.is_album_member(((storage.foldername(name))[2])::uuid)
    )
  )
);


/* ==================================================================== *
 *  8. TIEMPO REAL
 *
 *  La app escucha los cambios del carrete abierto. `alter publication ... add
 *  table` da error si la tabla ya está dentro, así que se comprueba antes: es
 *  lo que permite volver a lanzar este archivo sin que reviente aquí.
 * ==================================================================== */

do $$
declare t text;
begin
  if not exists (select 1 from pg_publication where pubname='supabase_realtime') then
    raise notice 'No existe la publicación supabase_realtime: actívala en Database → Replication.';
    return;
  end if;

  for t in select unnest(array['albums','album_members','photos']) loop
    if not exists (
      select 1 from pg_publication_tables
      where pubname='supabase_realtime' and schemaname='public' and tablename=t
    ) then
      execute format('alter publication supabase_realtime add table public.%I', t);
    end if;
  end loop;
end $$;


/* ==================================================================== *
 *  EMPEZAR DE CERO DE VERDAD  (descomentar solo si es lo que quieres)
 *
 *  Esto borra TODOS los carretes, TODAS las fotos y TODOS los perfiles. No
 *  hay vuelta atrás y no se puede recuperar nada.
 *
 *  Las cuentas de Authentication no se tocan aquí: se borran desde el panel,
 *  en Authentication → Users. Al borrar una cuenta cae su perfil, y con él
 *  sus carretes y sus fotos por cascada.
 *
 *  Y los ARCHIVOS del bucket tampoco se van con esto: hay que vaciar
 *  `album-media` a mano desde Storage en el panel. Si borras las filas sin
 *  vaciar el bucket, los archivos se quedan ocupando espacio para siempre y
 *  ya no habrá nada que diga cuáles eran.
 *
 *  El orden importa: primero lo que apunta, después lo apuntado.
 * ==================================================================== */

-- delete from public.photos;
-- delete from public.album_members;
-- delete from public.albums;
-- delete from public.profiles;
