using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Zytter.Server.Migrations
{
    /// <inheritdoc />
    public partial class AddMatchSettlement : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<double>(
                name: "AdrA",
                table: "MatchRecords",
                type: "REAL",
                nullable: false,
                defaultValue: 0.0);

            migrationBuilder.AddColumn<double>(
                name: "AdrB",
                table: "MatchRecords",
                type: "REAL",
                nullable: false,
                defaultValue: 0.0);

            migrationBuilder.AddColumn<string>(
                name: "BansA",
                table: "MatchRecords",
                type: "TEXT",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "BansB",
                table: "MatchRecords",
                type: "TEXT",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<int>(
                name: "DeathsA",
                table: "MatchRecords",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "DeathsB",
                table: "MatchRecords",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "EloA",
                table: "MatchRecords",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "EloB",
                table: "MatchRecords",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "EloDeltaA",
                table: "MatchRecords",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "EloDeltaB",
                table: "MatchRecords",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "HostIp",
                table: "MatchRecords",
                type: "TEXT",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<int>(
                name: "KillsA",
                table: "MatchRecords",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "KillsB",
                table: "MatchRecords",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "PicksA",
                table: "MatchRecords",
                type: "TEXT",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "PicksB",
                table: "MatchRecords",
                type: "TEXT",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<int>(
                name: "PlacementsLeftA",
                table: "MatchRecords",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "PlacementsLeftB",
                table: "MatchRecords",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<long>(
                name: "PlayerAAccountId",
                table: "MatchRecords",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PlayerAName",
                table: "MatchRecords",
                type: "TEXT",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<long>(
                name: "PlayerBAccountId",
                table: "MatchRecords",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PlayerBName",
                table: "MatchRecords",
                type: "TEXT",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<double>(
                name: "RatingA",
                table: "MatchRecords",
                type: "REAL",
                nullable: false,
                defaultValue: 0.0);

            migrationBuilder.AddColumn<double>(
                name: "RatingAfterA",
                table: "MatchRecords",
                type: "REAL",
                nullable: false,
                defaultValue: 0.0);

            migrationBuilder.AddColumn<double>(
                name: "RatingAfterB",
                table: "MatchRecords",
                type: "REAL",
                nullable: false,
                defaultValue: 0.0);

            migrationBuilder.AddColumn<double>(
                name: "RatingB",
                table: "MatchRecords",
                type: "REAL",
                nullable: false,
                defaultValue: 0.0);

            migrationBuilder.AddColumn<Guid>(
                name: "RoomId",
                table: "MatchRecords",
                type: "TEXT",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"));

            migrationBuilder.AddColumn<string>(
                name: "ServerName",
                table: "MatchRecords",
                type: "TEXT",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "BestRank",
                table: "Accounts",
                type: "TEXT",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<double>(
                name: "BestRating",
                table: "Accounts",
                type: "REAL",
                nullable: false,
                defaultValue: 0.0);

            migrationBuilder.AddColumn<double>(
                name: "Rating",
                table: "Accounts",
                type: "REAL",
                nullable: false,
                defaultValue: 0.0);

            migrationBuilder.CreateIndex(
                name: "IX_MatchRecords_RoomId",
                table: "MatchRecords",
                column: "RoomId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_MatchRecords_RoomId",
                table: "MatchRecords");

            migrationBuilder.DropColumn(
                name: "AdrA",
                table: "MatchRecords");

            migrationBuilder.DropColumn(
                name: "AdrB",
                table: "MatchRecords");

            migrationBuilder.DropColumn(
                name: "BansA",
                table: "MatchRecords");

            migrationBuilder.DropColumn(
                name: "BansB",
                table: "MatchRecords");

            migrationBuilder.DropColumn(
                name: "DeathsA",
                table: "MatchRecords");

            migrationBuilder.DropColumn(
                name: "DeathsB",
                table: "MatchRecords");

            migrationBuilder.DropColumn(
                name: "EloA",
                table: "MatchRecords");

            migrationBuilder.DropColumn(
                name: "EloB",
                table: "MatchRecords");

            migrationBuilder.DropColumn(
                name: "EloDeltaA",
                table: "MatchRecords");

            migrationBuilder.DropColumn(
                name: "EloDeltaB",
                table: "MatchRecords");

            migrationBuilder.DropColumn(
                name: "HostIp",
                table: "MatchRecords");

            migrationBuilder.DropColumn(
                name: "KillsA",
                table: "MatchRecords");

            migrationBuilder.DropColumn(
                name: "KillsB",
                table: "MatchRecords");

            migrationBuilder.DropColumn(
                name: "PicksA",
                table: "MatchRecords");

            migrationBuilder.DropColumn(
                name: "PicksB",
                table: "MatchRecords");

            migrationBuilder.DropColumn(
                name: "PlacementsLeftA",
                table: "MatchRecords");

            migrationBuilder.DropColumn(
                name: "PlacementsLeftB",
                table: "MatchRecords");

            migrationBuilder.DropColumn(
                name: "PlayerAAccountId",
                table: "MatchRecords");

            migrationBuilder.DropColumn(
                name: "PlayerAName",
                table: "MatchRecords");

            migrationBuilder.DropColumn(
                name: "PlayerBAccountId",
                table: "MatchRecords");

            migrationBuilder.DropColumn(
                name: "PlayerBName",
                table: "MatchRecords");

            migrationBuilder.DropColumn(
                name: "RatingA",
                table: "MatchRecords");

            migrationBuilder.DropColumn(
                name: "RatingAfterA",
                table: "MatchRecords");

            migrationBuilder.DropColumn(
                name: "RatingAfterB",
                table: "MatchRecords");

            migrationBuilder.DropColumn(
                name: "RatingB",
                table: "MatchRecords");

            migrationBuilder.DropColumn(
                name: "RoomId",
                table: "MatchRecords");

            migrationBuilder.DropColumn(
                name: "ServerName",
                table: "MatchRecords");

            migrationBuilder.DropColumn(
                name: "BestRank",
                table: "Accounts");

            migrationBuilder.DropColumn(
                name: "BestRating",
                table: "Accounts");

            migrationBuilder.DropColumn(
                name: "Rating",
                table: "Accounts");
        }
    }
}
