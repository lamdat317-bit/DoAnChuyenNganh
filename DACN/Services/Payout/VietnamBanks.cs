namespace DACN.Services.Payout
{
    /// <summary>
    /// Ngân hàng nhận tiền rút, kèm mã BIN mà các cổng chi dùng để biết chuyển tới đâu.
    /// Mã lấy từ danh sách công khai https://api.vietqr.io/v2/banks (chỉ giữ ngân hàng nhận được chuyển khoản nhanh).
    /// </summary>
    public static class VietnamBanks
    {
        public static readonly IReadOnlyDictionary<string, string> NameByBin = new Dictionary<string, string>
        {
            ["970436"] = "Vietcombank", ["970415"] = "VietinBank", ["970418"] = "BIDV", ["970405"] = "Agribank",
            ["970422"] = "MB Bank", ["970407"] = "Techcombank", ["970416"] = "ACB", ["970432"] = "VPBank",
            ["970423"] = "TPBank", ["970403"] = "Sacombank", ["970437"] = "HDBank", ["970441"] = "VIB",
            ["970443"] = "SHB", ["970448"] = "OCB", ["970426"] = "MSB", ["970440"] = "SeABank",
            ["970431"] = "Eximbank", ["970449"] = "LPBank", ["970428"] = "Nam A Bank", ["970412"] = "PVcomBank",
            ["970425"] = "ABBANK", ["970409"] = "Bac A Bank", ["970427"] = "VietABank", ["970433"] = "VietBank",
            ["970452"] = "KienlongBank", ["970454"] = "BVBank (Bản Việt)", ["970429"] = "SCB", ["970419"] = "NCB",
            ["970438"] = "BaoViet Bank", ["970400"] = "Saigonbank", ["970430"] = "PGBank", ["970424"] = "Shinhan Bank",
            ["546034"] = "CAKE", ["963388"] = "Timo"
        };

        public static string? NameOf(string? bin) => bin != null && NameByBin.TryGetValue(bin, out var name) ? name : null;
    }
}
