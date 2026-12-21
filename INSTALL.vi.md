# Hướng Dẫn Cài Đặt Garden Launcher iOS

[English](INSTALL.md) · **Tiếng Việt** · [← Trang chủ](README.vi.md)

Trang này giúp bạn chọn cách cài đặt **Garden Launcher iOS (`v3.0.15`)** phù hợp nhất và nhập dữ liệu bản quyền **Stardew Valley PC 1.6.15** trên iPhone hoặc iPad.

> [!WARNING]
> Garden Launcher **chỉ hoạt động trên iOS / iPadOS 14.0 trở lên**. Không hỗ trợ iOS 13 trở xuống.

> [!TIP]
> Không rõ máy bạn đang chạy iOS / iPadOS bản nào? Mở **Cài đặt → Cài đặt chung → Giới thiệu → Phiên bản iOS** (hoặc xem [hướng dẫn của Apple](https://support.apple.com/en-us/109065)).

---

## Bước 1 — Chọn Phương Pháp Cài Đặt

Nhấn vào tên bất kỳ phương pháp nào trong bảng dưới đây để mở hướng dẫn chi tiết từng bước:

| Phương pháp | iOS hỗ trợ | Cần máy tính? | Phiên bản hỗ trợ | Chi phí |
| :--- | :--- | :--- | :--- | :--- |
| **[TrollStore](docs/vi/install-trollstore-cert.md#trollstore)** | iOS 14.0 – 17.0 *(tùy dòng máy)* | Không\* | **0% JIT** & **⚡ ARM64 JIT** *(vĩnh viễn, không cần gia hạn 7 ngày)* | Miễn phí |
| **[SideStore](docs/vi/install-sidestore.md)** | iOS 14.0 – 27+ | Chỉ lần đầu | **0% JIT** & **⚡ ARM64 JIT** *(qua StikDebug)* | Miễn phí |
| **[LiveContainer + SideStore](docs/vi/install-livecontainer.md)** | iOS 15.0 – 27+ | Chỉ lần đầu | **0% JIT** & **⚡ ARM64 JIT** *(tốt nhất cho iOS 26/27 TXM & vượt giới hạn 3 app)* | Miễn phí |
| **[Sideloadly](docs/vi/install-trollstore-cert.md#sideloadly)** | iOS 14.0 – 27+ | Có (gia hạn 7 ngày) | **0% JIT** | Miễn phí |
| **[Chứng chỉ ký (KSign / ESign / Feather)](docs/vi/install-trollstore-cert.md#chứng-chỉ-ký-ksign--esign--feather)** | iOS 14.0 – 27+ | Không\* | **0% JIT** *(hoặc **⚡ JIT** nếu ghép thêm StikDebug)* | Miễn phí / Có phí |

> [!NOTE]
> **0% JIT vs ⚡ ARM64 JIT — Nên tải file IPA nào?**
> - **Bản chuẩn (`0% JIT` + Nhân Harmony thực):** Chạy được trên **mọi** phương pháp cài phía trên mà không cần kích JIT hay kết nối debugger. Từ **`v3.0.0`**, chạy trực tiếp **Mod C# Harmony thực** (Portraiture, SpaceCore, UI Info Suite 2, CJB, GMCM, Stardew Valley Expanded, Ridgeside Village, shader tùy chỉnh...) ngay trên iOS 14–27+ gốc!
>   - Dùng **`Garden-Launcher-3.0.15-iOS14-15.ipa`** cho **iOS 14.0 – 15.x**.
>   - Dùng **`Garden-Launcher-3.0.15-iOS16-27.ipa`** cho **iOS 16.0 – 27+**.
> - **⚡ ARM64 JIT (`Garden-Launcher-3.0.15-JIT-iOS16-27.ipa`, iOS 16.0+):** Kích hoạt nhân ARM64 Mono JIT thực + vá mã máy Harmony 5 tầng cho tốc độ tải modpack nặng và hiệu năng cao nhất trên chip **A10–A19 & M1–M4** qua **LiveContainer + StikDebug**, **SideStore + StikDebug**, hoặc **TrollStore**.

---

## Phương Pháp Nào Phù Hợp Nhất Với Bạn?

### TrollStore
Lựa chọn số 1 nếu thiết bị của bạn nằm trong vùng hỗ trợ.
- **Ưu điểm:** Ký vĩnh viễn (không bao giờ hết hạn sau 7 ngày), không giới hạn số lượng app, chạy cả 0% JIT lẫn ARM64 JIT gốc mà không cần máy tính.
- **Nhược điểm:** Chỉ hỗ trợ một số phiên bản iOS cũ nhất định (iOS 14.0 – 17.0, ngoại trừ 16.7.x+ và 17.0.1+).

### LiveContainer + SideStore *(Khuyên dùng cho ⚡ ARM64 JIT & iOS mới nhất)*
Lựa chọn miễn phí tốt nhất trên iOS 15 – 27+ nếu bạn muốn dùng **⚡ ARM64 JIT** hoặc giữ trống 3 slot App ID miễn phí của Apple cho ứng dụng khác.
- **Ưu điểm:** Miễn phí, hỗ trợ tới iOS 26/27+ mới nhất, vượt giới hạn 3 ứng dụng của Apple, tạo được nhiều thùng chứa (container) tách biệt cho từng bộ mod, và tự động nhận cấu hình `universal.js` + `LCAppInfo.plist` từ Garden Launcher JIT.
- **Nhược điểm:** Cần máy tính 1 lần duy nhất để cài SideStore + tạo pairing file; gia hạn hàng tuần ngay trên máy qua Wi-Fi cùng LocalDevVPN.

### SideStore
Lựa chọn miễn phí tốt nhất trên iOS 14 – 27+ nếu bạn muốn đặt biểu tượng Garden Launcher trực tiếp ngoài Màn hình chính.
- **Ưu điểm:** Miễn phí, gia hạn trực tiếp trên điện thoại qua Wi-Fi (không cần máy tính sau lần cài đầu), hỗ trợ cả 0% JIT và ⚡ ARM64 JIT qua StikDebug.
- **Nhược điểm:** Tính vào giới hạn 3 ứng dụng hoạt động của Apple ID miễn phí; cần gia hạn mỗi 7 ngày.

### Sideloadly
Cách cài nhanh nhất nếu bạn chỉ cần **0% JIT** và đang sẵn máy tính Windows/macOS.
- **Ưu điểm:** Kéo thả cài cực nhanh, không cần VPN hay pairing file cho bản 0% JIT.
- **Nhược điểm:** Phải cắm cáp vào máy tính mỗi 7 ngày để gia hạn.

### Chứng chỉ ký (KSign / ESign / Feather)
Phù hợp nếu bạn **không có máy tính** và chỉ cần **0% JIT**.
- **Ưu điểm:** Cài trực tiếp trên iPhone/iPad không cần máy tính; chứng chỉ Apple Developer trả phí dùng được tới 1 năm và không giới hạn 3 app.
- **Nhược điểm:** Chứng chỉ miễn phí / chứng chỉ doanh nghiệp công khai có thể bị Apple thu hồi (revoke) bất kỳ lúc nào khiến app không mở được cho tới khi ký lại; kích hoạt ⚡ ARM64 JIT vẫn cần pairing file tạo từ máy tính.

---

## Bước 2 — Nhập Dữ Liệu Bản Quyền Stardew Valley PC `1.6.15`

Garden Launcher chứa **0% tệp bản quyền game**. Sau khi cài xong file IPA, bạn cần nhập dữ liệu từ bản **Stardew Valley PC 1.6.15** hợp pháp của chính mình (Steam hoặc GOG):

### Cách A — Nhập File Nén Hoặc Thư Mục Ngay Trong App *(Khuyên dùng)*
1. Trên máy tính, nén thư mục **Stardew Valley `1.6.15`** thành file `.zip`, `.rar` hoặc `.7z` (hoặc chép thẳng thư mục) sang iPhone/iPad qua AirDrop, iCloud Drive hoặc cáp USB.
2. Mở **Garden Launcher** và chọn ngôn ngữ (**Tiếng Việt** hoặc **English**).
3. Nhấn **Nhập dữ liệu game** (*Import Game Data*) rồi chọn file nén hoặc thư mục game.
4. Chờ cả **4 dấu tích lõi** chuyển xanh, sau đó vuốt đóng hẳn ứng dụng trong đa nhiệm iOS rồi mở lại.

### Cách B — Chép Thủ Công Qua Ứng Dụng Tệp (Apple Files)
Chép các mục sau vào **`Trên iPhone của tôi → Garden Launcher → StardewValley/`** *(hoặc vào `Documents/StardewValley/` trong thư mục dữ liệu LiveContainer)*:

```text
StardewValley/
├── Content/                    # Toàn bộ thư mục Content của bản PC 1.6.15
├── Stardew Valley.dll
├── StardewValley.GameData.dll
├── xTile.dll
└── BmFont.dll
```

> [!NOTE]
> **SMAPI 4.5.2** mã nguồn mở (LGPL-3.0) cùng các thư viện bổ trợ MIT (`Newtonsoft.Json.dll`, `Pintail.dll`, `TMXTile.dll`, `Lidgren.Network.dll`) đã được tích hợp và tự động cập nhật sẵn trong Garden Launcher.

---

## Nâng Cấp An Toàn (`v1.x / v2.0.x` → `v3.0.15`)

> [!CAUTION]
> **TUYỆT ĐỐI KHÔNG xóa ứng dụng Garden Launcher cũ trước khi nâng cấp!** Gỡ app sẽ xóa toàn bộ Save, Mod, các ô QuickSave và Cài đặt bên trong thiết bị.

1. Tải bản `v3.0.15` `.ipa` có **cùng Bundle ID** (`com.gardenlauncher.sdvios` cho 0% JIT, hoặc `com.gardenlauncher.sdvios.jit` cho JIT).
2. Cài đè trực tiếp **lên trên** ứng dụng hiện có bằng TrollStore / SideStore / LiveContainer / Sideloadly / công cụ ký của bạn.
3. Mở app — 100% Save, Mod, Hồ sơ Mod và Cài đặt được giữ nguyên vẹn (`0Harmony.dll` & `MonoMod.Common.dll` tự cập nhật).

---

## Bước Tiếp Theo

- **Cài Mod:** Chạm **3 ngón tay × 2 lần** trong game để mở **Mod Garden**, hoặc đọc [Hướng dẫn cài Mod](docs/vi/modding.md).
- **Chơi Co-op Multiplayer:** Xem [Hướng dẫn Co-op LAN & VPN](docs/vi/coop.md).
- **Cần hỗ trợ?** Xem [Câu hỏi thường gặp & Sửa lỗi](docs/vi/faq.md) hoặc tham gia [Discord cộng đồng](https://discord.gg/tuTKv9xQ2Z).
