CREATE TABLE [data].[FinalPulls]
(
    -- The pull that filled FinalExpenses and FinalAssociations, with what was
    -- checked. One row: a pull replaces it with the copy.
    [PullId]                  INT            NOT NULL IDENTITY(1, 1),
    [PulledAt]                DATETIME2(3)   NOT NULL,
    [ByName]                  NVARCHAR(200)  NULL,
    [ByEmail]                 NVARCHAR(320)  NULL,
    [FiscalYear]              INT            NOT NULL,
    -- The AssociationsAppWrites row (app database) the expenses matched.
    [AssociationsAppWriteId]  INT            NOT NULL,
    [ExpenseRows]             INT            NOT NULL,
    [AssociationRows]         INT            NOT NULL,
    [ExpenseTotal]            DECIMAL(19, 4) NOT NULL,
    [ExpenseFteTotal]         DECIMAL(19, 6) NOT NULL,
    [AssociationTotal]        DECIMAL(19, 4) NOT NULL,
    [AssociationFteTotal]     DECIMAL(19, 6) NOT NULL,
    [Under100ProjectCount]    INT            NOT NULL,
    [Under100AssociationRows] INT            NOT NULL,
    [Under100Total]           DECIMAL(19, 4) NOT NULL,
    CONSTRAINT [PK_FinalPulls] PRIMARY KEY CLUSTERED ([PullId])
);
