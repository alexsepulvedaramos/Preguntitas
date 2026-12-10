using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace VayaPreguntita.API.Migrations
{
    /// <inheritdoc />
    public partial class AddQuestionExtras : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "CapsuleOpenedAt",
                table: "DailyEntries",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "ResultsHiddenUntil",
                table: "DailyEntries",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_DailyEntries_ResultsHiddenUntil",
                table: "DailyEntries",
                column: "ResultsHiddenUntil",
                filter: "\"ResultsHiddenUntil\" IS NOT NULL AND \"CapsuleOpenedAt\" IS NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_DailyEntries_ResultsHiddenUntil",
                table: "DailyEntries");

            migrationBuilder.DropColumn(
                name: "CapsuleOpenedAt",
                table: "DailyEntries");

            migrationBuilder.DropColumn(
                name: "ResultsHiddenUntil",
                table: "DailyEntries");
        }
    }
}
