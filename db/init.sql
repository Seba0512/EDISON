-- Inicialización de la base de Edison. Se monta en /docker-entrypoint-initdb.d/ y MySQL la ejecuta
-- una sola vez, cuando el volumen de datos está vacío.
--
-- Todo en utf8mb4 para que las tildes y la ñ se guarden bien. Las fechas y horas son DATETIME en
-- UTC: la conversión a hora local se hace solo al mostrarlas, en el cliente.
--
-- Los nombres de usuario y de modelo usan utf8mb4_0900_as_ci: no distinguen mayúsculas (igual que
-- la comparación OrdinalIgnoreCase del dominio) pero sí tildes, así "Peña" y "Pena" son distintos.

CREATE DATABASE IF NOT EXISTS edison
    CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci;

-- Con MYSQL_DATABASE=edison la imagen de MySQL crea la base antes de correr este script, con la
-- colación por defecto del servidor, y el CREATE de arriba no hace nada: acá se la fija igual.
ALTER DATABASE edison CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci;

USE edison;

CREATE TABLE IF NOT EXISTS usuarios (
    nombre  VARCHAR(20) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_as_ci NOT NULL,
    salt    VARBINARY(16) NOT NULL,
    resumen VARBINARY(32) NOT NULL,
    PRIMARY KEY (nombre)
) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci;

CREATE TABLE IF NOT EXISTS modelos (
    id            INT NOT NULL AUTO_INCREMENT,
    nombre        VARCHAR(60) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_as_ci NOT NULL,
    descripcion   VARCHAR(500) NOT NULL DEFAULT '',
    precio        DECIMAL(12, 2) NOT NULL,
    fecha_entrega DATE NOT NULL,
    stock         INT NOT NULL,
    imagen        VARCHAR(255) NOT NULL DEFAULT '',
    creador       VARCHAR(20) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_as_ci NOT NULL,
    PRIMARY KEY (id),
    UNIQUE KEY uq_modelos_nombre (nombre),
    CONSTRAINT fk_modelos_creador FOREIGN KEY (creador) REFERENCES usuarios (nombre)
) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci;

-- nombre_modelo se guarda aparte para que el listado de reservas (CR9) siga mostrando el modelo
-- después de una baja: al borrarse el modelo, modelo_id queda en NULL.
CREATE TABLE IF NOT EXISTS reservas (
    id                   CHAR(36) NOT NULL,
    usuario              VARCHAR(20) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_as_ci NOT NULL,
    modelo_id            INT NULL,
    nombre_modelo        VARCHAR(60) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_as_ci NOT NULL,
    estado               VARCHAR(12) NOT NULL,
    fecha_creacion       DATETIME NOT NULL,
    ultima_actualizacion DATETIME NOT NULL,
    -- Solo se completan al aprobar; se conservan aunque después se cancele la reserva.
    precio_aprobado      DECIMAL(12, 2) NULL,
    fecha_aprobacion     DATETIME NULL,
    numero_comprobante   BIGINT NULL,
    -- Precio del modelo al momento de reservar (SP1): los cambios de precio posteriores no lo afectan.
    precio_reserva       DECIMAL(12, 2) NOT NULL,
    -- Pago registrado y todavía sin resolver: mientras exista, la reserva no se puede cancelar.
    id_pago_en_curso     CHAR(36) NULL,
    PRIMARY KEY (id),
    UNIQUE KEY uq_reservas_comprobante (usuario, nombre_modelo, numero_comprobante),
    KEY ix_reservas_modelo_estado (modelo_id, estado),
    KEY ix_reservas_usuario (usuario),
    KEY ix_reservas_estado (estado),
    CONSTRAINT fk_reservas_usuario FOREIGN KEY (usuario) REFERENCES usuarios (nombre),
    CONSTRAINT fk_reservas_modelo FOREIGN KEY (modelo_id) REFERENCES modelos (id) ON DELETE SET NULL
) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci;

-- El nombre histórico mantiene la secuencia aunque se elimine y vuelva a crear el modelo.
CREATE TABLE IF NOT EXISTS secuencias_comprobantes (
    usuario         VARCHAR(20) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_as_ci NOT NULL,
    nombre_modelo   VARCHAR(60) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_as_ci NOT NULL,
    ultimo_numero   BIGINT NOT NULL,
    PRIMARY KEY (usuario, nombre_modelo),
    CONSTRAINT fk_secuencias_usuario FOREIGN KEY (usuario) REFERENCES usuarios (nombre)
) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci;

CREATE TABLE IF NOT EXISTS actividades (
    id         BIGINT NOT NULL AUTO_INCREMENT,
    usuario    VARCHAR(20) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_as_ci NOT NULL,
    tipo       VARCHAR(30) NOT NULL,
    detalle    VARCHAR(200) NOT NULL,
    fecha_hora DATETIME NOT NULL,
    PRIMARY KEY (id),
    KEY ix_actividades_usuario (usuario),
    CONSTRAINT fk_actividades_usuario FOREIGN KEY (usuario) REFERENCES usuarios (nombre)
) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci;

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
