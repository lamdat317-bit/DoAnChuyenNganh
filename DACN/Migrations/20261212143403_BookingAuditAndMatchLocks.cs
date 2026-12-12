using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DACN.Migrations
{
    /// <inheritdoc />
    public partial class BookingAuditAndMatchLocks : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_MatchJoinRequests_MatchPostId_UserId",
                table: "MatchJoinRequests");

            migrationBuilder.AddColumn<byte[]>(
                name: "RowVersion",
                table: "MatchPosts",
                type: "rowversion",
                rowVersion: true,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "NoShowAt",
                table: "Bookings",
                type: "datetime2",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "BookingLogs",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    BookingId = table.Column<int>(type: "int", nullable: false),
                    Action = table.Column<int>(type: "int", nullable: false),
                    ActorId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: true),
                    ActorName = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    Note = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BookingLogs", x => x.Id);
                    table.ForeignKey(
                        name: "FK_BookingLogs_Bookings_BookingId",
                        column: x => x.BookingId,
                        principalTable: "Bookings",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            // Trước đây bấm gửi nhiều lần có thể tạo 2 yêu cầu của cùng 1 người vào 1 kèo: dọn trước khi tạo chỉ mục duy nhất.
            // Giữ yêu cầu đã được nhận, rồi tới đang chờ, rồi tới mới nhất. Người bị nhận 2 lần thì trả lại chỗ đã cộng dư.
            migrationBuilder.Sql(@"
SELECT Id, MatchPostId, Status
INTO #DuplicateRequests
FROM (
    SELECT Id, MatchPostId, Status,
           ROW_NUMBER() OVER (PARTITION BY MatchPostId, UserId
                              ORDER BY CASE Status WHEN 2 THEN 0 WHEN 1 THEN 1 ELSE 2 END, CreatedAt DESC, Id DESC) AS rn
    FROM MatchJoinRequests
) ranked
WHERE rn > 1;

UPDATE p
SET CurrentSlots = CASE WHEN p.CurrentSlots - d.Extra < 1 THEN 1 ELSE p.CurrentSlots - d.Extra END
FROM MatchPosts p
JOIN (SELECT MatchPostId, COUNT(*) AS Extra FROM #DuplicateRequests WHERE Status = 2 GROUP BY MatchPostId) d ON d.MatchPostId = p.Id
WHERE p.PostType = 1;

DELETE r FROM MatchJoinRequests r JOIN #DuplicateRequests d ON d.Id = r.Id;
DROP TABLE #DuplicateRequests;");

            migrationBuilder.CreateIndex(
                name: "IX_MatchJoinRequests_MatchPostId_UserId",
                table: "MatchJoinRequests",
                columns: new[] { "MatchPostId", "UserId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_BookingLogs_BookingId_Id",
                table: "BookingLogs",
                columns: new[] { "BookingId", "Id" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "BookingLogs");

            migrationBuilder.DropIndex(
                name: "IX_MatchJoinRequests_MatchPostId_UserId",
                table: "MatchJoinRequests");

            migrationBuilder.DropColumn(
                name: "RowVersion",
                table: "MatchPosts");

            migrationBuilder.DropColumn(
                name: "NoShowAt",
                table: "Bookings");

            migrationBuilder.CreateIndex(
                name: "IX_MatchJoinRequests_MatchPostId_UserId",
                table: "MatchJoinRequests",
                columns: new[] { "MatchPostId", "UserId" });
        }
    }
}
