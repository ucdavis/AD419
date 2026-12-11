using System.Data;
using System.Data.Common;
using Dapper;
using FluentAssertions;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Logging;
using Server.Core.Import;
using Server.Tests.SqlIntegration;
using Server.Tests.Helpers;

namespace Server.Tests.Import;

[Trait("Category", "SqlIntegration")]
[Collection(SqlIntegrationCollection.Name)]
public sealed class LinkedImportServiceTests(SqlServerDataDbFixture fixture)
{
    [Fact]
    public async Task Pgm_import_replaces_destination_with_fake_linked_query_rows()
    {
        await fixture.ClearDataTablesAsync();
        await using var connection = await OpenConnectionAsync();
        await connection.ExecuteAsync("INSERT INTO [data].[PGMProjects] ([ProjectId]) VALUES (1);");

        var linkedServer = new FakeLinkedServerQueryExecutor(
            PgmProjectRows(),
            EmptyRows());
        await using var db = fixture.CreateDataDbContext();
        var invalidator = new RecordingExpenseReviewFilterCacheInvalidator();
        var service = new PgmProjectsImportService(
            db,
            Configuration(),
            NullLogger<PgmProjectsImportService>.Instance,
            linkedServer,
            new SqlBulkCopyWriter(), invalidator);

        var result = await service.ImportAsync(new DateOnly(2025, 6, 30), CancellationToken.None);

        invalidator.Calls.Should().Be(1);
        result.RowsImported.Should().Be(1);
        var stored = await connection.QuerySingleAsync<(long ProjectId, string ProjectNumber, string SponsorAwardKey)>(
            "SELECT [ProjectId], [ProjectNumber], [SponsorAwardKey] FROM [data].[PGMProjects];");
        stored.Should().Be((9001, "AE-9001", "AWARD9001"));
        linkedServer.Calls.Should().HaveCount(2);
        linkedServer.Calls[0].CommandText.Should().Be(PgmProjectsImportService.BuildSourceCommandText());
        linkedServer.Calls[0].Parameters.Should().Contain(parameter =>
            parameter.Name == "@reportDate" &&
            parameter.Value.Equals(new DateOnly(2025, 6, 30)));
    }

