# DatSan247 — Hệ thống đặt sân thể thao trực tuyến

Đồ án chuyên ngành: website đặt sân bóng đá mini, cầu lông, tennis, pickleball… và ghép trận, gồm 3 vai trò **Khách hàng**, **Quản lý sân** và **Chủ sân** (cấp cao nhất).

**Phạm vi:** hệ thống của **một doanh nghiệp** sở hữu chuỗi cụm sân ở nhiều tỉnh (một Chủ sân, nhiều Quản lý sân được giao từng cụm), không phải sàn cho nhiều chủ sân độc lập. Cột `Facility.OwnerId` và quy trình *duyệt cụm sân* được giữ để sau này mở rộng thành sàn nhiều chủ.

## Công nghệ

- ASP.NET Core MVC (.NET 8), tầng Service chứa nghiệp vụ. Phần đặt sân, cụm sân, vận hành sân, ghép đội đi qua Repository + Unit of Work; ví, thanh toán, thông báo và vài controller dùng thẳng `ApplicationDbContext`
- Entity Framework Core 8 + SQL Server (LocalDB khi chạy trên máy)
- ASP.NET Core Identity (đăng nhập, phân quyền theo vai trò, khóa tài khoản khi nhập sai mật khẩu)
- Bootstrap 5, Bootstrap Icons, Chart.js (biểu đồ), Leaflet (bản đồ), jsQR (quét mã vé)
- xUnit cho unit test (project `DACN.Tests`)

## Chức năng chính

**Khách hàng**
- Tìm sân theo môn, tỉnh/thành, khoảng giá và **giờ còn trống** (chọn ngày + khung giờ, chỉ hiện cụm sân còn ít nhất 1 sân đặt được trọn khung đó); xem dạng danh sách hoặc bản đồ. Lọc, sắp xếp và phân trang chạy trong SQL
- Sân chỉ nhận đặt ở khung giờ **đã có bảng giá**; khung chưa có giá hiện "Chưa có giá" trên lịch (hệ thống không tự áp giá mặc định)
- Xem ma trận giờ trống theo ngày, đặt sân kèm dịch vụ có số lượng (nước, áo pitch…); chỉ nhận đúng các ô giờ trên lịch và ô chưa bắt đầu; đơn được giữ chỗ 15 phút chờ thanh toán, tới giờ chơi thì không thanh toán online được nữa (trả tại quầy). Phải **xác nhận email** mới đặt online được; bỏ 5 lượt giữ chỗ trong 24 giờ thì tạm không đặt online được
- *Sân ghép* (vd sân 7 người ghép từ 2 sân 5 người): một sân có đơn hoặc bảo trì thì sân dùng chung mặt sân tự khóa cùng giờ
- Thanh toán bằng **ví ngân hàng ảo** (bấm 1 lần, trừ tiền đúng 1 lần dù bấm trùng); **nạp tiền vào ví qua cổng VNPay** (môi trường sandbox: thẻ test, không mất tiền thật); vé điện tử có mã QR để check-in tại sân
- **Rút tiền** từ ví về tài khoản ngân hàng (50.000đ đến 50.000.000đ, mỗi người một yêu cầu chưa xong): tiền bị trừ khỏi ví ngay khi gửi. Hệ thống **tự chuyển khoản qua cổng chi**, không cần ai duyệt, và tự xác nhận khi cổng báo tiền đã tới; chuyển thất bại thì tiền về lại ví. Cổng chi hiện là bản **mô phỏng**, không có tiền thật được chuyển
- **Hạng thành viên** theo tổng tiền đã trả cho các đơn đặt online trong **12 tháng gần nhất** (trừ phần được hoàn; đơn tại quầy không tính). **Chỉ tính đơn đã kết thúc** (Hoàn thành, hoặc phần tiền không được hoàn của đơn Đã hủy): đơn đã trả tiền nhưng chưa tới giờ chơi chưa được cộng, để không ai trả trước nhiều đơn lấy hạng rồi hủy lấy lại tiền. Giảm giá tự trừ vào **tiền sân** khi đặt (không giảm tiền dịch vụ), hiện trước ở trang đặt sân, trên trang thanh toán, vé và danh sách đơn của chủ sân:

  | Hạng | Chi tiêu 12 tháng | Ưu đãi |
  |---|---|---|
  | Thường | dưới 2.000.000đ | không giảm |
  | Bạc | từ 2.000.000đ | giảm 5% tiền sân |
  | Vàng | từ 5.000.000đ | giảm 10% tiền sân |

  Tính theo 12 tháng trượt (không reset ngày 1/1) nên lâu không chơi thì hạng tự hạ. Trang *Hồ sơ* hiện hạng hiện tại và số tiền còn thiếu để lên hạng; đơn hoàn thành mà đủ mốc thì được báo lên hạng. Muốn đổi mốc hoặc % giảm, sửa `DACN/Services/Membership.cs` (`MembershipPolicy`). Đơn đặt trước khi có chức năng này giữ nguyên giá cũ.
