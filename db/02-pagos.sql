-- Base propia del servidor de gestión de pagos (SGP). Cada servicio tiene su base: el SGP no lee
-- las tablas del servidor principal, le pregunta por gRPC.
-- MySQL solo ejecuta los scripts de /docker-entrypoint-initdb.d con el volumen vacío: si la base
-- ya existía, hace falta `docker compose down -v`. Es repetible: solo crea lo que falte.
CREATE DATABASE IF NOT EXISTS pagos CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci;

-- La imagen de MySQL le da a MYSQL_USER permisos solo sobre MYSQL_DATABASE (edison). Sin este
-- GRANT el servicio no podría usar su propia base. Lo mínimo para operar: sin DDL ni DROP.
GRANT SELECT, INSERT, UPDATE, DELETE ON pagos.* TO 'edison'@'%';

USE pagos;

-- De la tarjeta solo se guardan los últimos cuatro dígitos: el número completo se valida y se
-- descarta.
-- reserva_vigente vale el id de la reserva mientras el pago está Pendiente o Acreditado, y NULL si
-- se rechazó. Su UNIQUE es una segunda barrera para SGP1 (la primera es el pago en curso que
-- guarda el servidor principal): una reserva no puede tener dos pagos vigentes ni pagarse dos
-- veces. Un rechazo libera la reserva.
CREATE TABLE IF NOT EXISTS pagos (
    id               CHAR(36) NOT NULL,
    id_reserva       CHAR(36) NOT NULL,
    usuario          VARCHAR(20) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_as_ci NOT NULL,
    modelo           VARCHAR(60) NOT NULL,
    importe          DECIMAL(12, 2) NOT NULL,
    tarjeta_ultimos4 CHAR(4) NOT NULL,
    estado           VARCHAR(12) NOT NULL,
    motivo_rechazo   VARCHAR(200) NULL,
    url_webhook      VARCHAR(500) NULL,
    creado           DATETIME(3) NOT NULL,
    procesado        DATETIME(3) NULL,
    reserva_vigente  CHAR(36) AS (IF(estado IN ('Pendiente', 'Acreditado'), id_reserva, NULL)) STORED,
    PRIMARY KEY (id),
    UNIQUE KEY uq_pagos_reserva_vigente (reserva_vigente),
    KEY ix_pagos_reserva (id_reserva, creado),
    KEY ix_pagos_usuario (usuario, creado),
    KEY ix_pagos_estado (estado),
    CONSTRAINT ck_pagos_estado CHECK (estado IN ('Pendiente', 'Acreditado', 'Rechazado')),
    CONSTRAINT ck_pagos_importe CHECK (importe > 0)
) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci;
