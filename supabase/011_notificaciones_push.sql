/* ==================================================================== *
 *  011 — AVISO PUSH AL REVELARSE
 *
 *  Vuelven las notificaciones que retiró la 008, pero SOLO una: "tu carrete se
 *  ha revelado". El aviso por cada disparo ajeno no vuelve, y es deliberado —
 *  era una invocación de la Edge Function por cada foto subida, que es
 *  justamente lo que la 008 daba por ganado al quitarlo. Además, desde la 010
 *  no habría nada que enseñar: antes del revelado no se ve ninguna foto.
 *
 *  DIFERENCIAS CON LA 006, que es de donde sale casi todo esto:
 *
 *    · Sin `album_notifications`. Con un solo tipo de aviso, esa tabla era una
 *      fila por carrete para guardar un booleano: ahora es la columna
 *      `albums.revealed_notified_at`.
 *    · Sin `failed_at`. Una suscripción que devuelve 404 o 410 no está
 *      "fallando", está MUERTA: el navegador la ha revocado y no va a volver.
 *      Se borra, que es lo que dice el estándar.
 *    · El reparto va con `for update skip locked`, que es lo que hace
 *      imposible que dos barridos solapados avisen dos veces (bloque 3).
 *
 *  QUIÉN ENVÍA: la Edge Function `avisar-revelados`, invocada cada minuto por
 *  pg_cron. Nadie tiene por qué estar delante a la hora del revelado, así que
 *  no puede depender de que haya un cliente despierto — ni de un `setTimeout`
 *  en el navegador, que muere al cerrar la pestaña.
 *
 *  LO QUE NO CUBRE, Y HAY QUE DECIRLO EN LA INTERFAZ: en iOS, Safari solo
 *  entrega push a las webs añadidas a la pantalla de inicio. Quien no instale
 *  la PWA no recibirá nada, y no hay canal alternativo — el correo se descartó
 *  por decisión de producto.
 *
 *  ES IDEMPOTENTE. Se puede relanzar entera.
 * ==================================================================== */


/* ==================================================================== *
 *  1. LOS DISPOSITIVOS
 *
 *  Una fila por dispositivo y navegador, no por persona: la misma cuenta en el
 *  móvil y en el portátil son dos suscripciones.
 *
 *  `endpoint` es la clave primaria porque es lo que identifica de verdad a un
 *  destinatario, y porque volver a suscribirse en el mismo navegador devuelve
 *  el mismo endpoint: así el `on conflict` de la app actualiza en vez de
 *  duplicar.
 *
 *  `p256dh` y `auth` son las claves de cifrado que da `pushManager.subscribe`.
 *  Sin ellas el mensaje no se puede cifrar, y el estándar no admite enviarlo
 *  en claro. Hay que guardar la suscripción ENTERA, no solo el endpoint.
 * ==================================================================== */

create table if not exists public.push_subscriptions (
  endpoint    text primary key,
  user_id     uuid not null references public.profiles(id) on delete cascade,
  p256dh      text not null,
  auth        text not null,
  user_agent  text,
  created_at  timestamptz not null default now()
);

create index if not exists idx_push_user on public.push_subscriptions(user_id);

alter table public.push_subscriptions enable row level security;

/* Cada cual gestiona las suyas y no ve las de nadie. La Edge Function las lee
 * con la service role, que se salta la RLS: así un usuario no puede enumerar
 * los dispositivos de los demás ni averiguar quién tiene avisos activados. */
drop policy if exists push_select_own on public.push_subscriptions;
create policy push_select_own on public.push_subscriptions for select to authenticated
  using (user_id = (select auth.uid()));

drop policy if exists push_insert_own on public.push_subscriptions;
create policy push_insert_own on public.push_subscriptions for insert to authenticated
  with check (user_id = (select auth.uid()));

drop policy if exists push_update_own on public.push_subscriptions;
create policy push_update_own on public.push_subscriptions for update to authenticated
  using (user_id = (select auth.uid())) with check (user_id = (select auth.uid()));

drop policy if exists push_delete_own on public.push_subscriptions;
create policy push_delete_own on public.push_subscriptions for delete to authenticated
  using (user_id = (select auth.uid()));

grant select, insert, update, delete on public.push_subscriptions to authenticated;


/* ==================================================================== *
 *  2. LA MARCA DE "YA AVISADO"
 *
 *  En la propia ficha del carrete. Nula mientras no se haya avisado, con la
 *  hora del envío en cuanto se avisa.
 * ==================================================================== */

