using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DalcoBackend.Migrations
{
    /// <inheritdoc />
    public partial class ConsistencyFixes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Keep one row per (TaskId, UserId) so the new unique index can be created.
            migrationBuilder.Sql(
                "DELETE FROM \"TaskUsers\" WHERE \"Id\" NOT IN " +
                "(SELECT MIN(\"Id\") FROM \"TaskUsers\" GROUP BY \"TaskId\", \"UserId\");");

            // Usernames and emails are now stored trimmed and lower-cased (case-insensitive login).
            // Rows whose normalized value would collide with another user are left unchanged.
            migrationBuilder.Sql(
                "UPDATE \"Users\" SET \"Username\" = lower(trim(\"Username\")) WHERE NOT EXISTS " +
                "(SELECT 1 FROM \"Users\" o WHERE o.\"Id\" <> \"Users\".\"Id\" " +
                "AND lower(trim(o.\"Username\")) = lower(trim(\"Users\".\"Username\")));");
            migrationBuilder.Sql(
                "UPDATE \"Users\" SET \"Email\" = lower(trim(\"Email\")) WHERE NOT EXISTS " +
                "(SELECT 1 FROM \"Users\" o WHERE o.\"Id\" <> \"Users\".\"Id\" " +
                "AND lower(trim(o.\"Email\")) = lower(trim(\"Users\".\"Email\")));");

            migrationBuilder.DropForeignKey(
                name: "FK_Tasks_Users_SupervisorId",
                table: "Tasks");

            migrationBuilder.DropIndex(
                name: "IX_TaskUsers_TaskId",
                table: "TaskUsers");

            migrationBuilder.RenameColumn(
                name: "AIintegration",
                table: "Projects",
                newName: "AiIntegration");

            migrationBuilder.RenameColumn(
                name: "WorkerVisable",
                table: "Projects",
                newName: "WorkerVisible");

            migrationBuilder.RenameColumn(
                name: "SupervisorVisable",
                table: "Projects",
                newName: "SupervisorVisible");

            migrationBuilder.AlterColumn<int>(
                name: "SupervisorId",
                table: "Tasks",
                type: "INTEGER",
                nullable: true,
                oldClrType: typeof(int),
                oldType: "INTEGER");

            migrationBuilder.CreateIndex(
                name: "IX_TaskUsers_TaskId_UserId",
                table: "TaskUsers",
                columns: new[] { "TaskId", "UserId" },
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_Tasks_Users_SupervisorId",
                table: "Tasks",
                column: "SupervisorId",
                principalTable: "Users",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Tasks_Users_SupervisorId",
                table: "Tasks");

            migrationBuilder.DropIndex(
                name: "IX_TaskUsers_TaskId_UserId",
                table: "TaskUsers");

            migrationBuilder.RenameColumn(
                name: "AiIntegration",
                table: "Projects",
                newName: "AIintegration");

            migrationBuilder.RenameColumn(
                name: "WorkerVisible",
                table: "Projects",
                newName: "WorkerVisable");

            migrationBuilder.RenameColumn(
                name: "SupervisorVisible",
                table: "Projects",
                newName: "SupervisorVisable");

            migrationBuilder.AlterColumn<int>(
                name: "SupervisorId",
                table: "Tasks",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0,
                oldClrType: typeof(int),
                oldType: "INTEGER",
                oldNullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_TaskUsers_TaskId",
                table: "TaskUsers",
                column: "TaskId");

            migrationBuilder.AddForeignKey(
                name: "FK_Tasks_Users_SupervisorId",
                table: "Tasks",
                column: "SupervisorId",
                principalTable: "Users",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);
        }
    }
}
