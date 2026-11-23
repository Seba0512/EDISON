-- Datos de prueba del Obligatorio 3: 3 usuarios, 5 modelos y reservas en todos los estados, con sus
-- ventas, pagos e historial. Se carga a mano sobre una base recién creada (db/Cargar-Datos-De-Prueba.ps1),
-- como root, porque escribe en dos bases: edison (servidor principal) y pagos (servidor de pagos).
--
-- La base de estadísticas no se toca: los hechos cargados se dejan también como eventos pendientes
-- en la outbox (eventos_salientes) y el servidor principal los publica en RabbitMQ. Así las
-- estadísticas, los comprobantes de venta y el catálogo web se ponen al día por el mismo camino que
-- en la operación normal.
--
-- No es repetible a propósito: todo va en una transacción y el primer INSERT falla si los usuarios
-- ya existen, así una segunda carga no duplica nada. Para volver a cargar: `docker compose down -v`.
--
-- Después de cargar hay que reiniciar el servidor principal (`docker compose restart servidor`): al
-- arrancar programa la reserva pendiente y genera los comprobantes de las reservas aprobadas.
--
-- Usuarios (clave de los tres: clave123, la misma del environment de Postman):
--   juan   comprador principal: 2 confirmadas para pagar, 1 vendida, 1 cancelada y un pago rechazado
--   ana    creadora de Aurora, Boreal y Cumbre; 1 confirmada, 1 vendida y 1 rechazada
--   sofia  creadora de Delta y Estela; 1 pendiente (se confirma sola al vencer PLAZO_RESERVA_SEGUNDOS)
--
-- Modelos (stock / disponibles al terminar la carga):
--   Edison Aurora  32000  5 / 3
--   Edison Boreal  48500  3 / 1   (se reservó a 46000: las reservas hechas conservan ese precio)
--   Edison Cumbre  61000  2 / 2   (pasa a 1 cuando se confirma la pendiente de sofia)
--   Edison Delta   27900  1 / 0   (agotado)
--   Edison Estela  39900  4 / 4   (sin reservas: se puede modificar o dar de baja)

SET NAMES utf8mb4;
SET @ahora = UTC_TIMESTAMP();

START TRANSACTION;

-- ---------------------------------------------------------------------------------------------
-- Base edison (servidor principal)
-- ---------------------------------------------------------------------------------------------
USE edison;

-- El resumen es SHA-256(salt + clave), igual que Credencial en el dominio.
INSERT INTO usuarios (nombre, salt, resumen) VALUES
    ('juan',  UNHEX('6a75616e2d73616c742d6f62332d3031'),
              UNHEX(SHA2(CONCAT(UNHEX('6a75616e2d73616c742d6f62332d3031'), 'clave123'), 256))),
    ('ana',   UNHEX('616e612d2d73616c742d6f62332d3032'),
              UNHEX(SHA2(CONCAT(UNHEX('616e612d2d73616c742d6f62332d3032'), 'clave123'), 256))),
    ('sofia', UNHEX('736f6669612d616c742d6f62332d3033'),
              UNHEX(SHA2(CONCAT(UNHEX('736f6669612d616c742d6f62332d3033'), 'clave123'), 256)));

INSERT INTO modelos (nombre, descripcion, precio, fecha_entrega, stock, imagen, creador) VALUES
    ('Edison Aurora', 'Sedán eléctrico urbano, 420 km de autonomía',       32000, CURDATE() + INTERVAL 45 DAY, 5, '', 'ana'),
    ('Edison Boreal', 'SUV familiar de siete plazas con tracción integral', 48500, CURDATE() + INTERVAL 60 DAY, 3, '', 'ana'),
    ('Edison Cumbre', 'Pickup doble cabina para trabajo pesado',            61000, CURDATE() + INTERVAL 90 DAY, 2, '', 'ana'),
    ('Edison Delta',  'Compacto de ciudad, edición limitada',               27900, CURDATE() + INTERVAL 30 DAY, 1, '', 'sofia'),
    ('Edison Estela', 'Coupé deportivo de dos puertas',                     39900, CURDATE() + INTERVAL 75 DAY, 4, '', 'sofia');

SET @aurora = (SELECT id FROM modelos WHERE nombre = 'Edison Aurora');
SET @boreal = (SELECT id FROM modelos WHERE nombre = 'Edison Boreal');
SET @cumbre = (SELECT id FROM modelos WHERE nombre = 'Edison Cumbre');
SET @delta  = (SELECT id FROM modelos WHERE nombre = 'Edison Delta');