alter table public.albums add column if not exists revealed_notified_at timestamptz;

/* Índice PARCIAL, y por eso lleva el `where`: la consulta del barrido busca los
 * que todavía no tienen marca, y esos son una minoría que va menguando. Un
 * índice sobre toda la columna costaría escritura en cada carrete para no
 * ayudar a nadie. */
create index if not exists idx_albums_sin_aviso
  on public.albums(reveal_at) where revealed_notified_at is null and deleted_at is null;


/* ==================================================================== *
 *  3. EL REPARTO ATÓMICO
 *
 *  Esta es la función que impide el aviso duplicado, así que conviene leerla
 *  despacio.
 *
 *  El problema real: pg_cron dispara cada minuto, y una invocación lenta puede
 *  seguir viva cuando arranca la siguiente. Si las dos leyeran "carretes sin
 *  avisar" y luego las dos enviaran, todo el mundo recibiría el aviso dos veces.
 *
 *  La solución no es leer y luego marcar —entre las dos cosas cabe la otra
 *  ejecución— sino MARCAR Y DEVOLVER EN LA MISMA SENTENCIA. El `update ...
 *  returning` hace las dos cosas de una vez, y el `for update skip locked` del
 *  subselect hace que la segunda ejecución ni siquiera espere a las filas que
 *  la primera tiene cogidas: se las salta y se lleva otras. Cuando la primera
 *  confirma, esas filas ya tienen marca y no vuelven a salir.
 *
 *  Resultado: cada carrete se lo lleva UNA ejecución y solo una.
 *
 *  `album_is_revealed` ya contempla el ajuste de "esperar a que dispare todo el
 *  mundo", así que un carrete cuya fecha pasó pero sigue esperando a alguien no
 *  sale de aquí hasta que se revela de verdad. Y `now() >= reveal_at` va además
 *  suelto en el `where` para que el índice parcial sirva de algo: sin él habría
 *  que llamar a la función por cada carrete de la tabla.
 *
 *  EL LÍMITE DE 200 es la ración de una ejecución. Con el barrido cada minuto,
 *  un pico de carretes revelándose a la vez se reparte en varias pasadas en vez
 *  de agotar el tiempo de la función y no avisar a nadie.
 * ==================================================================== */

create or replace function public.claim_reveal_notices(p_limit int default 200)
returns table(album_id uuid, album_name text)
language sql volatile security definer set search_path=public as $$
  update public.albums a
     set revealed_notified_at = now()
   where a.id in (
     select b.id
       from public.albums b
      where b.revealed_notified_at is null
        and b.deleted_at is null
        and now() >= b.reveal_at
        and public.album_is_revealed(b.id)
      order by b.reveal_at
      limit greatest(1, least(coalesce(p_limit, 200), 500))
      for update skip locked
   )
   returning a.id, a.name::text;
$$;

/* La marcha atrás. Si la función de borde no consigue entregar NI UN aviso de
 * un carrete —se cayó el servicio de push, se quedó sin red—, devuelve la marca
 * a nulo y el barrido siguiente lo vuelve a intentar.
 *
 * Solo se usa cuando fallan TODOS los destinatarios. Si alguno recibió el
 * aviso, la marca se queda: reintentar le mandaría un segundo aviso a quien ya
 * lo tenía, y de las dos formas de equivocarse esa es la peor. */
create or replace function public.release_reveal_notice(p_album_id uuid)
returns void language sql volatile security definer set search_path=public as $$
  update public.albums set revealed_notified_at = null where id = p_album_id;
$$;

/* A quién hay que avisar: los dispositivos de todos los miembros del carrete.
 *
 * Al contrario que en la 006 no hay a quién excluir. Aquel aviso lo provocaba
 * una persona al disparar y no tenía sentido devolvérselo; el revelado no lo
 * provoca nadie, le llega a todo el mundo por igual. */
create or replace function public.push_targets(p_album_id uuid)
returns table(endpoint text, p256dh text, auth text)
language sql stable security definer set search_path=public as $$
  select s.endpoint, s.p256dh, s.auth
    from public.push_subscriptions s
    join public.album_members m on m.user_id = s.user_id
   where m.album_id = p_album_id;
$$;

/* Solo la service role ejecuta las tres: el cliente no tiene nada que hacer
 * aquí, y `claim_reveal_notices` además escribe. */
