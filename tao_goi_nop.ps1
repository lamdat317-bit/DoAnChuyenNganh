# Tạo bản nộp sạch của đồ án: bỏ file build, cấu hình riêng có mật khẩu, thư mục trùng lặp.
# Cách chạy (PowerShell, tại thư mục chứa DACN.sln):  .\tao_goi_nop.ps1
# Kết quả: thư mục ..\DACN_nop và file ..\DACN_nop.zip
param([string]$Dest = (Join-Path (Split-Path $PSScriptRoot -Parent) "DACN_nop"))

$src = $PSScriptRoot
if (Test-Path $Dest) { Remove-Item $Dest -Recurse -Force }

# Không đưa vào bản nộp:
#   .vs .git bin obj TestResults : file của Visual Studio / Git / bản build
#   wwwroot\uploads              : ảnh người dùng tải lên khi chạy thử
#   DoAnChuyenNganh-main         : bản sao trùng của chính đồ án
#   smtp.local.json              : mật khẩu ứng dụng Gmail (dùng smtp.local.example.json làm mẫu)
#   *.user                       : cấu hình cá nhân của Visual Studio
robocopy $src $Dest /E /XD .vs .git bin obj TestResults uploads DoAnChuyenNganh-main .claude /XF smtp.local.json *.user /NFL /NDL /NJH /NJS /NP | Out-Null
if ($LASTEXITCODE -ge 8) { throw "Sao chép thất bại (robocopy mã $LASTEXITCODE)" }

if (Get-ChildItem $Dest -Recurse -Filter smtp.local.json) { throw "Bản nộp vẫn còn smtp.local.json, dừng lại." }

$zip = "$Dest.zip"
if (Test-Path $zip) { Remove-Item $zip -Force }
Compress-Archive -Path (Join-Path $Dest "*") -DestinationPath $zip
Write-Host "Đã tạo $Dest và $zip"