-- Momentos de la historia, todos relativos a la carga para que las fechas se vean recientes.
SET @alta_modelos       = @ahora - INTERVAL 6 DAY;
SET @reserva_delta_juan = @ahora - INTERVAL 5 DAY;
SET @reserva_delta_ana  = @ahora - INTERVAL 5 DAY + INTERVAL 1 HOUR;
SET @reserva_aurora     = @ahora - INTERVAL 4 DAY;
SET @reserva_cumbre     = @ahora - INTERVAL 4 DAY + INTERVAL 2 HOUR;
SET @cancela_cumbre     = @ahora - INTERVAL 3 DAY;
SET @reserva_boreal_ana = @ahora - INTERVAL 3 DAY + INTERVAL 1 HOUR;
SET @reserva_boreal     = @ahora - INTERVAL 3 DAY + INTERVAL 2 HOUR;
SET @pago_delta         = @ahora - INTERVAL 2 DAY;
SET @pago_boreal_ana    = @ahora - INTERVAL 1 DAY;
SET @pago_rechazado     = @ahora - INTERVAL 1 DAY + INTERVAL 1 HOUR;
SET @reserva_aurora_ana = @ahora - INTERVAL 1 DAY + INTERVAL 2 HOUR;
-- Cada reserva se resolvió 30 segundos después de pedirse y cada pago, 5 segundos después de registrarse.
SET @plazo = 30;
SET @demora_pago = 5;

SET @r_juan_aurora = 'a0000000-0000-4000-8000-000000000001';
SET @r_juan_boreal = 'a0000000-0000-4000-8000-000000000002';
SET @r_juan_delta  = 'a0000000-0000-4000-8000-000000000003';
SET @r_juan_cumbre = 'a0000000-0000-4000-8000-000000000004';
SET @r_ana_delta   = 'a0000000-0000-4000-8000-000000000005';
SET @r_ana_aurora  = 'a0000000-0000-4000-8000-000000000006';
SET @r_sofia_cumbre = 'a0000000-0000-4000-8000-000000000007';
SET @r_ana_boreal  = 'a0000000-0000-4000-8000-000000000008';
SET @p_juan_delta  = 'b0000000-0000-4000-8000-000000000001';
SET @p_ana_boreal  = 'b0000000-0000-4000-8000-000000000002';
SET @p_juan_boreal = 'b0000000-0000-4000-8000-000000000003';
SET @v_juan_delta  = 'c0000000-0000-4000-8000-000000000001';
SET @v_ana_boreal  = 'c0000000-0000-4000-8000-000000000002';

-- Una reserva en cada estado. Las aprobadas guardan precio, fecha y número de comprobante aunque
-- después se cancelen o se vendan. Las dos de Boreal conservan los 46000 de cuando se pidieron (SP1).
INSERT INTO reservas (id, usuario, modelo_id, nombre_modelo, estado, fecha_creacion, ultima_actualizacion,
                      precio_aprobado, fecha_aprobacion, numero_comprobante, precio_reserva, id_pago_en_curso) VALUES
    (@r_juan_aurora, 'juan', @aurora, 'Edison Aurora', 'Confirmada',
        @reserva_aurora, @reserva_aurora + INTERVAL @plazo SECOND,
        32000, @reserva_aurora + INTERVAL @plazo SECOND, 1, 32000, NULL),
    (@r_juan_boreal, 'juan', @boreal, 'Edison Boreal', 'Confirmada',
        @reserva_boreal, @reserva_boreal + INTERVAL @plazo SECOND,
        46000, @reserva_boreal + INTERVAL @plazo SECOND, 1, 46000, NULL),
    (@r_juan_delta, 'juan', @delta, 'Edison Delta', 'Vendida',
        @reserva_delta_juan, @pago_delta + INTERVAL @demora_pago SECOND,
        27900, @reserva_delta_juan + INTERVAL @plazo SECOND, 1, 27900, NULL),
    (@r_juan_cumbre, 'juan', @cumbre, 'Edison Cumbre', 'Cancelada',
        @reserva_cumbre, @cancela_cumbre,
        61000, @reserva_cumbre + INTERVAL @plazo SECOND, 1, 61000, NULL),
    (@r_ana_delta, 'ana', @delta, 'Edison Delta', 'Rechazada',
        @reserva_delta_ana, @reserva_delta_ana + INTERVAL @plazo SECOND,
        NULL, NULL, NULL, 27900, NULL),
    (@r_ana_aurora, 'ana', @aurora, 'Edison Aurora', 'Confirmada',
        @reserva_aurora_ana, @reserva_aurora_ana + INTERVAL @plazo SECOND,
        32000, @reserva_aurora_ana + INTERVAL @plazo SECOND, 1, 32000, NULL),
    (@r_sofia_cumbre, 'sofia', @cumbre, 'Edison Cumbre', 'Pendiente',
        @ahora, @ahora,
        NULL, NULL, NULL, 61000, NULL),
    (@r_ana_boreal, 'ana', @boreal, 'Edison Boreal', 'Vendida',
        @reserva_boreal_ana, @pago_boreal_ana + INTERVAL @demora_pago SECOND,
        46000, @reserva_boreal_ana + INTERVAL @plazo SECOND, 1, 46000, NULL);

