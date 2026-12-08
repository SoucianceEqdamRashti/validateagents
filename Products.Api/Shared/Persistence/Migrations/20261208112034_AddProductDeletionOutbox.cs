using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Products.Api.Shared.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddProductDeletionOutbox : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ProductDeletionOutbox",
                columns: table => new
                {
                    EventId = table.Column<Guid>(type: "uuid", nullable: false),
                    ProductId = table.Column<int>(type: "integer", nullable: false),
                    ProductVersion = table.Column<long>(type: "bigint", nullable: false),
                    OccurredAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "statement_timestamp()"),
                    RequestTraceParent = table.Column<string>(type: "character varying(55)", maxLength: 55, nullable: true),
                    AvailableAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "statement_timestamp()"),
                    ClaimToken = table.Column<Guid>(type: "uuid", nullable: true),
                    AttemptCount = table.Column<long>(type: "bigint", nullable: false),
                    PublishedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProductDeletionOutbox", x => x.EventId);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ProductDeletionOutbox_AvailableAt_EventId",
                table: "ProductDeletionOutbox",
                columns: new[] { "AvailableAt", "EventId" },
                filter: "\"PublishedAt\" IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_ProductDeletionOutbox_ProductId",
                table: "ProductDeletionOutbox",
                column: "ProductId",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ProductDeletionOutbox");
        }
    }
}