- Tự hủy đơn và được hoàn tiền tự động vào ví: hủy trước giờ chơi ≥ 12 tiếng hoàn 100%, từ 6 đến dưới 12 tiếng hoàn 50%, dưới 6 tiếng không hoàn. Đổi ý trong 10 phút sau khi thanh toán (và trận chưa bắt đầu) thì luôn hoàn 100%. Đã soát vé thì không tự hủy được
- Đánh giá sân sau khi chơi, lưu sân yêu thích, xem lại sân đã xem gần đây
- Ghép đội: đăng kèo tìm đồng đội hoặc tìm đối (đội gặp đội), xin vào kèo, đội trưởng duyệt hoặc cho rời đội. Kèo tìm đối chỉ nhận đội có số người bằng đội chủ kèo (lệch tối đa 1 người với đội từ 5 người). Số người mỗi đội điền sẵn theo môn và loại sân, chi phí chia đều cho cả trận; không đăng được kèo trùng giờ với trận mình đã có.
- **Gợi ý kèo phù hợp** (mục *Kèo hợp với bạn*): hệ thống dựng hồ sơ chơi từ lịch sử đặt sân và kèo đã tham gia trong 12 tháng (môn chơi nhiều nhất, tỉnh/thành, giờ hay chơi, trình độ thường chọn). Kèo khác môn hoặc lệch trình độ từ 2 bậc bị loại; kèo còn lại được chấm điểm: cùng môn +40, cùng trình độ +25 (kèo "mọi trình độ" +15, lệch 1 bậc +10), cùng tỉnh +20, bắt đầu trong vòng 1 tiếng quanh giờ hay chơi +10, đã đặt sân +5. Kèo trùng giờ với đơn sân hoặc kèo của chính mình không được gợi ý. Mỗi gợi ý ghi rõ lý do (vd "Cùng môn · Cùng trình độ") Số điện thoại đội trưởng chỉ hiện với người đã được nhận; hệ thống chặn một người có hai trận trùng giờ; kèo bị xóa hoặc đơn sân bị hủy thì mọi người trong kèo được báo
- Thông báo trong app, trợ lý chat trả lời bằng dữ liệu thật của hệ thống (dùng thêm AI Google Gemini nếu có API key), quên mật khẩu qua email

