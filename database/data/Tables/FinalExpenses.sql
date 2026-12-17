CREATE TABLE [data].[FinalExpenses]
(
    -- The Associations app's AllAE_Expenses as it was when Manual
    -- Associations was completed, for the final report. Same column names
    -- and types as donbot (database/donbot/associations-app-tables.sql).
    -- Replaced whole on every pull (AssociationsAppPuller); FinalPulls says
    -- when.
    [ExpenseID]                        INT            NOT NULL,
    [DataSource]                       VARCHAR(50)    NULL,
    [OrgR]                             CHAR(4)        NULL,
    [Entity]                           INT            NOT NULL,
    [Project]                          VARCHAR(10)    NULL,
    [Project_Description]              VARCHAR(255)   NULL,
    [Activity]                         VARCHAR(6)     NULL,
    [Activity_Description]             VARCHAR(255)   NULL,
    [PI_Name]                          NVARCHAR(50)   NULL,
    [Financial_Department]             VARCHAR(7)     NULL,
    [Financial_Department_Description] VARCHAR(255)   NULL,
    [Fund]                             VARCHAR(5)     NULL,
    [EID]                              VARCHAR(10)    NULL,
    [Employee_Name]                    NVARCHAR(60)   NULL,
    [TitleCd]                          VARCHAR(4)     NULL,
    [Title_Code_Name]                  NVARCHAR(50)   NULL,
    [Exp_SFN]                          CHAR(3)        NULL,
    [Expenses]                         DECIMAL(16, 2) NULL,
    [FTE_SFN]                          CHAR(3)        NULL,
    [FTE]                              DECIMAL(16, 4) NULL,
    [isAssociated]                     TINYINT        NULL,
    [isAssociable]                     TINYINT        NULL,
    [isNonEmpExp]                      INT            NULL,
    [Sub_Exp_SFN]                      VARCHAR(4)     NULL,
    [Staff_Grp_Cd]                     VARCHAR(16)    NULL,
    CONSTRAINT [PK_FinalExpenses] PRIMARY KEY CLUSTERED ([ExpenseID])
);