INSERT INTO secuencias_comprobantes (usuario, nombre_modelo, ultimo_numero) VALUES
    ('juan', 'Edison Aurora', 1),
    ('juan', 'Edison Boreal', 1),
    ('juan', 'Edison Delta', 1),
    ('juan', 'Edison Cumbre', 1),
    ('ana', 'Edison Aurora', 1),
    ('ana', 'Edison Boreal', 1);

INSERT INTO ventas (id, id_reserva, id_pago, usuario, nombre_modelo, importe, fecha) VALUES
    (@v_juan_delta, @r_juan_delta, @p_juan_delta, 'juan', 'Edison Delta', 27900,
        @pago_delta + INTERVAL @demora_pago SECOND),
    (@v_ana_boreal, @r_ana_boreal, @p_ana_boreal, 'ana', 'Edison Boreal', 46000,
        @pago_boreal_ana + INTERVAL @demora_pago SECOND);

-- Historial de cada usuario, con los mismos textos que escribe el servidor.
INSERT INTO actividades (usuario, tipo, detalle, fecha_hora) VALUES
    ('ana',   'ModeloCreado',     'Creó el modelo Edison Aurora',            @alta_modelos),
    ('ana',   'ModeloCreado',     'Creó el modelo Edison Boreal',            @alta_modelos + INTERVAL 5 MINUTE),
    ('ana',   'ModeloCreado',     'Creó el modelo Edison Cumbre',            @alta_modelos + INTERVAL 10 MINUTE),
    ('sofia', 'ModeloCreado',     'Creó el modelo Edison Delta',             @alta_modelos + INTERVAL 15 MINUTE),
    ('sofia', 'ModeloCreado',     'Creó el modelo Edison Estela',            @alta_modelos + INTERVAL 20 MINUTE),
    ('juan',  'ReservaCreada',    'Solicitó una reserva de Edison Delta',    @reserva_delta_juan),
    ('juan',  'Compra',           'Se confirmó su reserva de Edison Delta',  @reserva_delta_juan + INTERVAL @plazo SECOND),
    ('ana',   'ReservaCreada',    'Solicitó una reserva de Edison Delta',    @reserva_delta_ana),
    ('juan',  'ReservaCreada',    'Solicitó una reserva de Edison Aurora',   @reserva_aurora),
    ('juan',  'Compra',           'Se confirmó su reserva de Edison Aurora', @reserva_aurora + INTERVAL @plazo SECOND),
    ('juan',  'ReservaCreada',    'Solicitó una reserva de Edison Cumbre',   @reserva_cumbre),
    ('juan',  'Compra',           'Se confirmó su reserva de Edison Cumbre', @reserva_cumbre + INTERVAL @plazo SECOND),
    ('juan',  'ReservaCancelada', 'Canceló su reserva de Edison Cumbre',     @cancela_cumbre),
    ('ana',   'ReservaCreada',    'Solicitó una reserva de Edison Boreal',   @reserva_boreal_ana),
    ('ana',   'Compra',           'Se confirmó su reserva de Edison Boreal', @reserva_boreal_ana + INTERVAL @plazo SECOND),
    ('juan',  'ReservaCreada',    'Solicitó una reserva de Edison Boreal',   @reserva_boreal),
    ('juan',  'Compra',           'Se confirmó su reserva de Edison Boreal', @reserva_boreal + INTERVAL @plazo SECOND),
    ('juan',  'VentaPagada',      'Pagó su reserva de Edison Delta',         @pago_delta + INTERVAL @demora_pago SECOND),
    ('ana',   'VentaPagada',      'Pagó su reserva de Edison Boreal',        @pago_boreal_ana + INTERVAL @demora_pago SECOND),
    ('ana',   'ReservaCreada',    'Solicitó una reserva de Edison Aurora',   @reserva_aurora_ana),
    ('ana',   'Compra',           'Se confirmó su reserva de Edison Aurora', @reserva_aurora_ana + INTERVAL @plazo SECOND),
    ('sofia', 'ReservaCreada',    'Solicitó una reserva de Edison Cumbre',   @ahora);

