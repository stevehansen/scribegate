using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Scribegate.Data.Migrations
{
    /// <inheritdoc />
    public partial class FilterDocumentPathUniqueIndexToLive : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Documents_RepositoryId_Path",
                table: "Documents");

            migrationBuilder.CreateIndex(
                name: "IX_Documents_RepositoryId_Path",
                table: "Documents",
                columns: new[] { "RepositoryId", "Path" },
                unique: true,
                filter: "\"IsArchived\" = 0");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Documents_RepositoryId_Path",
                table: "Documents");

            migrationBuilder.CreateIndex(
                name: "IX_Documents_RepositoryId_Path",
                table: "Documents",
                columns: new[] { "RepositoryId", "Path" },
                unique: true);
        }
    }
}
