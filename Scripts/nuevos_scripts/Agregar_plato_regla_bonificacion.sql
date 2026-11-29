-- =============================================================================
-- Agrega la condición "Plato" al motor de reglas de bonificación: permite crear
-- una regla apuntada a un producto puntual (por ejemplo, para excluirlo de
-- cualquier descuento con un efecto Porcentaje 0, con prioridad alta para que
-- gane sobre las reglas más genéricas).
-- OBSOLETO: reemplazado por Agregar_reglabonificacion_platos_multiple.sql. Si
-- ya existe sl_regla_bonificacion_plato no hace nada, para no volver a agregar
-- la columna plato_id cuando se ejecuta después del script que la reemplaza.
-- =============================================================================

SET NOCOUNT ON;

IF OBJECT_ID(N'dbo.sl_regla_bonificacion_plato', N'U') IS NOT NULL
BEGIN
    PRINT 'Obsoleto: ya existe sl_regla_bonificacion_plato (productos múltiples). No se modifica nada.';
END
ELSE
BEGIN
    IF NOT EXISTS (
        SELECT 1 FROM sys.columns
        WHERE object_id = OBJECT_ID(N'dbo.sl_regla_bonificacion') AND name = N'plato_id'
    )
    BEGIN
        ALTER TABLE dbo.sl_regla_bonificacion ADD plato_id INT NULL;
        PRINT 'sl_regla_bonificacion: columna plato_id agregada.';
    END

    IF NOT EXISTS (
        SELECT 1 FROM sys.foreign_keys WHERE name = N'FK_sl_regla_bonificacion_plato'
    )
    BEGIN
        -- Dinámico: plato_id puede no existir al compilar el lote
        EXEC(N'ALTER TABLE dbo.sl_regla_bonificacion
            ADD CONSTRAINT FK_sl_regla_bonificacion_plato FOREIGN KEY (plato_id) REFERENCES dbo.sl_plato(id);');
        PRINT 'sl_regla_bonificacion: FK a sl_plato agregada.';
    END
END

PRINT 'Script finalizado.';
