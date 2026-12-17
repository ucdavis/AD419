CREATE TABLE [data].[FinalAssociations]
(
    -- Every association for the final report, as of the last pull: the
    -- Associations app's Associations rows (Source AssociationsApp) and the
    -- rows this app adds for expenses on projects under $100, which are not in
    -- the Associations app (Source Under100). ExpenseID is the Associations
    -- app's, matching FinalExpenses. Replaced whole on every pull.
    [ExpenseID] INT          NOT NULL,
    [OrgR]      CHAR(4)      NOT NULL,
    [Accession] VARCHAR(50)  NOT NULL,
    [Expenses]  FLOAT        NULL,
    [FTE]       FLOAT        NULL,
    [Source]    NVARCHAR(20) NOT NULL,
    CONSTRAINT [PK_FinalAssociations] PRIMARY KEY CLUSTERED ([ExpenseID], [OrgR], [Accession]),
    CONSTRAINT [CK_FinalAssociations_Source] CHECK ([Source] IN (N'AssociationsApp', N'Under100'))
);
