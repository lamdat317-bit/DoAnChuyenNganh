# DatSan247 — Hệ thống đặt sân thể thao trực tuyến

Đồ án chuyên ngành: website đặt sân bóng đá mini, cầu lông, tennis, pickleball… gồm 3 vai trò **Khách hàng**, **Quản lý sân** và **Chủ sân** (cấp cao nhất).

## Công nghệ

- ASP.NET Core MVC (.NET 8), kiến trúc Repository + Unit of Work + Service
- Entity Framework Core 8 + SQL Server (LocalDB khi chạy trên máy)
- ASP.NET Core Identity (đăng nhập, phân quyền theo vai trò, khóa tài khoản khi nhập sai mật khẩu)
- Bootstrap 5, Bootstrap Icons, Chart.js (biểu đồ), Leaflet (bản đồ), jsQR (quét mã vé)
- xUnit cho unit test (project `DACN.Tests`)

## Chức năng chính

**Khách hàng**
- Tìm sân theo môn, tỉnh/thành, khoảng giá; xem dạng danh sách hoặc bản đồ
- Xem ma trận giờ trống theo ngày, đặt sân kèm dịch vụ có số lượng (nước, áo pitch…); chỉ nhận đúng các ô giờ trên lịch và ô chưa bắt đầu; đơn được giữ chỗ 15 phút chờ thanh toán, tới giờ chơi thì không thanh toán online được nữa (trả tại quầy)
- *Sân ghép* (vd sân 7 người ghép từ 2 sân 5 người): một sân có đơn hoặc bảo trì thì sân dùng chung mặt sân tự khóa cùng giờ
- Thanh toán bằng **ví ngân hàng ảo** có xác nhận OTP; vé điện tử có mã QR để check-in tại sân
- Tự hủy đơn và được hoàn tiền tự động vào ví: hủy trước giờ chơi ≥ 12 tiếng hoàn 100%, từ 6 đến dưới 12 tiếng hoàn 50%, dưới 6 tiếng không hoàn. Đổi ý trong 10 phút sau khi thanh toán (và trận chưa bắt đầu) thì luôn hoàn 100%. Đã soát vé thì không tự hủy được
- Đánh giá sân sau khi chơi, lưu sân yêu thích, xem lại sân đã xem gần đây
- Ghép đội: đăng kèo tìm đồng đội hoặc tìm đối (đội gặp đội), xin vào kèo, đội trưởng duyệt hoặc cho rời đội. Số điện thoại đội trưởng chỉ hiện với người đã được nhận; hệ thống chặn một người có hai trận trùng giờ; kèo bị xóa hoặc đơn sân bị hủy thì mọi người trong kèo được báo
- Thông báo trong app, trợ lý chat trả lời bằng dữ liệu thật của hệ thống (dùng thêm AI Google Gemini nếu có API key), quên mật khẩu qua email

**Quản lý sân** (chỉ trên các cụm sân được Chủ sân giao)
- Bảng lịch theo ngày của toàn bộ sân con, đặt sân nhanh tại quầy, soát vé bằng quét QR hoặc nhập mã (chỉ trong ngày chơi)
- Quản lý đơn, xác nhận thu tiền / chuyển khoản, chuyển sân (khách và người chơi trong kèo được báo), lịch bảo trì sân
- Hủy đơn của khách: hoàn 100% vào ví khách, Chủ sân được báo. Đơn khách đã vào sân, hoặc đã trả tiền và đã tới giờ chơi thì chỉ Chủ sân hủy được. Đơn do chính nhân viên đặt để chơi thì theo quy tắc của khách hàng
- Mở lại đơn do sân hủy nhầm (chưa hoàn tiền, chưa qua giờ chơi, sân còn trống); đơn khách tự hủy thì không mở lại được
- Ghi nhận *khách không đến* (từ 15 phút sau giờ bắt đầu; đơn đã trả tiền thì giữ tiền, chưa trả thì hủy đơn; bấm nhầm thì bỏ ghi nhận được), lọc đơn *quá giờ chưa thu tiền*, xem *lịch sử thao tác* của từng đơn (ai thu tiền, ai hủy, lúc nào)
- Thêm sân con, khai báo các sân con dùng chung mặt sân, sửa bảng giá theo khung giờ (hỗ trợ sân mở qua nửa đêm), dịch vụ, ảnh sân; trả lời đánh giá, gỡ đánh giá spam / phản cảm (khách được báo và không đánh giá lại được đơn đó; Chủ sân được báo khi Quản lý gỡ)
- *Tin nhắn* nội bộ với Chủ sân (có huy hiệu số tin chưa đọc trên thanh menu)
- Thêm cụm sân mới và yêu cầu xóa cụm sân: cả hai đều **chờ Chủ sân duyệt** (cụm sân mới chỉ hiện cho khách sau khi được duyệt; có thể hủy yêu cầu xóa)
- Không xem được doanh thu / thống kê, không xuất Excel, không xử lý hoàn tiền, không sửa thông tin cụm sân