**Quản lý sân** (chỉ trên các cụm sân được Chủ sân giao)
- Bảng lịch theo ngày của toàn bộ sân con, đặt sân nhanh tại quầy (thu khác giá niêm yết phải ghi lý do), soát vé bằng quét QR hoặc nhập mã (chỉ trong ngày chơi)
- Quản lý đơn, xác nhận thu tiền tại quầy, chuyển sân (khách và người chơi trong kèo được báo; sân mới rẻ hơn thì hoàn phần chênh lệch, đắt hơn thì không thu thêm), lịch bảo trì sân (chỉ tự chuyển đơn sang sân cùng loại)
- Hủy đơn của khách: hoàn 100% vào ví khách, Chủ sân được báo. Đơn khách đã vào sân, hoặc đã trả tiền và đã tới giờ chơi thì chỉ Chủ sân hủy được. Đơn do chính nhân viên đặt để chơi thì theo quy tắc của khách hàng
- Mở lại đơn do sân hủy nhầm (chưa hoàn tiền, chưa qua giờ chơi, sân còn trống); đơn khách tự hủy thì không mở lại được
- Ghi nhận *khách không đến* (từ 15 phút sau giờ bắt đầu; đơn đã trả tiền thì giữ tiền, chưa trả thì hủy đơn; bấm nhầm thì bỏ ghi nhận được), lọc đơn *quá giờ chưa thu tiền*, xem *lịch sử thao tác* của từng đơn (ai thu tiền, ai hủy, lúc nào)
- Thêm sân con, sửa tên và loại sân (sân 5 người, sân 7 người…), khai báo các sân con dùng chung mặt sân, sửa bảng giá theo khung giờ (hỗ trợ sân mở qua nửa đêm), dịch vụ, ảnh sân; trả lời đánh giá, đề nghị Chủ sân gỡ đánh giá spam / phản cảm (phải ghi lý do)
- *Tin nhắn* nội bộ với Chủ sân (có huy hiệu số tin chưa đọc trên thanh menu)
- Thêm cụm sân mới và yêu cầu xóa cụm sân: cả hai đều **chờ Chủ sân duyệt** (cụm sân mới chỉ hiện cho khách sau khi được duyệt; có thể hủy yêu cầu xóa)
- Không xem được doanh thu / thống kê / đối soát tiền mặt, không xuất CSV, không xử lý hoàn tiền và rút tiền, không tự gỡ đánh giá, không sửa thông tin cụm sân

**Chủ sân** (toàn quyền)
- Mọi việc của Quản lý sân trên tất cả cụm sân, cộng thêm: tạo / sửa / xóa cụm sân ngay không cần duyệt, thống kê doanh thu, xuất CSV, hoàn tiền, duyệt đề nghị gỡ đánh giá (khách được báo lý do), xem và khôi phục đánh giá đã gỡ
- Trang *Tiền mặt*: tổng tiền từng nhân viên đã thu trong ngày và các đơn thu khác giá niêm yết
- Hoàn tiền theo khiếu nại cho đơn đã hoàn thành, trong 7 ngày sau giờ chơi, mỗi đơn một lần, phải ghi lý do
- Không đặt online ở sân của mình (tiền sẽ chuyển vào chính ví mình): dùng *Đặt tại quầy* trong Bảng lịch
- Giao / bỏ giao Quản lý sân cho từng cụm sân (trang *Quản lý sân*)
- Nhắn tin nội bộ với từng Quản lý sân (trang *Tin nhắn*, hoặc bấm biểu tượng 💬 cạnh tên quản lý trên thẻ cụm sân); tạo tài khoản Quản lý sân mới ngay tại khung chat, người mới tự hiện trong danh sách
- Trang *Hệ thống*: tổng quan, quản lý người dùng (cấp tài khoản Quản lý sân, đổi vai trò, khóa tài khoản; hệ thống chỉ có một Chủ sân nên không cấp thêm vai trò này), *Duyệt cụm sân* (duyệt cụm sân mới, duyệt yêu cầu xóa, bật / tắt hiển thị), *Yêu cầu rút tiền* (theo dõi các lệnh rút; khi tắt cổng chi thì xác nhận đã chuyển khoản hoặc từ chối), sao kê ví ảo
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

Tài khoản mới (đăng ký, cấp Quản lý sân, đổi / đặt lại mật khẩu) cần mật khẩu **tối thiểu 8 ký tự, có chữ hoa, chữ thường và chữ số**; nhập sai 5 lần liên tiếp thì bị tạm khóa 5 phút. Mỗi IP được đăng nhập tối đa 10 lần mỗi phút; đăng ký, quên mật khẩu, gửi lại thư xác nhận mỗi loại 5 lần trong 10 phút. Liên kết xác nhận email có hiệu lực 2 giờ.