    [Fact]
    public async Task Chart_segment_import_replaces_only_the_requested_segment()
    {
        await fixture.ClearDataTablesAsync();
        await using var connection = await OpenConnectionAsync();
        await connection.ExecuteAsync(
            """
            INSERT INTO [data].[ChartSegments] ([SegmentName], [Code], [Description])
            VALUES ('Fund', 'OLD', 'Old fund'), ('Entity', 'ENT1', 'Existing entity');
            """);

        var linkedServer = new FakeLinkedServerQueryExecutor(ChartSegmentRows());
        await using var db = fixture.CreateDataDbContext();
        var invalidator = new RecordingExpenseReviewFilterCacheInvalidator();
        var service = new ChartSegmentsImportService(
            db,
            Configuration(),
            NullLogger<ChartSegmentsImportService>.Instance,
            linkedServer,
            new SqlBulkCopyWriter(), invalidator);

        var rowsImported = await service.ImportSegmentAsync("Fund", CancellationToken.None);

        invalidator.Calls.Should().Be(1);
        rowsImported.Should().Be(1);
        var rows = (await connection.QueryAsync<(string SegmentName, string Code, string? Description)>(
            "SELECT [SegmentName], [Code], [Description] FROM [data].[ChartSegments] ORDER BY [SegmentName], [Code];"))
            .ToList();
        rows.Should().BeEquivalentTo([
            ("Entity", "ENT1", "Existing entity"),
            ("Fund", "F1", "Seeded fund"),
        ]);
        linkedServer.Calls.Should().ContainSingle(call =>
            call.CommandText == $"EXEC (@remoteQuery) AT [{ChartSegmentsImportService.RemoteLinkedServer}];" &&
            call.Parameters.Any(parameter =>
                parameter.Name == "@remoteQuery" &&
                parameter.Value.ToString()!.Contains("FROM ae_dwh.erp_fund", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Ae_import_builds_remote_query_from_local_lookup_lists_and_bulk_copies_rows()
    {
        await fixture.ClearDataTablesAsync();
        await using var connection = await OpenConnectionAsync();
        await SeedAeImportLookupsAsync(connection);

        var linkedServer = new FakeLinkedServerQueryExecutor(AeTransactionRows());
        await using var db = fixture.CreateDataDbContext();
        var invalidator = new RecordingExpenseReviewFilterCacheInvalidator();
        var service = new AeTransactionsImportService(
            db,
            Configuration(),
            NullLogger<AeTransactionsImportService>.Instance,
            linkedServer,
            new SqlBulkCopyWriter(), invalidator);

        var rowsImported = await service.ImportAsync(new DateOnly(2024, 10, 1), new DateOnly(2025, 9, 30), CancellationToken.None);

        invalidator.Calls.Should().Be(1);
        rowsImported.Should().Be(1);
        var row = await connection.QuerySingleAsync<(string Fund, string Department, string Project, decimal Amount)>(
            "SELECT [Fund], [FinancialDepartment], [Project], [Amount] FROM [data].[AETransactions];");
        row.Should().Be(("13U02", "D-CAES", "PR204", 42m));

        var remoteQuery = linkedServer.Calls.Should().ContainSingle().Subject
            .Parameters.Single(parameter => parameter.Name == "@remoteQuery")
            .Value.ToString();
        remoteQuery.Should().Contain("financial_department IN ('D-CAES')");
        remoteQuery.Should().Contain("(financial_department IN ('D-BCBS') AND fund = '13U02')");
        remoteQuery.Should().Contain("project IN ('PR204')");
    }

    [Fact]
    public async Task Faculty_portfolio_import_replaces_destination_with_linked_query_rows()
    {
        await fixture.ClearDataTablesAsync();
        await using var connection = await OpenConnectionAsync();
        await connection.ExecuteAsync(
            "INSERT INTO [data].[FacultyPortfolioTaskPurposes] ([Project], [Task], [Purpose]) VALUES ('OLD', 'T1', '40');");

        var linkedServer = new FakeLinkedServerQueryExecutor(FacultyPortfolioRows());
        await using var db = fixture.CreateDataDbContext();
        var service = new FacultyPortfolioImportService(
            db,
            Configuration(),
            NullLogger<FacultyPortfolioImportService>.Instance,
            linkedServer,
            new SqlBulkCopyWriter());

        var rowsImported = await service.ImportAsync(CancellationToken.None);

        rowsImported.Should().Be(2);
        var rows = (await connection.QueryAsync<(string Project, string Task, string Purpose)>(
            "SELECT [Project], [Task], [Purpose] FROM [data].[FacultyPortfolioTaskPurposes] ORDER BY [Project], [Task];"))
            .ToList();
        rows.Should().Equal(
            ("PPMRC00006", "FACEXP", "45"),
            ("PPMRC00006", "SWMP25", "45"));
        var call = linkedServer.Calls.Should().ContainSingle().Subject;
        call.CommandText.Should().Be($"EXEC (@remoteQuery) AT [{FacultyPortfolioImportService.RemoteLinkedServer}];");
        call.Parameters.Single(parameter => parameter.Name == "@remoteQuery").Value
            .Should().Be(FacultyPortfolioImportService.BuildRemoteQuery());
    }

    [Fact]
    public async Task Faculty_portfolio_import_keeps_the_existing_lookup_when_the_source_returns_no_rows()
    {
        await fixture.ClearDataTablesAsync();
        await using var connection = await OpenConnectionAsync();
        await connection.ExecuteAsync(
            "INSERT INTO [data].[FacultyPortfolioTaskPurposes] ([Project], [Task], [Purpose]) VALUES ('OLD', 'T1', '40');");

        var emptySource = Table(("project", typeof(string)), ("task", typeof(string)), ("purpose", typeof(string)));
        var linkedServer = new FakeLinkedServerQueryExecutor(emptySource);
        await using var db = fixture.CreateDataDbContext();
        var service = new FacultyPortfolioImportService(
            db,
            Configuration(),
            NullLogger<FacultyPortfolioImportService>.Instance,
            linkedServer,
            new SqlBulkCopyWriter());

        var act = () => service.ImportAsync(CancellationToken.None);

        (await act.Should().ThrowAsync<InvalidOperationException>())
            .WithMessage(FacultyPortfolioImportService.EmptySourceMessage);
        var rows = (await connection.QueryAsync<(string Project, string Task, string Purpose)>(
            "SELECT [Project], [Task], [Purpose] FROM [data].[FacultyPortfolioTaskPurposes];"))
            .ToList();
        rows.Should().Equal(("OLD", "T1", "40"));
    }

    [Fact]
    public async Task Monthly_rate_lookup_matches_the_exact_historical_job_without_multiplying_labor_rows()
    {
        await using var connection = await OpenConnectionAsync();
        var lookup = UcPathTransactionsImportService.MonthlyRateSql.Replace("CAES_HCMODS.PS_JOB_V", "jobs");
        var rates = await connection.QueryAsync<decimal?>($"""
            WITH jobs AS (
                SELECT * FROM (VALUES
                    ('E1', 0, '20241001', 0, 5800.125), ('E1', 0, '20241001', 1, 5850),
                    ('E1', 0, '20241101', 0, 6200),     ('E1', 0, '20241101', 0, 6200),
                    ('E2', 0, '20241001', 0, 6500),     ('E1', 1, '20241001', 0, 7000),
                    ('E1', 0, '20241201', 0, 6200),     ('E1', 0, '20241201', 0, 6300)
                ) j(EMPLID, EMPL_RCD, EFFDT, EFFSEQ, MONTHLY_RT)
            )
            SELECT {lookup}
            FROM (VALUES
                (1, 'E1', 0, '20241001', 0), (2, 'E1', 0, '20241101', 0),
                (3, 'E1', 0, '20241001', 1), (4, 'E1', 0, '20240901', 0),
                (5, 'E1', 0, '20241201', 0)
            ) labor(rowNumber, EMPLID, EMPL_RCD, EFFDT, EFFSEQ)
            ORDER BY labor.rowNumber;
            """);
        rates.Should().Equal(5800.125m, 6200m, 5850m, null, null);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UcPath_import_bulk_copies_dates_and_monthly_rates_then_applies_enrichment(bool hasEarnEndDate)
    {
        await fixture.ClearDataTablesAsync();
        await using var connection = await OpenConnectionAsync();
        await connection.ExecuteAsync(
            """
            INSERT INTO [data].[Projects] ([AccessionNumber], [NifaProjectNumber], [Is204], [Sfn], [AEProjectNumber])
            VALUES ('A000001', 'NIFA-CG', 1, '204', 'PR204');

            INSERT INTO [data].[FacultyPortfolioTaskPurposes] ([Project], [Task], [Purpose])
            VALUES ('PPMRC00006', 'FACEXP', '45');
            """);

        DateTime? earnEndDate = hasEarnEndDate ? new DateTime(2024, 9, 30) : null;
        var salary = UcPathTransactionTable();
        AddUcPathTransactionRow(salary, "SALARY-1", "E01", "1234", earnEndDate: earnEndDate, monthlyRate: 5800.125m);
        AddUcPathTransactionRow(salary, "SALARY-2", "E01", "1234", payEndDate: new DateTime(2024, 11, 30), monthlyRate: 6200m);
        var fringe = UcPathTransactionTable();
        AddUcPathTransactionRow(fringe, "FRINGE-1", "XXX", DBNull.Value, earnEndDate: earnEndDate);
        var linkedServer = new FakeLinkedServerQueryExecutor(
            salary, fringe, EmployeeNameRows(), JobCodeRows());
        await using var db = fixture.CreateDataDbContext();
        var invalidator = new RecordingExpenseReviewFilterCacheInvalidator();
        var service = new UcPathTransactionsImportService(
            db,
            Configuration(),
            NullLogger<UcPathTransactionsImportService>.Instance,
            linkedServer,
            new SqlBulkCopyWriter(), invalidator);

        var rowsImported = await service.ImportAsync(new DateOnly(2024, 10, 1), new DateOnly(2025, 9, 30), CancellationToken.None);

        invalidator.Calls.Should().Be(1);
        rowsImported.Should().Be(3);
        var rows = (await connection.QueryAsync<(string Id, string? EmployeeName, string? JobCode, DateTime PayEndDate, DateTime? EarnEndDate, decimal? MonthlyRate)>(
            "SELECT [LaborTransactionId], [EmployeeName], [JobCode], [PayPeriodEndDate], [UcEarnEndDate], [MonthlyRate] FROM [data].[UcPathTransactions] ORDER BY [LaborTransactionId];"))
            .ToList();
        rows.Should().BeEquivalentTo([
            ("FRINGE-1", "Example Employee", "5678", new DateTime(2024, 10, 31), earnEndDate, (decimal?)null),
            ("SALARY-1", "Example Employee", "1234", new DateTime(2024, 10, 31), earnEndDate, (decimal?)5800.125m),
            ("SALARY-2", "Example Employee", "1234", new DateTime(2024, 11, 30), (DateTime?)null, (decimal?)6200m),
        ]);
        linkedServer.Calls.Should().HaveCount(4);
        linkedServer.Calls.Select(call => call.CommandText).Should().ContainInOrder(
            $"EXEC (@remoteQuery, @windowStart, @windowEnd) AT [{UcPathTransactionsImportService.HcmLinkedServer}];",
            $"EXEC (@remoteQuery, @windowStart, @windowEnd) AT [{UcPathTransactionsImportService.HcmLinkedServer}];",
            $"EXEC (@remoteQuery) AT [{UcPathTransactionsImportService.HcmLinkedServer}];",
            $"EXEC (@remoteQuery, @effDtCeiling) AT [{UcPathTransactionsImportService.HcmLinkedServer}];");
    }

    [Fact]
    public async Task UcPath_import_corrects_purpose_from_the_faculty_portfolio_by_project_and_task()
    {
        await fixture.ClearDataTablesAsync();
        await using var connection = await OpenConnectionAsync();
        await connection.ExecuteAsync(
            """
            INSERT INTO [data].[FacultyPortfolioTaskPurposes] ([Project], [Task], [Purpose])
            VALUES ('PPMRC00006', 'FACEXP', '45'), ('PPMRC00006', 'YOUNGT', '45'), ('PPMRC00009', 'TTDFLT', '40');
            """);

        var salary = UcPathTransactionTable();
        AddUcPathTransactionRow(salary, "MISCODED", "E01", "1234", purpose: "40", task: "FACEXP", project: "PPMRC00006");
        AddUcPathTransactionRow(salary, "ALREADY-RIGHT", "E01", "1234", purpose: "45", task: "YOUNGT", project: "PPMRC00006");
        // the rule covers every row, not only rows sent as 40
        AddUcPathTransactionRow(salary, "TO-FORTY", "E01", "1234", purpose: "45", task: "TTDFLT", project: "PPMRC00009");
        AddUcPathTransactionRow(salary, "OTHER-TASK", "E01", "1234", purpose: "40", task: "NOTINRPT", project: "PPMRC00006");
        AddUcPathTransactionRow(salary, "NO-TASK", "E01", "1234", purpose: "40", task: null, project: "PPMRC00006");
        // sponsored projects are not in the report, so they keep the purpose UCPath sent
        AddUcPathTransactionRow(salary, "SPONSORED", "E01", "1234", purpose: "40", task: "TASK01", project: "SP0A253966");

        var linkedServer = new FakeLinkedServerQueryExecutor(
            salary,
            UcPathTransactionTable(),
            EmployeeNameRows(),
            JobCodeRows());
        await using var db = fixture.CreateDataDbContext();
        var service = new UcPathTransactionsImportService(
            db,
            Configuration(),
            NullLogger<UcPathTransactionsImportService>.Instance,
            linkedServer,
            new SqlBulkCopyWriter(), new RecordingExpenseReviewFilterCacheInvalidator());

        await service.ImportAsync(new DateOnly(2024, 10, 1), new DateOnly(2025, 9, 30), CancellationToken.None);

        var rows = (await connection.QueryAsync<(string Id, string Purpose, string? SourcePurpose)>(
            "SELECT [LaborTransactionId], [Purpose], [SourcePurpose] FROM [data].[UcPathTransactions] ORDER BY [LaborTransactionId];"))
            .ToList();
        rows.Should().Equal(
            ("ALREADY-RIGHT", "45", null),
            ("MISCODED", "45", "40"),
            ("NO-TASK", "40", null),
            ("OTHER-TASK", "40", null),
            ("SPONSORED", "40", null),
            ("TO-FORTY", "40", "45"));
    }

    [Fact]
    public async Task UcPath_import_fails_before_deleting_rows_when_the_faculty_portfolio_is_empty()
    {
        await fixture.ClearDataTablesAsync();
        await using var connection = await OpenConnectionAsync();
        await connection.ExecuteAsync(
            """
            INSERT INTO [data].[UcPathTransactions]
                ([LaborTransactionId], [Entity], [Fund], [FinancialDepartment], [ParentDepartment], [Account], [Purpose],
                 [Project], [Activity], [ErnCode], [EmployeeId], [PositionNumber], [Hours], [Amount], [CalculatedFte],
                 [PayPeriodEndDate], [FringeBenefitSalaryCd], [FiscalYear], [Period], [EmpRcd])
            VALUES ('EXISTING', '3310', '13U02', 'D1', 'D1', 'A1', '44', 'PR1', 'AC1', 'E01', '20000001', 'POS00001',
                    80, 100, 0.5, '2024-10-31', 'S', 2024, '4', 0);
            """);

        var linkedServer = new FakeLinkedServerQueryExecutor();
        await using var db = fixture.CreateDataDbContext();
        var service = new UcPathTransactionsImportService(
            db,
            Configuration(),
            NullLogger<UcPathTransactionsImportService>.Instance,
            linkedServer,
            new SqlBulkCopyWriter(), new RecordingExpenseReviewFilterCacheInvalidator());

        var act = () => service.ImportAsync(new DateOnly(2024, 10, 1), new DateOnly(2025, 9, 30), CancellationToken.None);

        (await act.Should().ThrowAsync<InvalidOperationException>())
            .WithMessage(UcPathTransactionsImportService.EmptyFacultyPortfolioMessage);
        (await connection.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM [data].[UcPathTransactions];")).Should().Be(1);
        linkedServer.Calls.Should().BeEmpty();
    }

    private async Task<SqlConnection> OpenConnectionAsync()
    {
        var connection = new SqlConnection(fixture.ConnectionString);
        await connection.OpenAsync();
        return connection;
    }

    private async Task SeedAeImportLookupsAsync(SqlConnection connection)
    {
        await connection.ExecuteAsync(
            """
            INSERT INTO [data].[ChartSegments] ([SegmentName], [Code], [ParentLevel2Code], [ParentLevel3Code])
            VALUES
                ('FinancialDepartment', 'D-CAES', 'AAES00C', NULL),
                ('FinancialDepartment', 'D-BCBS', 'BCBS00C', NULL);

            INSERT INTO [data].[Projects] ([AccessionNumber], [NifaProjectNumber], [Is204], [Sfn], [AEProjectNumber])
            VALUES ('A000001', 'NIFA-CG', 1, '204', 'PR204');
            """);
    }

    private IConfiguration Configuration() =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:DataConnection"] = fixture.ConnectionString,
                ["ConnectionStrings:Datamart"] = "Server=fake-datamart;Database=fake;Encrypt=False;",
            })
            .Build();

    private static DataTable EmptyRows() => new();

    private static DataTable FacultyPortfolioRows()
    {
        var table = Table(("project", typeof(string)), ("task", typeof(string)), ("purpose", typeof(string)));
        table.Rows.Add("PPMRC00006", "FACEXP", "45");
        table.Rows.Add("PPMRC00006", "SWMP25", "45");
        return table;
    }

    private static DataTable PgmProjectRows()
    {
        var table = Table(
            ("project_id", typeof(long)),
            ("project_number", typeof(string)),
            ("project_name", typeof(string)),
            ("project_start_date", typeof(DateTime)),
            ("project_end_date", typeof(DateTime)),
            ("project_legal_entity", typeof(string)),
            ("project_burden_schedule_base", typeof(string)),
            ("project_burden_cost_rate", typeof(decimal)),
            ("award_number", typeof(string)),
            ("award_name", typeof(string)),
            ("award_status", typeof(string)),
            ("award_type", typeof(string)),
            ("award_purpose", typeof(string)),
            ("award_description", typeof(string)),
            ("award_start_date", typeof(DateTime)),
            ("award_end_date", typeof(DateTime)),
            ("cfda", typeof(string)),
            ("sponsor_award_number", typeof(string)),
            ("sponsor_award_key", typeof(string)),
            ("cfda_program_number", typeof(string)),
            ("primary_sponsor", typeof(string)),
            ("primary_sponsor_name", typeof(string)),
            ("funding_source_name", typeof(string)),
            ("funding_source_number", typeof(string)),
            ("flow_through_funds_primary_sponsor", typeof(string)),
            ("flow_through_funds_federal_agency", typeof(string)),
            ("flow_through_funds_reference_award_name", typeof(string)),
            ("awardfundcode", typeof(string)),
            ("fund", typeof(string)),
            ("owning_org_name", typeof(string)),
            ("financial_dept_code", typeof(string)),
            ("financial_dept_name", typeof(string)),
            ("budget_period", typeof(string)),
            ("budget_start_date", typeof(DateTime)),
            ("budget_end_date", typeof(DateTime)),
            ("principal_investigator_names", typeof(string)),
            ("pi_persons", typeof(string)),
            ("award_copi_names", typeof(string)),
            ("project_manager_names", typeof(string)),
            ("grant_administrators", typeof(string)),
            ("contract_admins", typeof(string)));

        table.Rows.Add(
            9001L,
            "AE-9001",
            "PGM project",
            new DateTime(2024, 10, 1),
            new DateTime(2025, 9, 30),
            "UC Davis",
            "Base",
            1.23m,
            "AWD-9001",
            "Award 9001",
            "Active",
            "Grant",
            "Research",
            "HATCH PROJECT",
            new DateTime(2024, 10, 1),
            new DateTime(2025, 9, 30),
            "10.203",
            "AWARD-9001",
            "AWARD9001",
            "10.203",
            "NIFA",
            "NIFA",
            "Federal",
            "1000",
            "NATIONAL INSTITUTE FOR FOOD AND AGRICULTURE",
            "Y",
            "2024-67013-12345",
            "AF1",
            "F1",
            "CAES",
            "D1",
            "Dept One",
            "FY25",
            new DateTime(2024, 10, 1),
            new DateTime(2025, 9, 30),
            "PI One",
            "PI Person One",
            "Co PI",
            "Manager",
            "Grant Admin",
            "Contract Admin");
        return table;
    }

    private static DataTable ChartSegmentRows()
    {
        var table = Table(
            ("segment_name", typeof(string)),
            ("code", typeof(string)),
            ("value_id", typeof(long)),
            ("description", typeof(string)),
            ("value_desc", typeof(string)),
            ("hierarchy_depth", typeof(int)),
            ("summary_flag", typeof(string)),
            ("enabled_flag", typeof(string)),
            ("start_date_active", typeof(DateTime)),
            ("end_date_active", typeof(DateTime)),
            ("parent_level_0_code", typeof(string)),
            ("parent_level_1_code", typeof(string)),
            ("parent_level_2_code", typeof(string)),
            ("parent_level_3_code", typeof(string)),
            ("parent_level_4_code", typeof(string)),
            ("parent_level_5_code", typeof(string)));

        table.Rows.Add(
            "Fund",
            "F1",
            10L,
            "Seeded fund",
            "Fund One",
            1,
            "N",
            "Y",
            new DateTime(2024, 1, 1),
            DBNull.Value,
            DBNull.Value,
            DBNull.Value,
            DBNull.Value,
            DBNull.Value,
            DBNull.Value,
            DBNull.Value);
        return table;
    }

    private static DataTable AeTransactionRows()
    {
        var table = Table(
            ("entity", typeof(string)),
            ("fund", typeof(string)),
            ("financial_department", typeof(string)),
            ("account", typeof(string)),
            ("purpose", typeof(string)),
            ("program", typeof(string)),
            ("project", typeof(string)),
            ("activity", typeof(string)),
            ("entity_description", typeof(string)),
            ("fund_description", typeof(string)),
            ("financial_department_description", typeof(string)),
            ("account_description", typeof(string)),
            ("purpose_description", typeof(string)),
            ("program_description", typeof(string)),
            ("project_description", typeof(string)),
            ("activity_description", typeof(string)),
            ("document_type", typeof(string)),
            ("accounting_sequence_number", typeof(long)),
            ("tracking_no", typeof(string)),
            ("reference", typeof(string)),
            ("journal_line_description", typeof(string)),
            ("journal_acct_date", typeof(DateTime)),
            ("journal_name", typeof(string)),
            ("journal_reference", typeof(string)),
            ("period_name", typeof(string)),
            ("journal_batch_name", typeof(string)),
            ("journal_source", typeof(string)),
            ("journal_category", typeof(string)),
            ("batch_status", typeof(string)),
            ("actual_amount", typeof(decimal)),
            ("commitment_amount", typeof(decimal)),
            ("obligation_amount", typeof(decimal)),
            ("etl_load_dt", typeof(DateTime)));

        table.Rows.Add(
            "3310",
            "13U02",
            "D-CAES",
            "A1",
            "P1",
            DBNull.Value,
            "PR204",
            "AC1",
            "Entity",
            "Fund",
            "Department",
            "Account",
            "Purpose",
            DBNull.Value,
            "Project",
            "Activity",
            "JE",
            123L,
            "TRK",
            "REF",
            "Line",
            new DateTime(2024, 10, 1),
            "Journal",
            "JournalRef",
            "Oct-24",
            "Batch",
            "Manual",
            "Category",
            "P",
            42m,
            0m,
            0m,
            new DateTime(2024, 10, 2));
        return table;
    }

    private static DataTable UcPathTransactionTable() =>
        Table(
            ("labor_transaction_id", typeof(string)),
            ("entity", typeof(string)),
            ("fund", typeof(string)),
            ("financial_department", typeof(string)),
            ("parent_department", typeof(string)),
            ("account", typeof(string)),
            ("purpose", typeof(string)),
            ("program", typeof(string)),
            ("project", typeof(string)),
            ("activity", typeof(string)),
            ("task", typeof(string)),
            ("erncd", typeof(string)),
            ("ern_description", typeof(string)),
            ("employee_id", typeof(string)),
            ("position_number", typeof(string)),
            ("eff_dt", typeof(DateTime)),
            ("job_code", typeof(string)),
            ("hours", typeof(decimal)),
            ("amount", typeof(decimal)),
            ("pay_rate", typeof(decimal)),
            ("monthly_rate", typeof(decimal)),
            ("calculated_fte", typeof(decimal)),
            ("pay_period_end_date", typeof(DateTime)),
            ("uc_earn_end_date", typeof(DateTime)),
            ("fringe_benefit_salary_cd", typeof(string)),
            ("paid_percent", typeof(decimal)),
            ("ern_derived_percent", typeof(decimal)),
            ("fiscal_year", typeof(int)),
            ("period", typeof(string)),
            ("emp_rcd", typeof(short)),
            ("eff_seq", typeof(short)));

    private static void AddUcPathTransactionRow(
        DataTable table,
        string id,
        string ernCode,
        object jobCode,
        string purpose = "P1",
        object? task = null,
        string project = "PR204",
        DateTime? earnEndDate = null,
        DateTime? payEndDate = null,
        decimal? monthlyRate = null)
    {
        table.Rows.Add(
            id,
            "3310",
            "13U02",
            "D1",
            "D1",
            "A1",
            purpose,
            DBNull.Value,
            project,
            "AC1",
            task ?? DBNull.Value,
            ernCode,
            "Regular",
            "20000001",
            "POS00001",
            new DateTime(2024, 10, 1),
            jobCode,
            80m,
            100m,
            1.25m,
            (object?)monthlyRate ?? DBNull.Value,
            0.5m,
            payEndDate ?? new DateTime(2024, 10, 31),
            (object?)earnEndDate ?? DBNull.Value,
            ernCode == "XXX" ? "F" : "S",
            100m,
            100m,
            2024,
            "4",
            (short)0,
            (short)0);
    }

    private static DataTable EmployeeNameRows()
    {
        var table = Table(("employee_id", typeof(string)), ("employee_name", typeof(string)));
        table.Rows.Add("20000001", "Example Employee");
        return table;
    }

    private static DataTable JobCodeRows()
    {
        var table = Table(
            ("employee_id", typeof(string)),
            ("emp_rcd", typeof(short)),
            ("eff_dt", typeof(DateTime)),
            ("eff_seq", typeof(short)),
            ("position_number", typeof(string)),
            ("title_code", typeof(string)));
        table.Rows.Add("20000001", (short)0, new DateTime(2024, 10, 1), (short)0, "POS00001", "5678");
        return table;
    }

    private static DataTable Table(params (string Name, Type Type)[] columns)
    {
        var table = new DataTable();
        foreach (var (name, type) in columns)
        {
            table.Columns.Add(name, type);
        }

        return table;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Pgm_transfer_failure_preserves_existing_rows_without_import_success(bool canceled)
    {
        await fixture.ClearDataTablesAsync();
        await using var connection = await OpenConnectionAsync();
        await connection.ExecuteAsync("INSERT INTO [data].[PGMProjects] ([ProjectId]) VALUES (1);");
        await using var db = fixture.CreateDataDbContext();
        var logger = new RecordingLogger<PgmProjectsImportService>();
        Exception error = canceled ? new OperationCanceledException() : new InvalidOperationException("Source failed");
        var invalidator = new RecordingExpenseReviewFilterCacheInvalidator();
        var service = new PgmProjectsImportService(db, Configuration(), logger,
            new FailingLinkedServerQueryExecutor(error), new SqlBulkCopyWriter(), invalidator);
        var actual = await Record.ExceptionAsync(() => service.ImportAsync(new DateOnly(2025, 6, 30)));
        actual.Should().BeSameAs(error);
        (await connection.QuerySingleAsync<int>("SELECT [ProjectId] FROM [data].[PGMProjects];")).Should().Be(1);
        invalidator.Calls.Should().Be(0);
        logger.Entries.Should().NotContain(e => e.Message.StartsWith("Imported "));
    }

    [Fact]
    public async Task Bulk_copy_leaves_commit_to_caller()
    {
        await using var connection = await OpenConnectionAsync();
        await connection.ExecuteAsync("CREATE TABLE #ProgressRows ([Id] int NOT NULL);");
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync();
        var rows = new DataTable();
        rows.Columns.Add("Id", typeof(int));
        for (var i = 0; i < 2; i++) rows.Rows.Add(i);
        using var reader = rows.CreateDataReader();
        var writer = new SqlBulkCopyWriter();
        (await writer.WriteToServerAsync(connection, transaction, "#ProgressRows",
            [new ImportColumnMapping("Id", "Id")], reader, CancellationToken.None)).Should().Be(2);
        await transaction.RollbackAsync();
        (await connection.QuerySingleAsync<int>("SELECT COUNT(*) FROM #ProgressRows;")).Should().Be(0);
    }

    [Fact]
    public async Task Pgm_post_commit_cancellation_keeps_imported_rows_and_reports_committed_state()
    {
        await fixture.ClearDataTablesAsync();
        await using var db = fixture.CreateDataDbContext();
        var logger = new RecordingLogger<PgmProjectsImportService>();
        var invalidator = new RecordingExpenseReviewFilterCacheInvalidator();
        var service = new PgmProjectsImportService(db, Configuration(), logger,
            new CancelSecondQueryExecutor(PgmProjectRows()), new SqlBulkCopyWriter(), invalidator);
        await FluentActions.Awaiting(() => service.ImportAsync(new DateOnly(2025, 6, 30)))
            .Should().ThrowAsync<OperationCanceledException>();
        await using var connection = await OpenConnectionAsync();
        (await connection.QuerySingleAsync<int>("SELECT [ProjectId] FROM [data].[PGMProjects];")).Should().Be(9001);
        invalidator.Calls.Should().Be(1);
        var committed = logger.Entries.Should().ContainSingle(e => e.Message.StartsWith("Imported ")).Subject;
        committed.Fields.Should().Contain("RowCount", 1).And.Contain("ReportDate", new DateOnly(2025, 6, 30));
    }

    [Fact]
    public async Task Destination_failure_rolls_back_the_replacement_without_import_success()
    {
        await fixture.ClearDataTablesAsync();
        await using var connection = await OpenConnectionAsync();
        await connection.ExecuteAsync("INSERT INTO [data].[PGMProjects] ([ProjectId]) VALUES (1);");
        var rows = PgmProjectRows();
        rows.ImportRow(rows.Rows[0]); // A duplicate key must fail during the actual destination write.
        await using var db = fixture.CreateDataDbContext();
        var logger = new RecordingLogger<PgmProjectsImportService>();
        var invalidator = new RecordingExpenseReviewFilterCacheInvalidator();
        var service = new PgmProjectsImportService(db, Configuration(), logger,
            new FakeLinkedServerQueryExecutor(rows), new SqlBulkCopyWriter(), invalidator);
        await FluentActions.Awaiting(() => service.ImportAsync(new DateOnly(2025, 6, 30))).Should().ThrowAsync<SqlException>();
        (await connection.QuerySingleAsync<int>("SELECT [ProjectId] FROM [data].[PGMProjects];")).Should().Be(1);
        invalidator.Calls.Should().Be(0);
        logger.Entries.Should().NotContain(e => e.Message.StartsWith("Imported "));
    }

    [Fact]
    public async Task Earlier_chart_import_commit_invalidates_even_when_the_next_segment_rolls_back()
    {
        await fixture.ClearDataTablesAsync();
        await using var db = fixture.CreateDataDbContext();
        var invalidator = new RecordingExpenseReviewFilterCacheInvalidator();
        var service = new ChartSegmentsImportService(db, Configuration(), NullLogger<ChartSegmentsImportService>.Instance,
            new CancelSecondQueryExecutor(ChartSegmentRows()), new SqlBulkCopyWriter(), invalidator);

        await service.ImportSegmentAsync("Fund");
        await FluentActions.Awaiting(() => service.ImportSegmentAsync("Entity")).Should().ThrowAsync<OperationCanceledException>();

        invalidator.Calls.Should().Be(1);
        await using var connection = await OpenConnectionAsync();
        (await connection.ExecuteScalarAsync<string>("SELECT [Code] FROM [data].[ChartSegments] WHERE [SegmentName] = 'Fund';"))
            .Should().Be("F1");
    }

    [Fact]
    public async Task Pgm_import_invalidates_before_post_commit_logging_can_fail()
    {
        await fixture.ClearDataTablesAsync();
        await using var db = fixture.CreateDataDbContext();
        var invalidator = new RecordingExpenseReviewFilterCacheInvalidator();
        var service = new PgmProjectsImportService(db, Configuration(), new FailCommittedImportLogger(),
            new FakeLinkedServerQueryExecutor(PgmProjectRows()), new SqlBulkCopyWriter(), invalidator);

        await FluentActions.Awaiting(() => service.ImportAsync(new DateOnly(2025, 6, 30)))
            .Should().ThrowAsync<InvalidOperationException>().WithMessage("Logging unavailable");

        invalidator.Calls.Should().Be(1);
        await using var connection = await OpenConnectionAsync();
        (await connection.ExecuteScalarAsync<int>("SELECT [ProjectId] FROM [data].[PGMProjects];")).Should().Be(9001);
    }

    private sealed class FailCommittedImportLogger : ILogger<PgmProjectsImportService>
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (formatter(state, exception).StartsWith("Imported ", StringComparison.Ordinal))
            {
                throw new InvalidOperationException("Logging unavailable");
            }
        }
    }

    private sealed class FailingLinkedServerQueryExecutor(Exception error) : ILinkedServerQueryExecutor
    {
        public Task<TResult> ExecuteReaderAsync<TResult>(string connectionString, string commandText,
            IReadOnlyList<SqlParameter> parameters, Func<DbDataReader, CancellationToken, Task<TResult>> readAsync,
            CancellationToken cancellationToken) => Task.FromException<TResult>(error);
    }

    private sealed class CancelSecondQueryExecutor(DataTable rows) : ILinkedServerQueryExecutor
    {
        private bool _called;
        public async Task<TResult> ExecuteReaderAsync<TResult>(string connectionString, string commandText,
            IReadOnlyList<SqlParameter> parameters, Func<DbDataReader, CancellationToken, Task<TResult>> readAsync,
            CancellationToken cancellationToken)
        {
            if (_called) throw new OperationCanceledException();
            _called = true;
            using var reader = rows.CreateDataReader();
            return await readAsync(reader, cancellationToken);
        }
    }

    private sealed class FakeLinkedServerQueryExecutor(params DataTable[] responses) : ILinkedServerQueryExecutor
    {
        private readonly Queue<DataTable> _responses = new(responses);

        public List<LinkedQueryCall> Calls { get; } = [];

        public async Task<TResult> ExecuteReaderAsync<TResult>(
            string connectionString,
            string commandText,
            IReadOnlyList<SqlParameter> parameters,
            Func<DbDataReader, CancellationToken, Task<TResult>> readAsync,
            CancellationToken cancellationToken)
        {
            Calls.Add(new LinkedQueryCall(
                commandText,
                parameters.Select(parameter => new LinkedQueryParameter(parameter.ParameterName, parameter.Value)).ToList()));

            using var reader = _responses.Dequeue().CreateDataReader();
            return await readAsync(reader, cancellationToken);
        }
    }

    private sealed record LinkedQueryCall(string CommandText, IReadOnlyList<LinkedQueryParameter> Parameters);

    private sealed record LinkedQueryParameter(string Name, object Value);
}
