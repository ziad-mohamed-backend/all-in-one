using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AllInOne.Web.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddStagingQaModule : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "StagingBaseUrl",
                table: "ReviewSettings",
                type: "nvarchar(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "StagingLoginPath",
                table: "ReviewSettings",
                type: "nvarchar(200)",
                maxLength: 200,
                nullable: true,
                defaultValue: "/login");

            migrationBuilder.AddColumn<bool>(
                name: "StagingQaAutoOnApprove",
                table: "ReviewSettings",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "StagingQaAutoOnMerge",
                table: "ReviewSettings",
                type: "bit",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<string>(
                name: "StagingShopifyWebhookSecret",
                table: "ReviewSettings",
                type: "nvarchar(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "StagingTestEmail",
                table: "ReviewSettings",
                type: "nvarchar(256)",
                maxLength: 256,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "StagingTestPassword",
                table: "ReviewSettings",
                type: "nvarchar(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "StagingQaRuns",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PullRequestRecordId = table.Column<int>(type: "int", nullable: false),
                    Status = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    TriggeredBy = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    StagingUrl = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false),
                    GeneratedSpecCode = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    TotalTests = table.Column<int>(type: "int", nullable: false),
                    PassedTests = table.Column<int>(type: "int", nullable: false),
                    FailedTests = table.Column<int>(type: "int", nullable: false),
                    RetryCount = table.Column<int>(type: "int", nullable: false),
                    AiSummaryMarkdown = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    RawReportJson = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    ScreenshotPathsJson = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    ErrorMessage = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    StartedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    CompletedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_StagingQaRuns", x => x.Id);
                    table.ForeignKey(
                        name: "FK_StagingQaRuns_PullRequests_PullRequestRecordId",
                        column: x => x.PullRequestRecordId,
                        principalTable: "PullRequests",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_StagingQaRuns_PullRequestRecordId_CreatedAtUtc",
                table: "StagingQaRuns",
                columns: new[] { "PullRequestRecordId", "CreatedAtUtc" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "StagingQaRuns");

            migrationBuilder.DropColumn(
                name: "StagingBaseUrl",
                table: "ReviewSettings");

            migrationBuilder.DropColumn(
                name: "StagingLoginPath",
                table: "ReviewSettings");

            migrationBuilder.DropColumn(
                name: "StagingQaAutoOnApprove",
                table: "ReviewSettings");

            migrationBuilder.DropColumn(
                name: "StagingQaAutoOnMerge",
                table: "ReviewSettings");

            migrationBuilder.DropColumn(
                name: "StagingShopifyWebhookSecret",
                table: "ReviewSettings");

            migrationBuilder.DropColumn(
                name: "StagingTestEmail",
                table: "ReviewSettings");

            migrationBuilder.DropColumn(
                name: "StagingTestPassword",
                table: "ReviewSettings");
        }
    }
}
