UPDATE [gt].[Element]
SET [Name] = ''
WHERE [Name] IS NULL;
GO

ALTER TABLE [gt].[Element]
ALTER COLUMN [Name] NVARCHAR(250) NOT NULL;
GO

ALTER TABLE [gt].[Element]
ALTER COLUMN [Details] NVARCHAR(MAX) NULL;
GO

IF COL_LENGTH('gt.Element', 'ExternalId') IS NULL
BEGIN
    ALTER TABLE [gt].[Element]
    ADD [ExternalId] NVARCHAR(128) NULL;
END
GO

IF COL_LENGTH('gt.Element', 'SourceUrl') IS NULL
BEGIN
    ALTER TABLE [gt].[Element]
    ADD [SourceUrl] NVARCHAR(500) NULL;
END
GO

SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
GO

IF NOT EXISTS (
    SELECT 1
    FROM sys.indexes
    WHERE name = 'UX_Element_ExternalId'
      AND object_id = OBJECT_ID('gt.Element')
)
BEGIN
    CREATE UNIQUE INDEX [UX_Element_ExternalId]
        ON [gt].[Element]([ExternalId])
        WHERE [ExternalId] IS NOT NULL;
END
GO
