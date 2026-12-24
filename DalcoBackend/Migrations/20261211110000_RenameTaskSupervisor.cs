using DalcoBackend.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DalcoBackend.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration("20261211110000_renameTaskSupervisor")]
public partial class RenameTaskSupervisor : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.RenameColumn(
            name: "UserId",
            table: "Tasks",
            newName: "SupervisorId");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.RenameColumn(
            name: "SupervisorId",
            table: "Tasks",
            newName: "UserId");
    }
}