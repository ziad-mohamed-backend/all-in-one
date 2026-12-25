using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AllInOne.Web.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddPrWebhookAndThreads : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "WebhookSecret",
                table: "ReviewSettings",
                type: "nvarchar(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "AnnouncementMessageId",
                table: "PullRequests",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "DefaultReviewerUserId",
                table: "AspNetUsers",
                type: "nvarchar(450)",
                maxLength: 450,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "WebhookSecret",
                table: "ReviewSettings");

            migrationBuilder.DropColumn(
                name: "AnnouncementMessageId",
                table: "PullRequests");

            migrationBuilder.DropColumn(
                name: "DefaultReviewerUserId",
                table: "AspNetUsers");
        }
    }
}
