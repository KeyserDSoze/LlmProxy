using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable
namespace LlmProxy.Infrastructure.Persistence.Migrations;

[DbContext(typeof(GatewayDbContext))]
[Migration("20261130090000_AddAsyncJobs")]
public sealed class AddAsyncJobs : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "async_jobs",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                OwnerKey = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                Path = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                LogicalModel = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: true),
                Status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                CreatedAtUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                CompletedAtUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                ExpiresAtUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                InstanceId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                ResultStatusCode = table.Column<int>(type: "integer", nullable: true),
                ResultContentType = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                ResultHeadersJson = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                ResultCiphertext = table.Column<byte[]>(type: "bytea", nullable: true),
                ResultLength = table.Column<long>(type: "bigint", nullable: true),
                ErrorCode = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true)
            },
            constraints: table => table.PrimaryKey("PK_async_jobs", x => x.Id));
        migrationBuilder.CreateIndex(name: "IX_async_jobs_OwnerKey_CreatedAtUtc", table: "async_jobs", columns: new[] { "OwnerKey", "CreatedAtUtc" });
        migrationBuilder.CreateIndex(name: "IX_async_jobs_ExpiresAtUtc", table: "async_jobs", column: "ExpiresAtUtc");
    }

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.DropTable("async_jobs");
}
