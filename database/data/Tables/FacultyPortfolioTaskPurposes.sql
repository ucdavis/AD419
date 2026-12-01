-- The purpose of each project task, from the Faculty and Department Portfolio
-- Report (ae_dwh.ucd_faculty_rpt_t in the AE datamart). Purpose is a task
-- attribute there: one project can have tasks on different purposes, so the
-- key is project and task. The UCPath import uses this to correct payroll
-- that UCPath sends on the wrong purpose.
--
-- Sponsored projects are absent. The report carries no purpose for them (it
-- derives from award attributes), and rows with a blank purpose are not
-- imported.
CREATE TABLE [data].[FacultyPortfolioTaskPurposes]
(
    [Project]  NVARCHAR(50) NOT NULL,
    [Task]     NVARCHAR(50) NOT NULL,
    [Purpose]  NVARCHAR(50) NOT NULL,
    [LoadedAt] DATETIME2(3) NULL CONSTRAINT [DF_FacultyPortfolioTaskPurposes_LoadedAt] DEFAULT (SYSUTCDATETIME()),
    CONSTRAINT [PK_FacultyPortfolioTaskPurposes] PRIMARY KEY CLUSTERED ([Project], [Task])
);
