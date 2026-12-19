using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Zytter.Server.Migrations
{
    /// <inheritdoc />
    public partial class AddHeroRatings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "HeroRatings",
                columns: table => new
                {
                    HeroId = table.Column<int>(type: "INTEGER", nullable: false),
                    Play = table.Column<int>(type: "INTEGER", nullable: false),
                    Ban = table.Column<int>(type: "INTEGER", nullable: false),
                    Pick = table.Column<int>(type: "INTEGER", nullable: false),
                    Win = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_HeroRatings", x => x.HeroId);
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "HeroRatings");
        }
    }
}
