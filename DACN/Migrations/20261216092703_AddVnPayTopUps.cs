using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DACN.Migrations
{
    /// <inheritdoc />
    public partial class AddVnPayTopUps : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "VnPayTopUps",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    TxnRef = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: false),
                    UserId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: false),
                    Amount = table.Column<long>(type: "bigint", nullable: false),
                    Status = table.Column<int>(type: "int", nullable: false),
                    ReturnUrl = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    ResponseCode = table.Column<string>(type: "nvarchar(10)", maxLength: 10, nullable: true),
                    TransactionStatus = table.Column<string>(type: "nvarchar(10)", maxLength: 10, nullable: true),
                    VnpTransactionNo = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: true),
                    BankCode = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: true),
                    BankTransactionId = table.Column<long>(type: "bigint", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    CompletedAt = table.Column<DateTime>(type: "datetime2", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_VnPayTopUps", x => x.Id);
                    table.CheckConstraint("CK_VnPayTopUps_Amount_Positive", "[Amount] > 0");
                    table.ForeignKey(
                        name: "FK_VnPayTopUps_AspNetUsers_UserId",
                        column: x => x.UserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_VnPayTopUps_BankTransactions_BankTransactionId",
                        column: x => x.BankTransactionId,
                        principalTable: "BankTransactions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_VnPayTopUps_BankTransactionId",
                table: "VnPayTopUps",
                column: "BankTransactionId");

            migrationBuilder.CreateIndex(
                name: "IX_VnPayTopUps_TxnRef",
                table: "VnPayTopUps",
                column: "TxnRef",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_VnPayTopUps_UserId_CreatedAt",
                table: "VnPayTopUps",
                columns: new[] { "UserId", "CreatedAt" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "VnPayTopUps");
        }
    }
}
