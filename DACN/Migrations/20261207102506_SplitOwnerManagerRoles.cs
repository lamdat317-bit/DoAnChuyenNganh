using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DACN.Migrations
{
    /// <inheritdoc />
    public partial class SplitOwnerManagerRoles : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "FacilityStaffs",
                columns: table => new
                {
                    FacilityId = table.Column<int>(type: "int", nullable: false),
                    UserId = table.Column<string>(type: "nvarchar(450)", nullable: false),
                    AssignedAt = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FacilityStaffs", x => new { x.FacilityId, x.UserId });
                    table.ForeignKey(
                        name: "FK_FacilityStaffs_AspNetUsers_UserId",
                        column: x => x.UserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_FacilityStaffs_Facilities_FacilityId",
                        column: x => x.FacilityId,
                        principalTable: "Facilities",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_FacilityStaffs_UserId",
                table: "FacilityStaffs",
                column: "UserId");

            // Mô hình phân quyền mới: Khách hàng (1) / Quản lý sân (2) / Chủ sân (3).
            // Chủ sân cũ (2 = FacilityOwner) lên Chủ sân mới (3); Admin cũ (3) giữ nguyên giá trị => cũng là Chủ sân.
            migrationBuilder.Sql("UPDATE AspNetUsers SET Role = 3 WHERE Role = 2");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Trả lại tương đối: người sở hữu cụm sân về Chủ sân cũ (2), Quản lý sân về Khách hàng (1)
            migrationBuilder.Sql("UPDATE AspNetUsers SET Role = 1 WHERE Role = 2");
            migrationBuilder.Sql("UPDATE AspNetUsers SET Role = 2 WHERE Role = 3 AND Id IN (SELECT OwnerId FROM Facilities)");

            migrationBuilder.DropTable(
                name: "FacilityStaffs");
        }
    }
}
