using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DACN.Migrations
{
    /// <summary>
    /// Bỏ chức năng báo Telegram cho Chủ sân: xóa bảng NotificationConfigs (Bot Token / Chat ID từng cụm sân).
    /// Thông báo cho Chủ sân / Quản lý sân vẫn hiện ở chuông trên thanh menu; khách vẫn nhận email.
    /// </summary>
    public partial class RemoveTelegramNotificationConfig : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "NotificationConfigs");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "NotificationConfigs",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    FacilityId = table.Column<int>(type: "int", nullable: false),
                    NotifyOnNewBooking = table.Column<bool>(type: "bit", nullable: false),
                    TelegramBotToken = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    TelegramChatId = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    ZaloOaToken = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_NotificationConfigs", x => x.Id);
                    table.ForeignKey(
                        name: "FK_NotificationConfigs_Facilities_FacilityId",
                        column: x => x.FacilityId,
                        principalTable: "Facilities",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_NotificationConfigs_FacilityId",
                table: "NotificationConfigs",
                column: "FacilityId",
                unique: true);
        }
    }
}
