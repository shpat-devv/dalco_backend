using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DalcoBackend.Migrations
{
    /// <inheritdoc />
    public partial class AddTaskNotifications : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "NextUpdateDueAt",
                table: "Tasks",
                type: "TEXT",
                nullable: true);

            // Existing open tasks start a full period now, rather than all being overdue at once.
            migrationBuilder.Sql("""
                UPDATE Tasks
                SET NextUpdateDueAt = strftime('%Y-%m-%d %H:%M:%S', 'now', '+' || UpdateFrequency || ' days')
                WHERE Completed = 0;
                """);

            migrationBuilder.CreateTable(
                name: "TaskNotifications",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    TaskUserId = table.Column<int>(type: "INTEGER", nullable: false),
                    DueAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                    ReadAt = table.Column<DateTime>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TaskNotifications", x => x.Id);
                    table.ForeignKey(
                        name: "FK_TaskNotifications_TaskUsers_TaskUserId",
                        column: x => x.TaskUserId,
                        principalTable: "TaskUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Tasks_NextUpdateDueAt",
                table: "Tasks",
                column: "NextUpdateDueAt");

            migrationBuilder.CreateIndex(
                name: "IX_TaskNotifications_TaskUserId",
                table: "TaskNotifications",
                column: "TaskUserId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "TaskNotifications");

            migrationBuilder.DropIndex(
                name: "IX_Tasks_NextUpdateDueAt",
                table: "Tasks");

            migrationBuilder.DropColumn(
                name: "NextUpdateDueAt",
                table: "Tasks");
        }
    }
}
