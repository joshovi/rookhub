using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RookHub.Api.Migrations
{
    /// <inheritdoc />
    public partial class RepertoireGroupAccess : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Idempotent: ein abgebrochener Lauf lässt sich wiederholen.
            migrationBuilder.Sql(@"CREATE TABLE IF NOT EXISTS `RepertoireGroupAccesses` (
    `RepertoireId` int NOT NULL,
    `GroupId` int NOT NULL,
    CONSTRAINT `PK_RepertoireGroupAccesses` PRIMARY KEY (`RepertoireId`, `GroupId`),
    KEY `IX_RepertoireGroupAccesses_GroupId` (`GroupId`),
    CONSTRAINT `FK_RepertoireGroupAccesses_Groups_GroupId` FOREIGN KEY (`GroupId`) REFERENCES `Groups` (`Id`) ON DELETE CASCADE,
    CONSTRAINT `FK_RepertoireGroupAccesses_Repertoires_RepertoireId` FOREIGN KEY (`RepertoireId`) REFERENCES `Repertoires` (`Id`) ON DELETE CASCADE
) CHARACTER SET=utf8mb4;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "RepertoireGroupAccesses");
        }
    }
}