-- Outbox: los mismos hechos como eventos sin publicar, en el formato del contrato (JSON camelCase,
-- fechas en UTC). El publicador los manda en orden de `creado`: primero la foto de cada modelo y
-- después las confirmaciones, la cancelación y las ventas.
SET @formato_fecha = '%Y-%m-%dT%H:%i:%sZ';

INSERT INTO eventos_salientes (id, routing_key, cuerpo, creado) VALUES
    ('e0000000-0000-4000-8000-000000000001', 'modelo.actualizado',
        JSON_OBJECT('modelo', 'Edison Aurora', 'precio', 32000, 'stockTotal', 5, 'disponibles', 3,
            'fecha', DATE_FORMAT(@ahora, @formato_fecha)),
        @alta_modelos),
    ('e0000000-0000-4000-8000-000000000002', 'modelo.actualizado',
        JSON_OBJECT('modelo', 'Edison Boreal', 'precio', 48500, 'stockTotal', 3, 'disponibles', 1,
            'fecha', DATE_FORMAT(@ahora, @formato_fecha)),
        @alta_modelos + INTERVAL 5 MINUTE),
    ('e0000000-0000-4000-8000-000000000003', 'modelo.actualizado',
        JSON_OBJECT('modelo', 'Edison Cumbre', 'precio', 61000, 'stockTotal', 2, 'disponibles', 2,
            'fecha', DATE_FORMAT(@ahora, @formato_fecha)),
        @alta_modelos + INTERVAL 10 MINUTE),
    ('e0000000-0000-4000-8000-000000000004', 'modelo.actualizado',
        JSON_OBJECT('modelo', 'Edison Delta', 'precio', 27900, 'stockTotal', 1, 'disponibles', 0,
            'fecha', DATE_FORMAT(@ahora, @formato_fecha)),
        @alta_modelos + INTERVAL 15 MINUTE),
    ('e0000000-0000-4000-8000-000000000005', 'modelo.actualizado',
        JSON_OBJECT('modelo', 'Edison Estela', 'precio', 39900, 'stockTotal', 4, 'disponibles', 4,
            'fecha', DATE_FORMAT(@ahora, @formato_fecha)),
        @alta_modelos + INTERVAL 20 MINUTE),
    ('e0000000-0000-4000-8000-000000000011', 'reserva.confirmada',
        JSON_OBJECT('idReserva', @r_juan_delta, 'usuario', 'juan', 'modelo', 'Edison Delta', 'precioReservado', 27900,
            'fecha', DATE_FORMAT(@reserva_delta_juan + INTERVAL @plazo SECOND, @formato_fecha)),
        @reserva_delta_juan + INTERVAL @plazo SECOND),
    ('e0000000-0000-4000-8000-000000000012', 'reserva.confirmada',
        JSON_OBJECT('idReserva', @r_juan_aurora, 'usuario', 'juan', 'modelo', 'Edison Aurora', 'precioReservado', 32000,
            'fecha', DATE_FORMAT(@reserva_aurora + INTERVAL @plazo SECOND, @formato_fecha)),
        @reserva_aurora + INTERVAL @plazo SECOND),
    ('e0000000-0000-4000-8000-000000000013', 'reserva.confirmada',
        JSON_OBJECT('idReserva', @r_juan_cumbre, 'usuario', 'juan', 'modelo', 'Edison Cumbre', 'precioReservado', 61000,
            'fecha', DATE_FORMAT(@reserva_cumbre + INTERVAL @plazo SECOND, @formato_fecha)),
        @reserva_cumbre + INTERVAL @plazo SECOND),
    ('e0000000-0000-4000-8000-000000000014', 'reserva.cancelada',
        JSON_OBJECT('idReserva', @r_juan_cumbre, 'usuario', 'juan', 'modelo', 'Edison Cumbre', 'estabaConfirmada', TRUE,
            'fecha', DATE_FORMAT(@cancela_cumbre, @formato_fecha)),
        @cancela_cumbre),
    ('e0000000-0000-4000-8000-000000000015', 'reserva.confirmada',
        JSON_OBJECT('idReserva', @r_ana_boreal, 'usuario', 'ana', 'modelo', 'Edison Boreal', 'precioReservado', 46000,
            'fecha', DATE_FORMAT(@reserva_boreal_ana + INTERVAL @plazo SECOND, @formato_fecha)),
        @reserva_boreal_ana + INTERVAL @plazo SECOND),
    ('e0000000-0000-4000-8000-000000000016', 'reserva.confirmada',
        JSON_OBJECT('idReserva', @r_juan_boreal, 'usuario', 'juan', 'modelo', 'Edison Boreal', 'precioReservado', 46000,
            'fecha', DATE_FORMAT(@reserva_boreal + INTERVAL @plazo SECOND, @formato_fecha)),
        @reserva_boreal + INTERVAL @plazo SECOND),
    ('e0000000-0000-4000-8000-000000000017', 'venta.registrada',
        JSON_OBJECT('idVenta', @v_juan_delta, 'idReserva', @r_juan_delta, 'idPago', @p_juan_delta, 'usuario', 'juan',
            'modelo', 'Edison Delta', 'descripcionModelo', 'Compacto de ciudad, edición limitada', 'importe', 27900,
            'fecha', DATE_FORMAT(@pago_delta + INTERVAL @demora_pago SECOND, @formato_fecha), 'urlWebhook', NULL),
        @pago_delta + INTERVAL @demora_pago SECOND),
    ('e0000000-0000-4000-8000-000000000018', 'venta.registrada',
        JSON_OBJECT('idVenta', @v_ana_boreal, 'idReserva', @r_ana_boreal, 'idPago', @p_ana_boreal, 'usuario', 'ana',
            'modelo', 'Edison Boreal', 'descripcionModelo', 'SUV familiar de siete plazas con tracción integral',
            'importe', 46000,
            'fecha', DATE_FORMAT(@pago_boreal_ana + INTERVAL @demora_pago SECOND, @formato_fecha), 'urlWebhook', NULL),
        @pago_boreal_ana + INTERVAL @demora_pago SECOND),
    ('e0000000-0000-4000-8000-000000000019', 'reserva.confirmada',
        JSON_OBJECT('idReserva', @r_ana_aurora, 'usuario', 'ana', 'modelo', 'Edison Aurora', 'precioReservado', 32000,
            'fecha', DATE_FORMAT(@reserva_aurora_ana + INTERVAL @plazo SECOND, @formato_fecha)),
        @reserva_aurora_ana + INTERVAL @plazo SECOND);

