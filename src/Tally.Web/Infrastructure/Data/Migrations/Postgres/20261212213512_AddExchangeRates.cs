using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace Tally.Web.Infrastructure.Data.Migrations.Postgres
{
    /// <inheritdoc />
    public partial class AddExchangeRates : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ExchangeRates",
                columns: table => new
                {
                    Currency = table.Column<string>(type: "character(3)", fixedLength: true, maxLength: 3, nullable: false),
                    BaseCurrency = table.Column<string>(type: "character(3)", fixedLength: true, maxLength: 3, nullable: false),
                    RateToBase = table.Column<decimal>(type: "numeric(18,8)", precision: 18, scale: 8, nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedById = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ExchangeRates", x => x.Currency);
                });

            migrationBuilder.InsertData(
                table: "ExchangeRates",
                columns: new[] { "Currency", "BaseCurrency", "RateToBase", "UpdatedAtUtc", "UpdatedById" },
                values: new object[,]
                {
                    { "AUD", "USD", 0.66m, new DateTime(2026, 12, 12, 0, 0, 0, 0, DateTimeKind.Utc), null },
                    { "CAD", "USD", 0.72m, new DateTime(2026, 12, 12, 0, 0, 0, 0, DateTimeKind.Utc), null },
                    { "EUR", "USD", 1.10m, new DateTime(2026, 12, 12, 0, 0, 0, 0, DateTimeKind.Utc), null },
                    { "GBP", "USD", 1.27m, new DateTime(2026, 12, 12, 0, 0, 0, 0, DateTimeKind.Utc), null },
                    { "JPY", "USD", 0.0067m, new DateTime(2026, 12, 12, 0, 0, 0, 0, DateTimeKind.Utc), null },
                    { "USD", "USD", 1m, new DateTime(2026, 12, 12, 0, 0, 0, 0, DateTimeKind.Utc), null }
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ExchangeRates");
        }
    }
}
