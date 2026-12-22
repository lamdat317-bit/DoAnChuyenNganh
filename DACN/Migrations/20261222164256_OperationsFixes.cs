using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DACN.Migrations
{
    /// <inheritdoc />
    public partial class OperationsFixes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_BankTransactions_BookingId_Type",
                table: "BankTransactions");

            migrationBuilder.AddColumn<DateTime>(
                name: "ExpiresAt",
                table: "VnPayTopUps",
                type: "datetime2",
                nullable: false,
                defaultValue: new DateTime(1, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified));

            migrationBuilder.AddColumn<string>(
                name: "RemovalRequestReason",
                table: "Reviews",
                type: "nvarchar(300)",
                maxLength: 300,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "RemovalRequestedAt",
                table: "Reviews",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "RemovalRequestedById",
                table: "Reviews",
                type: "nvarchar(450)",
                maxLength: 450,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "CourtType",
                table: "Courts",
                type: "nvarchar(50)",
                maxLength: 50,
                nullable: false,
                defaultValue: "Tiêu chuẩn");

            migrationBuilder.AddColumn<decimal>(
                name: "ListedAmount",
                table: "Bookings",
                type: "decimal(18,2)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PriceReason",
                table: "Bookings",
                type: "nvarchar(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "Amount",
                table: "BookingLogs",
                type: "decimal(18,2)",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "WalletWithdrawals",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    UserId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: false),
                    Amount = table.Column<long>(type: "bigint", nullable: false),
                    BankName = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    BankAccountNo = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: false),
                    BankAccountName = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    Status = table.Column<int>(type: "int", nullable: false),
                    HoldTransactionId = table.Column<long>(type: "bigint", nullable: false),
                    ReturnTransactionId = table.Column<long>(type: "bigint", nullable: true),
                    Note = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    ProcessedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    ProcessedById = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WalletWithdrawals", x => x.Id);
                    table.CheckConstraint("CK_WalletWithdrawals_Amount_Positive", "[Amount] > 0");
                    table.ForeignKey(
                        name: "FK_WalletWithdrawals_AspNetUsers_UserId",
                        column: x => x.UserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_WalletWithdrawals_BankTransactions_HoldTransactionId",
                        column: x => x.HoldTransactionId,
                        principalTable: "BankTransactions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_WalletWithdrawals_BankTransactions_ReturnTransactionId",
                        column: x => x.ReturnTransactionId,
                        principalTable: "BankTransactions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_BankTransactions_BookingId_Type",
                table: "BankTransactions",
                columns: new[] { "BookingId", "Type" },
                unique: true,
                filter: "[BookingId] IS NOT NULL AND [Type] IN (2, 3)");

            migrationBuilder.CreateIndex(
                name: "IX_WalletWithdrawals_HoldTransactionId",
                table: "WalletWithdrawals",
                column: "HoldTransactionId");

            migrationBuilder.CreateIndex(
                name: "IX_WalletWithdrawals_OnePending",
                table: "WalletWithdrawals",
                column: "UserId",
                unique: true,
                filter: "[Status] = 1");

            migrationBuilder.CreateIndex(
                name: "IX_WalletWithdrawals_ReturnTransactionId",
                table: "WalletWithdrawals",
                column: "ReturnTransactionId");

            migrationBuilder.CreateIndex(
                name: "IX_WalletWithdrawals_Status_CreatedAt",
                table: "WalletWithdrawals",
                columns: new[] { "Status", "CreatedAt" });
            // Dữ liệu có sẵn: đoán loại sân từ tên (cùng quy tắc với CourtTypes.FromName), giữ hạn 15 phút của các lần nạp cũ
            // và ghi số tiền cho các lần thu tiền mặt trước đây để trang Tiền mặt tra được cả ngày cũ.
            migrationBuilder.Sql(@"
UPDATE c SET CourtType = CASE
    WHEN c.Name LIKE N'%VIP%' THEN N'VIP'
    WHEN s.Name LIKE N'%bóng đá%' AND c.Name LIKE N'Sân 5%' THEN N'Sân 5 người'
    WHEN s.Name LIKE N'%bóng đá%' AND c.Name LIKE N'Sân 7%' THEN N'Sân 7 người'
    ELSE c.CourtType END
FROM Courts c JOIN Facilities f ON f.Id = c.FacilityId JOIN SportTypes s ON s.Id = f.SportTypeId;");
            migrationBuilder.Sql("UPDATE VnPayTopUps SET ExpiresAt = DATEADD(minute, 15, CreatedAt);");
            migrationBuilder.Sql("UPDATE l SET Amount = b.TotalAmount FROM BookingLogs l JOIN Bookings b ON b.Id = l.BookingId WHERE l.Action = 3;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "WalletWithdrawals");

            migrationBuilder.DropIndex(
                name: "IX_BankTransactions_BookingId_Type",
                table: "BankTransactions");

            migrationBuilder.DropColumn(
                name: "ExpiresAt",
                table: "VnPayTopUps");

            migrationBuilder.DropColumn(
                name: "RemovalRequestReason",
                table: "Reviews");

            migrationBuilder.DropColumn(
                name: "RemovalRequestedAt",
                table: "Reviews");

            migrationBuilder.DropColumn(
                name: "RemovalRequestedById",
                table: "Reviews");

            migrationBuilder.DropColumn(
                name: "CourtType",
                table: "Courts");

            migrationBuilder.DropColumn(
                name: "ListedAmount",
                table: "Bookings");

            migrationBuilder.DropColumn(
                name: "PriceReason",
                table: "Bookings");

            migrationBuilder.DropColumn(
                name: "Amount",
                table: "BookingLogs");

            migrationBuilder.CreateIndex(
                name: "IX_BankTransactions_BookingId_Type",
                table: "BankTransactions",
                columns: new[] { "BookingId", "Type" },
                unique: true,
                filter: "[BookingId] IS NOT NULL");
        }
    }
}
