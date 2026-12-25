using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DACN.Migrations
{
    /// <inheritdoc />
    public partial class AutoPayoutWithdrawals : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_WalletWithdrawals_OnePending",
                table: "WalletWithdrawals");

            migrationBuilder.AddColumn<string>(
                name: "BankBin",
                table: "WalletWithdrawals",
                type: "nvarchar(10)",
                maxLength: 10,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PayoutRef",
                table: "WalletWithdrawals",
                type: "nvarchar(40)",
                maxLength: 40,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_WalletWithdrawals_OneOpen",
                table: "WalletWithdrawals",
                column: "UserId",
                unique: true,
                filter: "[Status] IN (1, 5)");

            migrationBuilder.CreateIndex(
                name: "IX_WalletWithdrawals_PayoutRef",
                table: "WalletWithdrawals",
                column: "PayoutRef",
                unique: true,
                filter: "[PayoutRef] IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_WalletWithdrawals_OneOpen",
                table: "WalletWithdrawals");

            migrationBuilder.DropIndex(
                name: "IX_WalletWithdrawals_PayoutRef",
                table: "WalletWithdrawals");

            migrationBuilder.DropColumn(
                name: "BankBin",
                table: "WalletWithdrawals");

            migrationBuilder.DropColumn(
                name: "PayoutRef",
                table: "WalletWithdrawals");

            migrationBuilder.CreateIndex(
                name: "IX_WalletWithdrawals_OnePending",
                table: "WalletWithdrawals",
                column: "UserId",
                unique: true,
                filter: "[Status] = 1");
        }
    }
}