| Vai trò | Email |
|---|---|
| Chủ sân (quyền cao nhất) | `admin@gmail.com` |
| Quản lý sân | `quanly@gmail.com` (được giao sẵn 2 cụm sân đầu tiên; Chủ sân giao thêm ở trang *Quản lý sân*) |
| Khách hàng | `khach@gmail.com` |

Database cũ được tự chuyển sang email mới khi chạy, giữ nguyên mật khẩu, ví, đơn đặt sân: `owner@datsan247.vn` → `admin@gmail.com`, `quanly@datsan247.vn` → `quanly@gmail.com`, `customer@example.com` → `khach@gmail.com` (database đời đầu có `admin@datsan247.vn` thì tài khoản đó thành Quản lý sân mẫu).

**Email của tài khoản demo không được gửi đi:** `admin@gmail.com`, `khach@gmail.com`... là hộp thư Gmail có thể thuộc về người khác, nên khi đã cấu hình SMTP, email vé / nhắc lịch / hủy đơn gửi cho các tài khoản này chỉ được lưu trong hệ thống. Muốn thử nhận email thật, hãy đăng ký một tài khoản bằng email của bạn. Các khách hàng mẫu khác dùng tên miền `example.com` (không có hộp thư thật).

## Các phần giả lập

- **Ví ngân hàng ảo:** mỗi tài khoản có một số tài khoản 12 số. Nạp tiền (10.000đ đến 50.000.000đ mỗi lần) qua **cổng VNPay sandbox** khi đã cấu hình (xem *Cấu hình tùy chọn*); chưa cấu hình thì nạp giả lập, không kết nối ngân hàng. Rút tiền: hệ thống giữ tiền trong ví rồi chuyển qua cổng chi mô phỏng (xem *Cấu hình tùy chọn*); tắt cổng chi thì Chủ sân tự chuyển khoản bên ngoài.
- **Email:** thông báo qua email xếp vào hàng đợi và gửi ở nền, nên máy chủ mail chậm hoặc hỏng không làm treo trang. Mọi email (kể cả gửi lỗi) đều được ghi vào bảng `EmailMessages` trong database; không có trang xem trên web. Khi chưa cấu hình SMTP thì email chỉ được ghi lại, và ở Development link đặt lại mật khẩu và link xác nhận email hiện thẳng trên màn hình. Production không có SMTP thì tài khoản mới được xác nhận luôn.

## Cấu hình tùy chọn

