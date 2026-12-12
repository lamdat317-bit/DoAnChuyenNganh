using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DACN.Migrations
{
    /// <inheritdoc />
    public partial class SharedGroundCourts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "CourtLinks",
                columns: table => new
                {
                    CourtId = table.Column<int>(type: "int", nullable: false),
                    LinkedCourtId = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CourtLinks", x => new { x.CourtId, x.LinkedCourtId });
                    table.CheckConstraint("CK_CourtLinks_Order", "[CourtId] < [LinkedCourtId]");
                    table.ForeignKey(
                        name: "FK_CourtLinks_Courts_CourtId",
                        column: x => x.CourtId,
                        principalTable: "Courts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_CourtLinks_Courts_LinkedCourtId",
                        column: x => x.LinkedCourtId,
                        principalTable: "Courts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_CourtLinks_LinkedCourtId",
                table: "CourtLinks",
                column: "LinkedCourtId");

            // Cụm sân mẫu đã có "Sân 7 (ghép)" từ trước: liên kết với 2 sân 5 tạo nên nó.
            // Database mới tạo chưa có dữ liệu ở bước này, SampleFacilitySeeder sẽ tự liên kết khi thêm dữ liệu mẫu.
            migrationBuilder.Sql(@"
INSERT INTO CourtLinks (CourtId, LinkedCourtId)
SELECT IIF(a.Id < b.Id, a.Id, b.Id), IIF(a.Id < b.Id, b.Id, a.Id)
FROM Courts a
JOIN Courts b ON b.FacilityId = a.FacilityId
JOIN Facilities f ON f.Id = a.FacilityId
WHERE f.Name = N'Sân Bóng Đá Mini Thành Công' AND a.Name = N'Sân 7 (ghép)' AND b.Name IN (N'Sân 5 số 1', N'Sân 5 số 2');");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "CourtLinks");
        }
    }
}
