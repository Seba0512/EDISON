-- Base propia del servidor de gestión de pagos (SGP). Cada servicio tiene su base: el SGP no lee
-- las tablas del servidor principal, le pregunta por gRPC.
-- MySQL solo ejecuta los scripts de /docker-entrypoint-initdb.d con el volumen vacío: si la base
-- ya existía, hace falta `docker compose down -v`. Es repetible: solo crea lo que falte.
CREATE DATABASE IF NOT EXISTS pagos CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci;

-- La imagen de MySQL le da a MYSQL_USER permisos solo sobre MYSQL_DATABASE (edison). Sin este
-- GRANT el servicio no podría usar su propia base. Lo mínimo para operar: sin DDL ni DROP.
GRANT SELECT, INSERT, UPDATE, DELETE ON pagos.* TO 'edison'@'%';

USE pagos;

-- De la tarjeta solo se guardan los últimos cuatro dígitos: el número completo y el código de
-- seguridad se validan y se descartan.
-- reserva_vigente vale el id de la reserva mientras el pago está Pendiente o Acreditado, y NULL si
-- se rechazó. Su UNIQUE es la barrera de la base para SGP1: una reserva no puede tener dos pagos
-- en curso ni pagarse dos veces, aunque lleguen dos pedidos a la vez. Un rechazo libera la reserva.
CREATE TABLE IF NOT EXISTS pagos (
    id               CHAR(36) NOT NULL,
    id_reserva       CHAR(36) NOT NULL,
    comprador        VARCHAR(20) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_as_ci NOT NULL,
    importe          DECIMAL(12, 2) NOT NULL,
    tarjeta_ultimos  CHAR(4) NOT NULL,
    estado           VARCHAR(12) NOT NULL,
    motivo_rechazo   VARCHAR(200) NULL,
    fecha_registro   DATETIME(3) NOT NULL,
    fecha_resolucion DATETIME(3) NULL,
    reserva_vigente  CHAR(36) AS (IF(estado IN ('Pendiente', 'Acreditado'), id_reserva, NULL)) STORED,
    PRIMARY KEY (id),
    UNIQUE KEY uq_pagos_reserva_vigente (reserva_vigente),
    KEY ix_pagos_reserva (id_reserva, fecha_registro),
    KEY ix_pagos_comprador (comprador, fecha_registro),
    KEY ix_pagos_estado (estado),
    CONSTRAINT ck_pagos_estado CHECK (estado IN ('Pendiente', 'Acreditado', 'Rechazado')),
    CONSTRAINT ck_pagos_importe CHECK (importe > 0)
) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci;
