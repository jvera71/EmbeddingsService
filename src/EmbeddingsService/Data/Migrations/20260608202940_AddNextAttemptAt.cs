using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EmbeddingsService.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddNextAttemptAt : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "NextAttemptAt",
                table: "Jobs",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.CreateIndex(
                name: "IX_Jobs_Status_NextAttemptAt",
                table: "Jobs",
                columns: new[] { "Status", "NextAttemptAt" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Jobs_Status_NextAttemptAt",
                table: "Jobs");

            migrationBuilder.DropColumn(
                name: "NextAttemptAt",
                table: "Jobs");
        }
    }
}
