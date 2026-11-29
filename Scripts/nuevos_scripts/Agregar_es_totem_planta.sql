-- =============================================================================
-- Agrega la columna es_totem a sl_planta (comedores): marca el comedor cuyo menú
-- se muestra en la pantalla del tótem. Solo puede haber un comedor tótem
-- (índice único filtrado).
-- Ejecutar en la base ya creada ANTES de publicar la versión de la API que la usa.
-- =============================================================================

SET NOCOUNT ON;
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;

IF COL_LENGTH('dbo.sl_planta', 'es_totem') IS NULL
BEGIN
    ALTER TABLE dbo.sl_planta ADD es_totem BIT NOT NULL CONSTRAINT DF_sl_planta_es_totem DEFAULT 0;
    PRINT 'sl_planta: columna es_totem agregada.';
END
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'UX_sl_planta_es_totem' AND object_id = OBJECT_ID('dbo.sl_planta'))
BEGIN
    CREATE UNIQUE INDEX UX_sl_planta_es_totem ON dbo.sl_planta (es_totem) WHERE es_totem = 1;
    PRINT 'sl_planta: índice único UX_sl_planta_es_totem creado.';
END
GO

PRINT 'Script finalizado.';
