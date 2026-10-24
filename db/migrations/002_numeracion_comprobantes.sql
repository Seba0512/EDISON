-- Aplicar después de 001_datos_de_aprobacion.sql y ANTES de iniciar el servidor actualizado.
-- Es repetible. No renombra archivos ni inventa snapshots históricos de aprobación.
USE edison;

SET @edison_ddl = IF(
    (SELECT COUNT(*) FROM information_schema.columns
     WHERE table_schema = DATABASE() AND table_name = 'reservas' AND column_name = 'numero_comprobante') = 0,
    'ALTER TABLE reservas ADD COLUMN numero_comprobante BIGINT NULL',
    'DO 0');
PREPARE edison_migracion FROM @edison_ddl;
EXECUTE edison_migracion;
DEALLOCATE PREPARE edison_migracion;

-- Igual criterio que usuarios/modelos: se ignoran mayúsculas, pero se distinguen las tildes.
ALTER TABLE reservas MODIFY COLUMN nombre_modelo
    VARCHAR(60) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_as_ci NOT NULL;

SET @edison_ddl = IF(
    (SELECT COUNT(*) FROM information_schema.statistics
     WHERE table_schema = DATABASE() AND table_name = 'reservas' AND index_name = 'uq_reservas_comprobante') = 0,
    'ALTER TABLE reservas ADD UNIQUE KEY uq_reservas_comprobante (usuario, nombre_modelo, numero_comprobante)',
    'DO 0');
PREPARE edison_migracion FROM @edison_ddl;
EXECUTE edison_migracion;
DEALLOCATE PREPARE edison_migracion;

CREATE TABLE IF NOT EXISTS secuencias_comprobantes (
    usuario         VARCHAR(20) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_as_ci NOT NULL,
    nombre_modelo   VARCHAR(60) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_as_ci NOT NULL,
    ultimo_numero   BIGINT NOT NULL,
    PRIMARY KEY (usuario, nombre_modelo),
    CONSTRAINT fk_secuencias_usuario FOREIGN KEY (usuario) REFERENCES usuarios (nombre)
) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci;

-- Las aprobaciones anteriores, incluidas las canceladas, reservan su lugar en la secuencia.
-- Conservan numero_comprobante NULL y su archivo GUID: ni se renombran ni se duplican.
-- Las canceladas sin snapshot no permiten saber si se aprobaron; no se inventa esa historia.
INSERT INTO secuencias_comprobantes (usuario, nombre_modelo, ultimo_numero)
SELECT usuario, nombre_modelo, GREATEST(COUNT(*), COALESCE(MAX(numero_comprobante), 0))
FROM reservas
WHERE precio_aprobado > 0 AND fecha_aprobacion IS NOT NULL
GROUP BY usuario, nombre_modelo
ON DUPLICATE KEY UPDATE ultimo_numero = GREATEST(ultimo_numero, VALUES(ultimo_numero));
