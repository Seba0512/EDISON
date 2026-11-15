-- Obligatorio 3. Aplicar después de 002_numeracion_comprobantes.sql y ANTES de iniciar el servidor
-- actualizado. Es repetible: solo agrega lo que falte.
USE edison;

-- Precio del modelo al momento de reservar (SP1): los cambios de precio posteriores no lo afectan.
SET @edison_ddl = IF(
    (SELECT COUNT(*) FROM information_schema.columns
     WHERE table_schema = DATABASE() AND table_name = 'reservas' AND column_name = 'precio_reserva') = 0,
    'ALTER TABLE reservas ADD COLUMN precio_reserva DECIMAL(12, 2) NULL',
    'DO 0');
PREPARE edison_migracion FROM @edison_ddl;
EXECUTE edison_migracion;
DEALLOCATE PREPARE edison_migracion;

-- Pago registrado y todavía sin resolver: mientras exista, la reserva no se puede cancelar.
SET @edison_ddl = IF(
    (SELECT COUNT(*) FROM information_schema.columns
     WHERE table_schema = DATABASE() AND table_name = 'reservas' AND column_name = 'id_pago_en_curso') = 0,
    'ALTER TABLE reservas ADD COLUMN id_pago_en_curso CHAR(36) NULL',
    'DO 0');
PREPARE edison_migracion FROM @edison_ddl;
EXECUTE edison_migracion;
DEALLOCATE PREPARE edison_migracion;

-- Las reservas anteriores no guardaron su precio. Supuesto: el aprobado si lo hay; si no, el precio
-- actual del modelo. Una pendiente no puede tener el modelo dado de baja, así que el 0 no se usa.
UPDATE reservas r LEFT JOIN modelos m ON m.id = r.modelo_id
SET r.precio_reserva = COALESCE(r.precio_aprobado, m.precio, 0)
WHERE r.precio_reserva IS NULL;

ALTER TABLE reservas MODIFY COLUMN precio_reserva DECIMAL(12, 2) NOT NULL;

-- Una reserva pagada. Las dos UNIQUE son la barrera de la base para SP3: un pago genera una sola
-- venta y una reserva se vende una sola vez, aunque la notificación llegue repetida.
CREATE TABLE IF NOT EXISTS ventas (
    id            CHAR(36) NOT NULL,
    id_reserva    CHAR(36) NOT NULL,
    id_pago       CHAR(36) NOT NULL,
    usuario       VARCHAR(20) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_as_ci NOT NULL,
    nombre_modelo VARCHAR(60) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_as_ci NOT NULL,
    importe       DECIMAL(12, 2) NOT NULL,
    fecha         DATETIME NOT NULL,
    PRIMARY KEY (id),
    UNIQUE KEY uq_ventas_pago (id_pago),
    UNIQUE KEY uq_ventas_reserva (id_reserva),
    CONSTRAINT fk_ventas_reserva FOREIGN KEY (id_reserva) REFERENCES reservas (id),
    CONSTRAINT fk_ventas_usuario FOREIGN KEY (usuario) REFERENCES usuarios (nombre)
) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci;

-- Outbox: el evento se guarda en la misma transacción que el cambio y un publicador lo manda a
-- RabbitMQ después. Si el broker está caído, el evento espera acá en lugar de perderse (SP2).
CREATE TABLE IF NOT EXISTS eventos_salientes (
    id          CHAR(36) NOT NULL,
    routing_key VARCHAR(60) NOT NULL,
    cuerpo      JSON NOT NULL,
    creado      DATETIME(3) NOT NULL,
    publicado   DATETIME(3) NULL,
    intentos    INT NOT NULL DEFAULT 0,
    PRIMARY KEY (id),
    KEY ix_eventos_pendientes (publicado, creado)
) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci;
