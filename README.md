# DatSan247 — Hệ thống đặt sân thể thao trực tuyến

Đồ án chuyên ngành: website đặt sân bóng đá mini, cầu lông, tennis, pickleball… gồm 3 vai trò **Khách hàng**, **Chủ sân** và **Quản trị viên (Admin)**.

## Công nghệ

- ASP.NET Core MVC (.NET 8), kiến trúc Repository + Unit of Work + Service
- Entity Framework Core 8 + SQL Server (LocalDB khi chạy trên máy)
- ASP.NET Core Identity (đăng nhập, phân quyền theo vai trò, khóa tài khoản khi nhập sai mật khẩu)
- Bootstrap 5, Bootstrap Icons, Chart.js (biểu đồ), Leaflet (bản đồ), jsQR (quét mã vé)
- xUnit cho unit test (project `DACN.Tests`)

## Chức năng chính

**Khách hàng**
- Tìm sân theo môn, tỉnh/thành, khoảng giá; xem dạng danh sách hoặc bản đồ
- Xem ma trận giờ trống theo ngày, đặt sân kèm dịch vụ (nước, áo pitch…); đơn được giữ chỗ 15 phút chờ thanh toán
- Thanh toán bằng **ví ngân hàng ảo** có xác nhận OTP; vé điện tử có mã QR để check-in tại sân
- Tự hủy đơn và được hoàn tiền tự động vào ví: hủy trước giờ chơi ≥ 12 tiếng hoàn 100%, từ 6 đến dưới 12 tiếng hoàn 50%, dưới 6 tiếng không hoàn
- Đánh giá sân sau khi chơi, lưu sân yêu thích, xem lại sân đã xem gần đây
- Ghép đội: đăng kèo tìm đồng đội hoặc tìm đối (đội gặp đội), xin vào kèo, đội trưởng duyệt
- Thông báo trong app, trợ lý chat trả lời bằng dữ liệu thật của hệ thống, quên mật khẩu qua email

**Chủ sân**
- Tạo cụm sân (chờ Admin duyệt), thêm sân con, khung giờ & bảng giá (hỗ trợ sân mở qua nửa đêm), dịch vụ, ảnh sân
- Bảng lịch theo ngày của toàn bộ sân con, đặt sân nhanh tại quầy
- Quản lý đơn, xác nhận thu tiền, hủy đơn (hoàn 100% vào ví khách), xuất danh sách ra file CSV
- Soát vé bằng quét QR hoặc nhập mã, thống kê doanh thu, trả lời đánh giá, nhận thông báo qua Telegram

**Admin**
- Bảng điều khiển tổng quan, quản lý người dùng (cấp tài khoản chủ sân, đổi vai trò, khóa tài khoản)
- Duyệt / từ chối cụm sân, xem hộp thư hệ thống, xem sao kê toàn bộ giao dịch ví ảo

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

Chỉ có ở môi trường Development. Mật khẩu chung: **`Password@123`**. Trang Đăng nhập có sẵn nút đăng nhập nhanh cho từng vai trò.

| Vai trò | Email |
|---|---|
| Admin | `admin@datsan247.vn` |
| Chủ sân | `owner@datsan247.vn` |
| Khách hàng | `customer@gmail.com` |

## Các phần giả lập

- **Ví ngân hàng ảo:** mỗi tài khoản có một số tài khoản 12 số. Nạp tiền là giả lập (10.000đ đến 50.000.000đ mỗi lần), không kết nối ngân hàng thật.
- **OTP thanh toán:** mã OTP hiện ngay trên màn hình thanh toán và in ra cửa sổ console thay cho SMS. Mã có hiệu lực 2 phút, sai 5 lần phải lấy mã mới.
- **Email:** khi chưa cấu hình SMTP, email chỉ được lưu lại; Admin xem tại *Quản trị → Hộp thư hệ thống*. Ở Development, link đặt lại mật khẩu hiện thẳng trên màn hình.

## Cấu hình tùy chọn

- **Gửi email thật:** điền mục `Smtp` trong `DACN/appsettings.json` (ví dụ Gmail: `smtp.gmail.com`, cổng 587, dùng *Mật khẩu ứng dụng*). Ô `From` để trống thì email được gửi bằng địa chỉ ở ô `User`. Không nên đưa mật khẩu lên GitHub: có thể khai báo bằng *Manage User Secrets* trong Visual Studio hoặc biến môi trường `Smtp__Password`.
- **Telegram cho chủ sân:** cấu hình Bot Token và Chat ID trong *Kênh chủ sân → Thông báo*.
- **Chạy thật (Production):** không tạo tài khoản mẫu. Cần khai báo tài khoản Admin đầu tiên bằng `Seed:AdminEmail` và `Seed:AdminPassword` (trong `appsettings.Production.json` hoặc biến môi trường `Seed__AdminEmail`, `Seed__AdminPassword`).
- Ngày giờ đặt sân tính theo đồng hồ của máy chủ, nên máy chủ cần đặt múi giờ Việt Nam (UTC+7).

## Kiểm thử

- Unit test các quy tắc nghiệp vụ (tính tiền theo khung giờ, giờ mở cửa qua đêm, chính sách hoàn tiền, quy tắc kèo ghép đội):
  ```
  dotnet test
  ```
- Script kiểm tra nhanh khi app đang được build sẵn: `DACN/test_endpoints.ps1` (mở lần lượt các trang) và `DACN/test_booking_flow.ps1` (thử luồng đặt sân).

## Cấu trúc thư mục

```
DACN/                     Ứng dụng web
  Areas/Admin/            Trang quản trị
  Areas/Owner/            Kênh chủ sân
  Controllers/            Trang khách hàng, ghép đội, ví, API trợ lý chat
  Data/                   DbContext và dữ liệu mẫu (seed)
  Migrations/             EF Core Migrations
  Models/                 Entity, Enum, ViewModel, DTO
  Repositories/           Repository + Unit of Work
  Services/               Nghiệp vụ: đặt sân, thanh toán / hoàn tiền, ví ảo, thông báo, job nền, trợ lý chat
  Views/, wwwroot/        Giao diện Razor, CSS / JS / thư viện
DACN.Tests/               Unit test (xUnit)
```