-- ---------------------------------------------------------------------------------------------
-- Base pagos (servidor de gestión de pagos)
-- ---------------------------------------------------------------------------------------------
USE pagos;

-- Los dos pagos acreditados de las reservas vendidas y un rechazo (tarjeta terminada en 0000) sobre
-- una reserva que sigue confirmada: se puede volver a pagar.
INSERT INTO pagos (id, id_reserva, usuario, modelo, importe, tarjeta_ultimos4, estado, motivo_rechazo,
                   url_webhook, creado, procesado) VALUES
    (@p_juan_delta, @r_juan_delta, 'juan', 'Edison Delta', 27900, '1111', 'Acreditado', NULL,
        NULL, @pago_delta, @pago_delta + INTERVAL @demora_pago SECOND),
    (@p_ana_boreal, @r_ana_boreal, 'ana', 'Edison Boreal', 46000, '4242', 'Acreditado', NULL,
        NULL, @pago_boreal_ana, @pago_boreal_ana + INTERVAL @demora_pago SECOND),
    (@p_juan_boreal, @r_juan_boreal, 'juan', 'Edison Boreal', 46000, '0000', 'Rechazado', 'Fondos insuficientes',
        NULL, @pago_rechazado, @pago_rechazado + INTERVAL @demora_pago SECOND);

-- El aviso de cada pago acreditado ya fue entregado al servidor principal. Reenviarlo a mano
-- (POST /api/pagos/{id}/notificaciones) devuelve la misma venta con nueva:false (SP3).
INSERT INTO notificaciones_pendientes (id_pago, intentos, proximo_envio, enviado, ultimo_error) VALUES
    (@p_juan_delta, 1, NULL, @pago_delta + INTERVAL @demora_pago + 1 SECOND, NULL),
    (@p_ana_boreal, 1, NULL, @pago_boreal_ana + INTERVAL @demora_pago + 1 SECOND, NULL);

COMMIT;
