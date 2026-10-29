-- Aplicar en la base existente ANTES de iniciar el servidor actualizado.
-- Puede repetirse: solo agrega las columnas que falten. No completa datos históricos.
USE edison;

SET @edison_ddl = IF(
    (SELECT COUNT(*) FROM information_schema.columns
     WHERE table_schema = DATABASE() AND table_name = 'reservas' AND column_name = 'precio_aprobado') = 0,
    'ALTER TABLE reservas ADD COLUMN precio_aprobado DECIMAL(12, 2) NULL',
    'DO 0');
PREPARE edison_migracion FROM @edison_ddl;
EXECUTE edison_migracion;
DEALLOCATE PREPARE edison_migracion;

SET @edison_ddl = IF(
    (SELECT COUNT(*) FROM information_schema.columns
     WHERE table_schema = DATABASE() AND table_name = 'reservas' AND column_name = 'fecha_aprobacion') = 0,
    'ALTER TABLE reservas ADD COLUMN fecha_aprobacion DATETIME NULL',
    'DO 0');
PREPARE edison_migracion FROM @edison_ddl;
EXECUTE edison_migracion;
DEALLOCATE PREPARE edison_migracion;