**Chủ sân** (toàn quyền)
- Mọi việc của Quản lý sân trên tất cả cụm sân, cộng thêm: tạo / sửa / xóa cụm sân ngay không cần duyệt, thống kê doanh thu, xuất CSV, hoàn tiền, xem và khôi phục đánh giá đã bị gỡ
- Không đặt online ở sân của mình (tiền sẽ chuyển vào chính ví mình): dùng *Đặt tại quầy* trong Bảng lịch
- Giao / bỏ giao Quản lý sân cho từng cụm sân (trang *Quản lý sân*)
- Nhắn tin nội bộ với từng Quản lý sân (trang *Tin nhắn*, hoặc bấm biểu tượng 💬 cạnh tên quản lý trên thẻ cụm sân)
- Trang *Hệ thống*: tổng quan, quản lý người dùng (cấp tài khoản Quản lý sân, đổi vai trò, khóa tài khoản; hệ thống chỉ có một Chủ sân nên không cấp thêm vai trò này), *Duyệt cụm sân* (duyệt cụm sân mới, duyệt yêu cầu xóa, bật / tắt hiển thị), sao kê ví ảo
- Tiền khách thanh toán vào ví của Chủ sân sở hữu cụm sân. Hủy đơn mà ví này không đủ tiền hoàn thì khoản hoàn nằm chờ ở trang *Hoàn tiền* cho tới khi Chủ sân nạp thêm

## Yêu cầu

- Visual Studio 2022 (có workload *ASP.NET and web development*) hoặc .NET SDK 8 trở lên
- SQL Server LocalDB (cài sẵn cùng Visual Studio). Kiểm tra bằng lệnh `sqllocaldb info`

## Cách chạy

1. Mở `DACN.sln` bằng Visual Studio, chọn profile **https** rồi bấm **F5**.
   Hoặc chạy bằng dòng lệnh tại thư mục gốc:
   ```
   dotnet run --project DACN --launch-profile https
   ```
2. Lần chạy đầu, ứng dụng **tự tạo database `SportBookingDb`** trên LocalDB bằng EF Core Migrations và nạp dữ liệu mẫu (tài khoản, cụm sân ở nhiều tỉnh, lịch sử đặt sân, kèo ghép đội, tiền trong ví). Không cần chạy `Update-Database` bằng tay.
3. Mở trình duyệt tại `https://localhost:7279`.

Muốn dùng SQL Server khác, sửa `ConnectionStrings:DefaultConnection` trong `DACN/appsettings.json`.

## Tài khoản demo

Chỉ có ở môi trường Development. Mật khẩu chung: **`Password@123`** (đăng nhập bằng form như tài khoản thường).

| Vai trò | Email |
|---|---|
| Chủ sân | `owner@datsan247.vn` |
| Quản lý sân | `quanly@datsan247.vn` (được giao sẵn 2 cụm sân đầu tiên; Chủ sân giao thêm ở trang *Quản lý sân*) |
| Khách hàng | `customer@example.com` |

Database cũ (có `admin@datsan247.vn`) được tự chuyển khi chạy: tài khoản admin cũ thành Quản lý sân mẫu `quanly@datsan247.vn`, chủ sân cũ thành Chủ sân mới.

Khách hàng mẫu dùng tên miền `example.com` (không có hộp thư thật) để khi đã cấu hình SMTP, email vé / nhắc lịch / hủy đơn không gửi nhầm vào hộp thư Gmail của người khác. Database cũ có khách mẫu `...@gmail.com` (`customer@gmail.com`, `minhanh@gmail.com`...) được tự đổi sang `...@example.com` khi chạy, giữ nguyên mật khẩu và dữ liệu.

## Các phần giả lập

- **Ví ngân hàng ảo:** mỗi tài khoản có một số tài khoản 12 số. Nạp tiền là giả lập (10.000đ đến 50.000.000đ mỗi lần), không kết nối ngân hàng thật.
- **OTP thanh toán:** mã OTP hiện ngay trên màn hình thanh toán và in ra cửa sổ console thay cho SMS. Mã có hiệu lực 2 phút, sai 5 lần phải lấy mã mới.
- **Email:** thông báo qua email xếp vào hàng đợi và gửi ở nền, nên máy chủ mail chậm hoặc hỏng không làm treo trang. Mọi email (kể cả gửi lỗi) đều được ghi vào bảng `EmailMessages` trong database; không có trang xem trên web. Khi chưa cấu hình SMTP thì email chỉ được ghi lại, và ở Development link đặt lại mật khẩu hiện thẳng trên màn hình.

