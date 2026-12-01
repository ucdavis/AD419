using FluentAssertions;
using Server.Core.Import;

namespace Server.Tests.Import;

public class FacultyPortfolioImportServiceTests
{
    [Fact]
    public void BuildRemoteQuery_selects_one_trimmed_purpose_per_project_and_task()
    {
        var query = FacultyPortfolioImportService.BuildRemoteQuery();

        query.Should().Contain("FROM ae_dwh.ucd_faculty_rpt_t");
        query.Should().Contain("CAST(TRIM(project_number) AS VARCHAR(50)) AS project");
        query.Should().Contain("CAST(TRIM(task_num) AS VARCHAR(50)) AS task");
        query.Should().Contain("CAST(MAX(TRIM(purpose_cd)) AS VARCHAR(50)) AS purpose");
        // blank purposes (sponsored projects) and blank keys are not imported
        query.Should().Contain("NULLIF(TRIM(purpose_cd), '') IS NOT NULL");
        query.Should().Contain("NULLIF(TRIM(project_number), '') IS NOT NULL");
        query.Should().Contain("NULLIF(TRIM(task_num), '') IS NOT NULL");
        // a task listed under two purposes is skipped, not guessed
        query.Should().Contain("HAVING COUNT(DISTINCT TRIM(purpose_cd)) = 1");
    }
}
