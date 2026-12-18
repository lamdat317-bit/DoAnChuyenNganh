using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DACN.Migrations
{
    /// <inheritdoc />
    public partial class RemoveLegacyTransferProofAndProfiles : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Bỏ luồng "gửi biên lai chuyển khoản, chủ sân xác nhận tay" (thanh toán nay chỉ qua ví / VNPay / tiền mặt tại quầy).
            // Chuyển dữ liệu cũ sang trạng thái còn dùng TRƯỚC khi xóa cột, để không đơn nào mang giá trị enum không còn tồn tại:
            // - Đơn đã hủy mà biên lai chưa được xác nhận: khách có thể đã chuyển tiền → Chờ hoàn tiền toàn bộ (giống job tự hủy cũ).
            // - Đơn chưa hủy: chưa ai xác nhận đã nhận tiền → Chưa thanh toán, vẫn giữ chỗ (Đã xác nhận), chủ sân kiểm tra / thu tại quầy.
            // - Nhật ký thao tác cũ (xác nhận / từ chối biên lai) đổi sang hành động tương đương, ghi rõ nguồn gốc trong ghi chú.
            migrationBuilder.Sql(@"
UPDATE Bookings SET PaymentStatus = 4, RefundAmount = TotalAmount
WHERE PaymentStatus = 3 AND Status = 3;

UPDATE Bookings SET PaymentStatus = 1,
    Status = CASE WHEN Status = 1 THEN 2 ELSE Status END,
    PaymentNote = N'Biên lai chuyển khoản (hình thức cũ) chưa được xác nhận: kiểm tra tài khoản hoặc thu tiền tại quầy.'
WHERE PaymentStatus = 3;

UPDATE BookingLogs SET Action = 3, Note = LEFT(CONCAT(N'[Xác nhận chuyển khoản] ', Note), 500) WHERE Action = 4;
UPDATE BookingLogs SET Action = 11, Note = LEFT(CONCAT(N'[Từ chối biên lai] ', Note), 500) WHERE Action = 5;
");

            migrationBuilder.DropTable(
                name: "BookingPaymentProofs");

            migrationBuilder.DropTable(
                name: "CustomerProfiles");

            migrationBuilder.DropColumn(
                name: "PaymentProofImage",
                table: "Bookings");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "PaymentProofImage",
                table: "Bookings",
                type: "nvarchar(max)",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "BookingPaymentProofs",
                columns: table => new
                {
                    BookingId = table.Column<int>(type: "int", nullable: false),
                    ContentType = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    Data = table.Column<byte[]>(type: "varbinary(max)", nullable: false),
                    OriginalFileName = table.Column<string>(type: "nvarchar(255)", maxLength: 255, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BookingPaymentProofs", x => x.BookingId);
                    table.ForeignKey(
                        name: "FK_BookingPaymentProofs_Bookings_BookingId",
                        column: x => x.BookingId,
                        principalTable: "Bookings",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "CustomerProfiles",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    ApplicationUserId = table.Column<string>(type: "nvarchar(450)", nullable: false),
                    LastUpdatedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    TotalBookingsCount = table.Column<int>(type: "int", nullable: false),
                    TotalSpentAmount = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    VipTier = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CustomerProfiles", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CustomerProfiles_AspNetUsers_ApplicationUserId",
                        column: x => x.ApplicationUserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_CustomerProfiles_ApplicationUserId",
                table: "CustomerProfiles",
                column: "ApplicationUserId",
                unique: true);
        }
    }
}
