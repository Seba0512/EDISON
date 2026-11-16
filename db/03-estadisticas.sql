-- Base propia del servidor de estadísticas (SEC). No lee las tablas del servidor principal: arma
-- sus cifras proyectando los eventos que recibe por RabbitMQ (cola estadisticas.eventos).
-- MySQL solo ejecuta los scripts de /docker-entrypoint-initdb.d con el volumen vacío: si la base
-- ya existía, hay que aplicarlo a mano como root o hacer `docker compose down -v`. Es repetible:
-- solo crea lo que falte.
CREATE DATABASE IF NOT EXISTS estadisticas CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci;

-- La imagen de MySQL le da a MYSQL_USER permisos solo sobre MYSQL_DATABASE (edison). Sin este
-- GRANT el servicio no podría usar su propia base. Lo mínimo para operar: sin DDL ni DROP.
GRANT SELECT, INSERT, UPDATE, DELETE ON estadisticas.* TO 'edison'@'%';

USE estadisticas;

-- Cifras acumuladas por modelo (SEC1). El nombre usa la misma intercalación que en el servidor
-- principal (sin distinguir mayúsculas), así "model y" y "Model Y" son el mismo modelo.
-- reservas_confirmadas cuenta confirmaciones históricas: una cancelación posterior no la resta,
-- se cuenta aparte en reservas_canceladas. Un modelo dado de baja conserva su historia.
CREATE TABLE IF NOT EXISTS modelos (
    modelo               VARCHAR(60) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_as_ci NOT NULL,
    reservas_confirmadas INT NOT NULL DEFAULT 0,
    reservas_canceladas  INT NOT NULL DEFAULT 0,
    ventas               INT NOT NULL DEFAULT 0,
    facturado            DECIMAL(14, 2) NOT NULL DEFAULT 0,
    eliminado            BOOLEAN NOT NULL DEFAULT FALSE,
    actualizada          DATETIME(3) NOT NULL,
    PRIMARY KEY (modelo),
    CONSTRAINT ck_modelos_cifras CHECK (reservas_confirmadas >= 0 AND reservas_canceladas >= 0
        AND ventas >= 0 AND facturado >= 0)
) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci;

-- Detalle de las ventas acreditadas: permite filtrar las generales por fecha y por modelo (CA2).
CREATE TABLE IF NOT EXISTS ventas (
    id_venta CHAR(36) NOT NULL,
    modelo   VARCHAR(60) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_as_ci NOT NULL,
    importe  DECIMAL(12, 2) NOT NULL,
    fecha    DATETIME(3) NOT NULL,
    PRIMARY KEY (id_venta),
    KEY ix_ventas_fecha (fecha),
    KEY ix_ventas_modelo (modelo),
    CONSTRAINT ck_ventas_importe CHECK (importe >= 0)
) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci;

-- Idempotencia del consumidor: el id de cada evento (MessageId) se guarda en la misma transacción
-- que sus cifras. Una reentrega o una publicación repetida choca con la clave y se descarta.
CREATE TABLE IF NOT EXISTS eventos_procesados (
    id_evento CHAR(36) NOT NULL,
    procesado DATETIME(3) NOT NULL,
    PRIMARY KEY (id_evento)
) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci;
