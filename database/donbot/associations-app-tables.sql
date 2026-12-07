/*
The Associations app (AD419 Next) tables the ad419 app writes to, as defined in
the ad419 database on CAES-DONBOT. Supplied by Rob on 2026-11-24. Update this
file if donbot changes.

Used to create stand-in tables for tests and local development. Run it in the
database that should hold them. It is never run against donbot.
*/

create table dbo.Project
(
    Accession           varchar(7),
    Project             varchar(24),
    IsInterdepartmental bit,
    isValid             bit,
    BeginDate           datetime2,
    TermDate            datetime2,
    ProjTypeCd          int,
    RegionalProjNum     int,
    OrgR                varchar(4),
    CRIS_DeptID         varchar(4),
    CSREES_ContractNo   varchar(20),
    StatusCd            varchar,
    Title               varchar(512),
    UpdateDate          datetime2,
    inv1                varchar(100),
    inv2                varchar(100),
    Inv3                varchar(100),
    inv4                varchar(100),
    inv5                varchar(100),
    inv6                varchar(100),
    inv7                varchar(100),
    Is204               bit,
    idProject           int not null
)
go
create index [NonClusteredIndex-20160813-191846] on dbo.Project (isValid, OrgR, StatusCd)
go

create table dbo.ProjXOrgR
(
    Accession char(7) not null,
    OrgR      char(4) not null,
    constraint PK_ProjXOrgR primary key (Accession, OrgR)
)
go

create table dbo.AllAE_Expenses
(
    ExpenseID                        int not null,
    DataSource                       varchar(50),
    OrgR                             char(4),
    Entity                           int not null,
    Project                          varchar(10),
    Project_Description              varchar(255),
    Activity                         varchar(6),
    Activity_Description             varchar(255),
    PI_Name                          nvarchar(50),
    Financial_Department             varchar(7),
    Financial_Department_Description varchar(255),
    Fund                             varchar(5),
    EID                              varchar(10),
    Employee_Name                    nvarchar(60),
    TitleCd                          varchar(4),
    Title_Code_Name                  nvarchar(50),
    Exp_SFN                          char(3),
    Expenses                         decimal(16, 2),
    FTE_SFN                          char(3),
    FTE                              decimal(16, 4),
    isAssociated                     tinyint,
    isAssociable                     tinyint,
    isNonEmpExp                      int,
    Sub_Exp_SFN                      varchar(4),
    Staff_Grp_Cd                     varchar(16)
)
go

create table dbo.Associations
(
    ExpenseID int         not null,
    OrgR      char(4)     not null,
    Accession varchar(50) not null,
    Expenses  float,
    FTE       float,
    constraint PK_Associations primary key (ExpenseID, OrgR, Accession)
)
go
create index Associations_ExpenseId_NCLNDX on dbo.Associations (ExpenseID)
go

create table dbo.OrgR_x_FinancialDepartment
(
    Entity                int,
    Org                   varchar(4),
    Org1                  varchar(4),
    OrgR                  varchar(4),
    FiscalYear            float,
    AEFinancialdepartment varchar(7)
)
go

create table dbo.CurrentFiscalYear
(
    FiscalYear int not null
)
go
create clustered index CurrentFiscalYear_Year_Desc_CLINDX on dbo.CurrentFiscalYear (FiscalYear desc)
go

INSERT INTO dbo.CurrentFiscalYear (FiscalYear) VALUES (2025);
go
