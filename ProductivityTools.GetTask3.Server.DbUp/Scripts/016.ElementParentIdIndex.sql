SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
GO

IF NOT EXISTS (
    SELECT 1
    FROM sys.indexes
    WHERE name = 'IX_Element_ParentId_Status'
      AND object_id = OBJECT_ID('gt.Element')
)
BEGIN
    CREATE NONCLUSTERED INDEX [IX_Element_ParentId_Status]
        ON [gt].[Element]([ParentId], [Status])
        INCLUDE ([Name], [Type], [InboxName], [Created], [Initialization], [Started], [Finished])
        WHERE [Status] <> 40;
END
GO
