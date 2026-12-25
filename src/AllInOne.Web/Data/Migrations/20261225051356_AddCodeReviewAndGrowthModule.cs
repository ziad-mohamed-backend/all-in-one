using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AllInOne.Web.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddCodeReviewAndGrowthModule : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "GitHubUsername",
                table: "AspNetUsers",
                type: "nvarchar(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Team",
                table: "AspNetUsers",
                type: "nvarchar(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "DeveloperGrowthBriefs",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    UserId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: false),
                    PeriodKey = table.Column<string>(type: "nvarchar(7)", maxLength: 7, nullable: false),
                    PeriodLabel = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: false),
                    ShippedPrCount = table.Column<int>(type: "int", nullable: false),
                    ComplexPrCount = table.Column<int>(type: "int", nullable: false),
                    CompletedTaskCount = table.Column<int>(type: "int", nullable: false),
                    OnTimeTaskRate = table.Column<double>(type: "float", nullable: false),
                    AvgPrLines = table.Column<int>(type: "int", nullable: false),
                    ReviewsGivenCount = table.Column<int>(type: "int", nullable: false),
                    CriticalIssuesCount = table.Column<int>(type: "int", nullable: false),
                    WarningIssuesCount = table.Column<int>(type: "int", nullable: false),
                    StrengthsJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    RecurringPatternsJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    ResolvedFromPrevPeriodJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    CoachingActionsJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    TopicsObservedJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    BreadthSummary = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    NextMonthStudyPlanJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    AiNarrative = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DeveloperGrowthBriefs", x => x.Id);
                    table.ForeignKey(
                        name: "FK_DeveloperGrowthBriefs_AspNetUsers_UserId",
                        column: x => x.UserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateTable(
                name: "ReviewRepositories",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    Owner = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    Name = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    Team = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    DefaultBranch = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    ReviewGuidelines = table.Column<string>(type: "nvarchar(4000)", maxLength: 4000, nullable: true),
                    IsActive = table.Column<bool>(type: "bit", nullable: false),
                    LastSyncedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReviewRepositories", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ReviewSettings",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false),
                    GitHubToken = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    AiProvider = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    AiModel = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    AiApiKey = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReviewSettings", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "PullRequests",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    RepositoryId = table.Column<int>(type: "int", nullable: false),
                    PrNumber = table.Column<int>(type: "int", nullable: false),
                    Title = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: false),
                    Description = table.Column<string>(type: "nvarchar(max)", maxLength: 8000, nullable: false),
                    HtmlUrl = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false),
                    State = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    AuthorGitHubLogin = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    AuthorUserId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: true),
                    AssignedReviewerId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: true),
                    ChangedFilesCount = table.Column<int>(type: "int", nullable: false),
                    Additions = table.Column<int>(type: "int", nullable: false),
                    Deletions = table.Column<int>(type: "int", nullable: false),
                    HeadSha = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    ComplexityTag = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    ReviewStatus = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    MergedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PullRequests", x => x.Id);
                    table.ForeignKey(
                        name: "FK_PullRequests_AspNetUsers_AssignedReviewerId",
                        column: x => x.AssignedReviewerId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_PullRequests_AspNetUsers_AuthorUserId",
                        column: x => x.AuthorUserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_PullRequests_ReviewRepositories_RepositoryId",
                        column: x => x.RepositoryId,
                        principalTable: "ReviewRepositories",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "AiPrReviewResults",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    PullRequestId = table.Column<int>(type: "int", nullable: false),
                    HeadSha = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    Provider = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: false),
                    Model = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    Summary = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    FindingsJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    ComplexityTag = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    QuestionsForAuthorJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    TopicsJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    CriticalCount = table.Column<int>(type: "int", nullable: false),
                    WarningCount = table.Column<int>(type: "int", nullable: false),
                    SuggestionCount = table.Column<int>(type: "int", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AiPrReviewResults", x => x.Id);
                    table.ForeignKey(
                        name: "FK_AiPrReviewResults_PullRequests_PullRequestId",
                        column: x => x.PullRequestId,
                        principalTable: "PullRequests",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "PullRequestReviewActions",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    PullRequestId = table.Column<int>(type: "int", nullable: false),
                    ReviewerUserId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: false),
                    Decision = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: false),
                    Comment = table.Column<string>(type: "nvarchar(4000)", maxLength: 4000, nullable: true),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PullRequestReviewActions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_PullRequestReviewActions_AspNetUsers_ReviewerUserId",
                        column: x => x.ReviewerUserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_PullRequestReviewActions_PullRequests_PullRequestId",
                        column: x => x.PullRequestId,
                        principalTable: "PullRequests",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AiPrReviewResults_PullRequestId_CreatedAtUtc",
                table: "AiPrReviewResults",
                columns: new[] { "PullRequestId", "CreatedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_DeveloperGrowthBriefs_UserId_PeriodKey",
                table: "DeveloperGrowthBriefs",
                columns: new[] { "UserId", "PeriodKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PullRequestReviewActions_PullRequestId",
                table: "PullRequestReviewActions",
                column: "PullRequestId");

            migrationBuilder.CreateIndex(
                name: "IX_PullRequestReviewActions_ReviewerUserId_CreatedAtUtc",
                table: "PullRequestReviewActions",
                columns: new[] { "ReviewerUserId", "CreatedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_PullRequests_AssignedReviewerId",
                table: "PullRequests",
                column: "AssignedReviewerId");

            migrationBuilder.CreateIndex(
                name: "IX_PullRequests_AuthorUserId",
                table: "PullRequests",
                column: "AuthorUserId");

            migrationBuilder.CreateIndex(
                name: "IX_PullRequests_RepositoryId_PrNumber",
                table: "PullRequests",
                columns: new[] { "RepositoryId", "PrNumber" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PullRequests_ReviewStatus",
                table: "PullRequests",
                column: "ReviewStatus");

            migrationBuilder.CreateIndex(
                name: "IX_ReviewRepositories_Owner_Name",
                table: "ReviewRepositories",
                columns: new[] { "Owner", "Name" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AiPrReviewResults");

            migrationBuilder.DropTable(
                name: "DeveloperGrowthBriefs");

            migrationBuilder.DropTable(
                name: "PullRequestReviewActions");

            migrationBuilder.DropTable(
                name: "ReviewSettings");

            migrationBuilder.DropTable(
                name: "PullRequests");

            migrationBuilder.DropTable(
                name: "ReviewRepositories");

            migrationBuilder.DropColumn(
                name: "GitHubUsername",
                table: "AspNetUsers");

            migrationBuilder.DropColumn(
                name: "Team",
                table: "AspNetUsers");
        }
    }
}
