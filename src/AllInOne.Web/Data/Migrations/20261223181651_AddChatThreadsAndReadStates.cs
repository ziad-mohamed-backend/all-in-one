using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AllInOne.Web.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddChatThreadsAndReadStates : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "ParentMessageId",
                table: "ChatMessages",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "ChatReadStates",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    UserId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: false),
                    ConversationKey = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: false),
                    LastReadAt = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ChatReadStates", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ChatMessages_ParentMessageId_CreatedAt",
                table: "ChatMessages",
                columns: new[] { "ParentMessageId", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_ChatReadStates_UserId_ConversationKey",
                table: "ChatReadStates",
                columns: new[] { "UserId", "ConversationKey" },
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_ChatMessages_ChatMessages_ParentMessageId",
                table: "ChatMessages",
                column: "ParentMessageId",
                principalTable: "ChatMessages",
                principalColumn: "Id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_ChatMessages_ChatMessages_ParentMessageId",
                table: "ChatMessages");

            migrationBuilder.DropTable(
                name: "ChatReadStates");

            migrationBuilder.DropIndex(
                name: "IX_ChatMessages_ParentMessageId_CreatedAt",
                table: "ChatMessages");

            migrationBuilder.DropColumn(
                name: "ParentMessageId",
                table: "ChatMessages");
        }
    }
}