- **Gửi email thật cho khách hàng** (đặt lại mật khẩu, vé điện tử sau khi thanh toán, hủy đơn, hoàn tiền, nhắc lịch, đổi sân con): sao chép `DACN/smtp.local.example.json` thành `DACN/smtp.local.json` rồi điền mục `Smtp` (ví dụ Gmail: `smtp.gmail.com`, cổng 587, `EnableSsl: true`, dùng *Mật khẩu ứng dụng*). File này nằm trong `.gitignore` và được nạp sau `appsettings.json`; sửa xong có hiệu lực ngay, không cần khởi động lại. Ô `From` để trống thì email được gửi bằng địa chỉ ở ô `User`. Khi chạy trên máy chủ thật có thể dùng biến môi trường `Smtp__Host`, `Smtp__User`, `Smtp__Password`...
- **Trợ lý chat dùng AI Google Gemini** (miễn phí): tạo API key tại [Google AI Studio](https://aistudio.google.com/apikey) rồi lưu vào *user-secrets* của máy (nằm ngoài thư mục project, không lên GitHub). Trong Visual Studio: chuột phải project `DACN` → *Manage User Secrets* → dán `{ "Gemini": { "ApiKey": "key-cua-ban" } }`. Hoặc chạy lệnh tại thư mục gốc:
  ```
  dotnet user-secrets set "Gemini:ApiKey" "key-cua-ban" --project DACN
  ```
  Khởi động lại app, cửa sổ console sẽ ghi *"Trợ lý chat: dùng Gemini"*. Model đặt ở mục `Gemini:Model` trong `appsettings.json` (mặc định `gemini-3.5-flash-lite`). Gemini chỉ hiểu câu hỏi và viết câu trả lời; số liệu (sân, giờ trống, giá, chính sách) vẫn lấy từ trợ lý offline nên không bị bịa. Câu hỏi về đơn, ví, thanh toán, tài khoản của chính người dùng luôn trả lời bằng trợ lý offline, không gửi sang Google (gói miễn phí của Google được dùng nội dung để cải thiện sản phẩm). Chưa có key, Gemini lỗi, quá 20 giây hoặc hết lượt miễn phí thì tự trả lời bằng trợ lý offline như cũ. Trên máy chủ thật dùng biến môi trường `Gemini__ApiKey`.
- **Nạp ví qua cổng VNPay (sandbox, miễn phí):** môi trường thử nghiệm của VNPay chạy y như thật (trang thanh toán, nhập thẻ, OTP) nhưng dùng thẻ test, không mất tiền thật.
  1. Đăng ký merchant môi trường test của VNPay tại <https://pay.vnpaytest.vn/dev-registration>, chỉ cần email. Ô *Địa chỉ Website* phải là tên miền chưa ai đăng ký (`github.com`, `localhost` đều bị báo trùng): điền một tên miền tự đặt như `https://datsan247-ten-ban.vn`, môi trường test không kiểm tra tên miền có thật. Ô *IPN URL* điền `https://localhost:7279/api/vnpay/ipn`: VNPay không gọi IPN tới localhost được nhưng tiền vẫn được cộng ở trang trả về. VNPay gửi về email **mã website** (`vnp_TmnCode`), **chuỗi bí mật** (`vnp_HashSecret`), **URL thanh toán** (`vnp_Url`, mặc định trong `appsettings.json` là `https://sandbox.vnpaytest.vn/paymentv2/vpcpay.html`; email ghi khác thì sửa ô `VnPay:PaymentUrl`) và thẻ test.
  2. Lưu 2 giá trị này vào *user-secrets* (không lên GitHub). Trong Visual Studio: chuột phải project `DACN` → *Manage User Secrets* → thêm `"VnPay": { "TmnCode": "ma-website", "HashSecret": "chuoi-bi-mat" }` (cạnh mục `Gemini` nếu đã có). Hoặc chạy lệnh tại thư mục gốc:
     ```
     dotnet user-secrets set "VnPay:TmnCode" "ma-website" --project DACN
     dotnet user-secrets set "VnPay:HashSecret" "chuoi-bi-mat" --project DACN
     ```
  3. Khởi động lại app, cửa sổ console ghi *"Nạp ví qua VNPay: đã cấu hình"*. Trang *Internet Banking* đổi sang nút **Thanh toán qua VNPay**.
  4. Bấm *Thanh toán qua VNPay* → *Thẻ nội địa và tài khoản ngân hàng* → *NCB*, nhập thẻ test VNPay cấp (kèm trong email):

     | Ngân hàng | Số thẻ | Tên chủ thẻ | Ngày phát hành | Mật khẩu OTP |
     |---|---|---|---|---|
     | NCB | `9704198526191432198` | `NGUYEN VAN A` | `07/15` | `123456` |

     Tài liệu tích hợp của VNPay: <https://sandbox.vnpaytest.vn/apis/docs/gioi-thieu/>.

  Cách hoạt động: app tạo link thanh toán có chữ ký HMAC-SHA512 → khách thanh toán trên trang VNPay → VNPay chuyển khách về `/Wallet/VnPayReturn` và gọi IPN `/api/vnpay/ipn` → app kiểm tra chữ ký, mã website, số tiền rồi mới cộng tiền vào ví. Mỗi lần nạp lưu ở bảng `VnPayTopUps` với mã tham chiếu duy nhất, nên dù VNPay gọi về nhiều lần (hoặc trang trả về và IPN tới cùng lúc) thì tiền cũng chỉ được cộng 1 lần. Nạp từ trang thanh toán đơn (thiếu số dư) thì nạp xong tự quay lại trang thanh toán.
  - IPN: khai báo URL `https://<ten-mien>/api/vnpay/ipn` trong trang quản trị merchant sandbox. Chạy trên `localhost` thì VNPay không gọi IPN tới được; tiền vẫn được cộng ở trang trả về.
  - Khách đóng tab trước khi quay về app: job nền `VnPayReconcileWorker` tự hỏi lại VNPay bằng API truy vấn giao dịch (`querydr`). VNPay báo đã trả tiền thì cộng vào ví và báo ở chuông; quá hạn 15 phút (nạp từ trang thanh toán của đơn thì hạn sớm hơn hạn giữ chỗ 1 phút, ít nhất 3 phút; đều chờ thêm 5 phút) mà chưa có kết quả thì chuyển **Hết hạn**. Hết hạn mà VNPay chưa xác nhận được thì app hỏi lại thêm 7 ngày, VNPay báo đã trả tiền thì vẫn cộng.
  - Trên trang *Internet Banking*, lần nạp đang chờ có nút **Thanh toán tiếp** (mở lại đúng giao dịch cũ khi còn hạn) và **Kiểm tra kết quả**.
  - Đã cấu hình VNPay thì chỉ nạp được qua VNPay (không còn nạp giả lập). Muốn quay về nạp giả lập, xóa `VnPay:TmnCode` / `VnPay:HashSecret` khỏi user-secrets.
  - Trên máy chủ dùng biến môi trường `VnPay__TmnCode`, `VnPay__HashSecret`. Khi ký hợp đồng chạy thật với VNPay thì đổi `VnPay:PaymentUrl` và `VnPay:QueryUrl` (trong `appsettings.json`) sang địa chỉ cổng thật.
- **Tự chuyển khoản khi rút tiền (mục `Payout`):** bật sẵn ở `appsettings.Development.json`, tắt ở `appsettings.json`.
  - `Enabled: true`: mọi yêu cầu rút được tự chuyển ngay, không có bước duyệt. `SimulatedDelaySeconds`: số giây cổng mô phỏng chờ trước khi báo kết quả. `Enabled: false`: quay về cách cũ, Chủ sân tự chuyển khoản rồi xác nhận.
  - Demo trường hợp thất bại: nhập số tài khoản nhận kết thúc bằng `0000`, cổng mô phỏng báo tài khoản không tồn tại và tiền về lại ví.
  - Cách hoạt động: yêu cầu rút vào thẳng *Đang chuyển khoản* kèm một mã lệnh cố định → job nền `PayoutWorker` (5 giây một lượt) hỏi cổng chi theo mã đó, cổng chưa có lệnh thì mới gửi → cổng báo thành công thì xác nhận, báo thất bại thì trả tiền về ví, không rõ kết quả thì giữ nguyên và hỏi tiếp. Nhờ vậy app tắt giữa chừng hoặc mất mạng cũng không chuyển hai lần, không vừa chuyển vừa trả về ví.
  - Nối cổng thật (payOS, ZaloPay…): viết thêm một lớp cài đặt `IPayoutGateway` và đổi dòng đăng ký trong `Program.cs`. **Không** dùng cổng chi tiền thật cùng với nạp tiền giả lập hoặc VNPay sandbox: khách nạp bằng thẻ test sẽ rút ra được tiền thật.
- **Chạy thật (Production):** không tạo tài khoản mẫu. Cần khai báo tài khoản Chủ sân đầu tiên bằng `Seed:OwnerEmail` và `Seed:OwnerPassword` (trong `appsettings.Production.json` hoặc biến môi trường `Seed__OwnerEmail`, `Seed__OwnerPassword`; tên cũ `Seed:AdminEmail` / `Seed:AdminPassword` vẫn dùng được). Không kết nối hoặc không cập nhật được database lúc khởi động thì ứng dụng dừng và ghi lỗi ra log.
- **Múi giờ:** giờ chơi (ngày đặt, giờ bắt đầu / kết thúc, lịch bảo trì, giờ kèo) là giờ Việt Nam; mốc hệ thống (lúc tạo đơn, lúc thanh toán…) lưu theo UTC. Mọi chỗ cần "bây giờ" đều qua `DACN/Services/VnTime.cs` (múi giờ `SE Asia Standard Time` / `Asia/Ho_Chi_Minh`), nên máy chủ đặt múi giờ nào (kể cả UTC khi lên cloud) cũng chạy đúng.

## Kiểm thử

- Unit test các quy tắc nghiệp vụ (tính tiền theo khung giờ, giờ mở cửa qua đêm, chính sách hoàn tiền, vòng đời đơn, soát vé, khách không đến, quyền hủy / mở lại đơn, sân ghép, quy tắc kèo ghép đội, hạng thành viên và tiền giảm giá, giá tại quầy, khiếu nại, rút tiền), trợ lý Gemini (dùng Gemini giả, không gọi Google thật) và ký / kiểm tra chữ ký VNPay (chống sửa số tiền, sai chữ ký, mã trả lời IPN):
  ```
  dotnet test
  ```
- Kiểm thử tích hợp trên **SQL Server thật** (`DACN.Tests/SqlServerIntegrationTests.cs` và `SqlServerIntegrationTests.Money.cs`): tự tạo database `SportBookingDb_Test` bằng toàn bộ migration rồi xóa khi xong. Kiểm tra 6 khách bấm đặt cùng một khung giờ thì chỉ 1 đơn thành công, sân ghép đặt song song, chuyển sân đụng độ với đơn mới, khung chưa có giá, lọc sân còn trống, lọc / sắp xếp theo giá và gợi ý kèo (các câu truy vấn được EF dịch ra SQL thật). Phần tiền: bấm trả nhiều lần cùng lúc, ví thiếu tiền, hoàn 100/50/0%, hủy một sân trong nhóm, khiếu nại, rút tiền, chuyển sân rẻ hơn. Rút tiền tự động (`PayoutTests.cs`, cổng chi giả): xử lý cùng lúc nhiều lần, cổng mất kết nối, chuyển thất bại, rút số tiền lớn, tắt cổng chi giữa chừng. Tổng cộng 354 ca. Máy không có LocalDB thì các test này tự bỏ qua (Skipped); dùng máy chủ khác thì đặt biến môi trường `DACN_TEST_SQL` là chuỗi kết nối.

## Đóng gói bài nộp

Chạy `.\tao_goi_nop.ps1` (PowerShell, tại thư mục chứa `DACN.sln`) để tạo `..\DACN_nop` và `..\DACN_nop.zip`: bỏ `bin`, `obj`, `.vs`, `.git`, ảnh tải lên khi chạy thử, bản sao trùng `DoAnChuyenNganh-main` và **`smtp.local.json` (chứa mật khẩu Gmail)**.

## Cấu trúc thư mục

```
DACN/                     Ứng dụng web
  Areas/Admin/            Trang Hệ thống (chỉ Chủ sân)
  Areas/Owner/            Kênh vận hành sân (Chủ sân + Quản lý sân), mỗi mảng việc một controller
  Controllers/            Trang khách hàng, ghép đội, ví, API trợ lý chat
  Data/                   DbContext và dữ liệu mẫu (seed)
  Migrations/             EF Core Migrations
  Models/                 Entity, Enum, ViewModel, DTO
  Repositories/           Repository + Unit of Work
  Services/               Nghiệp vụ: đặt sân, thanh toán / hoàn tiền, ví ảo, rút tiền, thông báo, job nền, trợ lý chat
  Views/, wwwroot/        Giao diện Razor, CSS / JS / thư viện
DACN.Tests/               Unit test + kiểm thử tích hợp SQL Server (xUnit)
```
