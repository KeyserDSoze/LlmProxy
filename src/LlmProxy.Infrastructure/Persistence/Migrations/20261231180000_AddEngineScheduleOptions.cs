using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable
namespace LlmProxy.Infrastructure.Persistence.Migrations;

[DbContext(typeof(GatewayDbContext))]
[Migration("20261231180000_AddEngineScheduleOptions")]
public sealed class AddEngineScheduleOptions : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(name: "Frequency", table: "runtime_engine_policies",
            type: "character varying(10)", maxLength: 10, nullable: false, defaultValue: "daily");
        migrationBuilder.AddColumn<int>(name: "IntervalMinutes", table: "runtime_engine_policies",
            type: "integer", nullable: false, defaultValue: 60);
        migrationBuilder.AddColumn<int>(name: "Weekday", table: "runtime_engine_policies",
            type: "integer", nullable: false, defaultValue: 0);
        migrationBuilder.AddColumn<bool>(name: "CheckOnly", table: "runtime_engine_policies",
            type: "boolean", nullable: false, defaultValue: false);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        foreach (var column in new[] { "Frequency", "IntervalMinutes", "Weekday", "CheckOnly" })
            migrationBuilder.DropColumn(column, "runtime_engine_policies");
    }
}