## Cấu hình tùy chọn

- **Gửi email thật cho khách hàng** (đặt lại mật khẩu, vé điện tử sau khi thanh toán, xác nhận / từ chối chuyển khoản, hủy đơn, hoàn tiền, nhắc lịch, đổi sân con): điền mục `Smtp` trong file `DACN/smtp.local.json` (ví dụ Gmail: `smtp.gmail.com`, cổng 587, `EnableSsl: true`, dùng *Mật khẩu ứng dụng*). File này nằm trong `.gitignore` và được nạp sau `appsettings.json`; sửa xong có hiệu lực ngay, không cần khởi động lại. Ô `From` để trống thì email được gửi bằng địa chỉ ở ô `User`. Khi chạy trên máy chủ thật có thể dùng biến môi trường `Smtp__Host`, `Smtp__User`, `Smtp__Password`...
- **Trợ lý chat dùng AI Google Gemini** (miễn phí): tạo API key tại [Google AI Studio](https://aistudio.google.com/apikey) rồi lưu vào *user-secrets* của máy (nằm ngoài thư mục project, không lên GitHub). Trong Visual Studio: chuột phải project `DACN` → *Manage User Secrets* → dán `{ "Gemini": { "ApiKey": "key-cua-ban" } }`. Hoặc chạy lệnh tại thư mục gốc:
  ```
  dotnet user-secrets set "Gemini:ApiKey" "key-cua-ban" --project DACN
  ```
  Khởi động lại app, cửa sổ console sẽ ghi *"Trợ lý chat: dùng Gemini"*. Model đặt ở mục `Gemini:Model` trong `appsettings.json` (mặc định `gemini-3.5-flash-lite`). Gemini chỉ hiểu câu hỏi và viết câu trả lời; số liệu (sân, giờ trống, giá, chính sách) vẫn lấy từ trợ lý offline nên không bị bịa. Câu hỏi về đơn, ví, thanh toán, tài khoản của chính người dùng luôn trả lời bằng trợ lý offline, không gửi sang Google (gói miễn phí của Google được dùng nội dung để cải thiện sản phẩm). Chưa có key, Gemini lỗi, quá 20 giây hoặc hết lượt miễn phí thì tự trả lời bằng trợ lý offline như cũ. Trên máy chủ thật dùng biến môi trường `Gemini__ApiKey`.
- **Chạy thật (Production):** không tạo tài khoản mẫu. Cần khai báo tài khoản Chủ sân đầu tiên bằng `Seed:OwnerEmail` và `Seed:OwnerPassword` (trong `appsettings.Production.json` hoặc biến môi trường `Seed__OwnerEmail`, `Seed__OwnerPassword`; tên cũ `Seed:AdminEmail` / `Seed:AdminPassword` vẫn dùng được).
- Ngày giờ đặt sân tính theo đồng hồ của máy chủ, nên máy chủ cần đặt múi giờ Việt Nam (UTC+7).

## Kiểm thử

- Unit test các quy tắc nghiệp vụ (tính tiền theo khung giờ, giờ mở cửa qua đêm, chính sách hoàn tiền, vòng đời đơn, soát vé, khách không đến, quyền hủy / mở lại đơn, sân ghép, quy tắc kèo ghép đội) và trợ lý Gemini (dùng Gemini giả, không gọi Google thật):
  ```
  dotnet test
  ```

## Cấu trúc thư mục

```
DACN/                     Ứng dụng web
  Areas/Admin/            Trang Hệ thống (chỉ Chủ sân)
  Areas/Owner/            Kênh vận hành sân (Chủ sân + Quản lý sân)
  Controllers/            Trang khách hàng, ghép đội, ví, API trợ lý chat
  Data/                   DbContext và dữ liệu mẫu (seed)
  Migrations/             EF Core Migrations
  Models/                 Entity, Enum, ViewModel, DTO
  Repositories/           Repository + Unit of Work
  Services/               Nghiệp vụ: đặt sân, thanh toán / hoàn tiền, ví ảo, thông báo, job nền, trợ lý chat
  Views/, wwwroot/        Giao diện Razor, CSS / JS / thư viện
DACN.Tests/               Unit test (xUnit)
```