revoke execute on function public.claim_reveal_notices(int) from public, authenticated;
revoke execute on function public.release_reveal_notice(uuid) from public, authenticated;
revoke execute on function public.push_targets(uuid) from public, authenticated;


/* ==================================================================== *
 *  4. LA VERSIÓN DEL ESQUEMA
 *
 *  Sube a 5 y añade la capacidad. El cliente NO la exige todavía: quien no
 *  tenga esto aplicado se queda sin avisos, no sin app.
 * ==================================================================== */

create or replace function public.app_schema_check()
returns jsonb language sql stable set search_path=public as $$
  select jsonb_build_object(
    'ok', true,
    'schema_version', 5,
    'capabilities', jsonb_build_array(
      'albums_overview:v2',
      'album_detail:v1',
      'album_photos:v1',
      'join_album:jsonb',
      'upload_photo:capture_id:v1',
      'album_storage_paths:v1',
      'photos_hidden_until_reveal:v1',
      'push_reveal:v1'
    )
  );
$$;


/* ==================================================================== *
 *  DESPLIEGUE — lo que hay que hacer a mano en el proyecto
 *
 *  1) El par de claves VAPID, UNA sola vez y en tu máquina:
 *
 *       npx web-push generate-vapid-keys
 *
 *     Son la identidad del emisor: si se pierden, todas las suscripciones que
 *     haya en la calle dejan de valer y hay que volver a pedir permiso a todo
 *     el mundo. Guárdalas donde guardes las contraseñas.
 *
 *  2) Los secretos de la función:
 *
 *       supabase secrets set VAPID_PUBLIC_KEY=...
 *       supabase secrets set VAPID_PRIVATE_KEY=...
 *       supabase secrets set VAPID_SUBJECT=mailto:tu@correo.com
 *
 *     La PÚBLICA además va al frontend como NEXT_PUBLIC_VAPID_PUBLIC_KEY (en
 *     .env.local y en las variables de Netlify, con el ámbito Builds activado).
 *     La PRIVADA no sale del servidor jamás: si acaba en una NEXT_PUBLIC_ se
 *     publica en el bundle y cualquiera puede enviar notificaciones en nombre
 *     de la app.
 *
 *  3) Desplegar la función:
 *
 *       supabase functions deploy avisar-revelados
 *
 *  4) El barrido. Necesita pg_cron y pg_net activados en Database → Extensions.
 *     La clave de servicio va en Vault y NO escrita dentro del cron:
 *
 *       select vault.create_secret('<SERVICE_ROLE_KEY>', 'service_role_key');
 *
 *       select cron.schedule(
 *         'avisar-revelados',
 *         '* * * * *',
 *         $cron$
 *         select net.http_post(
 *           url := 'https://<TU-REF>.supabase.co/functions/v1/avisar-revelados',
 *           headers := jsonb_build_object(
 *             'Content-Type', 'application/json',
 *             'Authorization', 'Bearer ' || (
 *               select decrypted_secret from vault.decrypted_secrets
 *                where name = 'service_role_key')),
 *           body := '{}'::jsonb,
 *           timeout_milliseconds := 20000
 *         );
 *         $cron$
 *       );
 *
 *     Para quitarlo:  select cron.unschedule('avisar-revelados');
 *
 *     Para ver qué ha hecho hace falta el JOIN: `cron.job_run_details` guarda
 *     el `jobid`, NO el nombre —quien tiene `jobname` es `cron.job`—, así que
 *     filtrar por nombre directamente sobre el historial da
 *     «column "jobname" does not exist».
 *
 *       select d.status, d.start_time, d.return_message
 *         from cron.job_run_details d
 *         join cron.job j on j.jobid = d.jobid
 *        where j.jobname = 'avisar-revelados'
 *        order by d.start_time desc limit 20;
 *
 *     Y para comprobar que la tarea está puesta una sola vez y activa:
 *
 *       select jobid, jobname, schedule, active from cron.job
 *        where jobname = 'avisar-revelados';
 *
 *  CÓMO COMPROBAR QUE NO AVISA DOS VECES, sin esperar a un revelado real:
 *
 *    a) Coge un carrete de pruebas ya revelado y límpiale la marca:
 *         update public.albums set revealed_notified_at = null where id = '<uuid>';
 *    b) Lanza el reparto DOS veces seguidas:
 *         select * from public.claim_reveal_notices();
 *         select * from public.claim_reveal_notices();
 *       La primera tiene que devolver el carrete; la segunda, nada.
 * ==================================================================== */
