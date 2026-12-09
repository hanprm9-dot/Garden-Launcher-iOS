# Hướng Dẫn Cài Đặt — SideStore (0% JIT & ⚡ ARM64 JIT)

[English](../install-sidestore.md) · **Tiếng Việt** · [← Trung tâm cài đặt](../../INSTALL.vi.md)

| iOS hỗ trợ | Cần máy tính? | Phiên bản hỗ trợ | Chi phí |
| :--- | :--- | :--- | :--- |
| iOS 14.0 – 27+ | Chỉ lần cài đầu tiên | **0% JIT** & **⚡ ARM64 JIT** *(iOS 16+ qua StikDebug)* | Miễn phí |

> [!NOTE]
> Bạn chỉ cần máy tính (Windows, macOS hoặc Linux) **1 lần duy nhất** để cài SideStore và đặt pairing file. Sau khi thiết lập xong, bạn có thể gia hạn ứng dụng trực tiếp trên iPhone/iPad qua Wi-Fi.

---

## Chuẩn Bị

- Máy tính Windows, macOS hoặc Linux + dây cáp USB (Lightning / USB-C)
- **Riêng Windows:** Cài sẵn [iTunes](https://apps.microsoft.com/detail/9pb2mz1zmb1s) (bản tải trực tiếp từ Apple hoặc driver Apple Devices)
- **Riêng Linux:** Đã cài và bật dịch vụ `usbmuxd`
- Công cụ **[iloader](https://github.com/nab138/iloader/releases)** trên máy tính (tự động cài SideStore và đặt pairing file)
- Ứng dụng **[LocalDevVPN](https://apps.apple.com/us/app/localdevvpn/id6755608044)** tải từ App Store trên iPhone/iPad
- Tài khoản Apple ID và mật mã khóa màn hình đã bật *(iOS yêu cầu có mật mã để tạo pairing file)*
- Tải file IPA Garden Launcher tại [Releases mới nhất](https://github.com/hanprm9-dot/Garden-Launcher-iOS/releases/latest):
  - **0% JIT:** `Garden-Launcher-2.0.6.1-iOS14-15.ipa` (iOS 14–15) hoặc `Garden-Launcher-2.0.6.1-iOS16-27.ipa` (iOS 16–27+)
  - **⚡ ARM64 JIT (iOS 16+):** `Garden-Launcher-2.0.6.1-JIT-iOS16-27.ipa`

---

## 1. Cài SideStore & Bật Chế Độ Nhà Phát Triển

1. Kết nối iPhone/iPad với máy tính qua USB và chọn **Tin cậy** (*Trust*) trên điện thoại.
2. Mở **iloader** trên máy tính và đăng nhập Apple ID của bạn.
3. Trong mục **Installers**, chọn cài **SideStore (Stable)**.
4. Trên iPhone/iPad, tin cậy chứng chỉ Apple ID:
   - Vào **Cài đặt → Cài đặt chung → Quản lý VPN & Thiết bị → [Apple ID của bạn] → Tin cậy**.
5. **Riêng iOS 16+ — Bật Chế độ nhà phát triển (Developer Mode):**
   - Vào **Cài đặt → Quyền riêng tư & Bảo mật → Chế độ nhà phát triển** và bật **ON** (máy sẽ khởi động lại).
   - *(Lưu ý: Mục Chế độ nhà phát triển chỉ hiện ra sau khi bạn đã cài ít nhất 1 ứng dụng sideload như SideStore.)*
   - Sau khi máy khởi động lại, nhấn **Bật** (*Turn On*) và nhập mật mã máy.

---

## 2. Cài Garden Launcher Qua SideStore

1. Mở **LocalDevVPN** và nhấn **Connect** (luôn bật VPN này mỗi khi mở SideStore).
2. Mở **SideStore** và chuyển sang tab **My Apps**.
3. Nhấn dấu **`+`** ở góc trên bên trái và chọn file `Garden-Launcher-2.0.6.1-*.ipa` vừa tải.
4. Chờ cài xong — biểu tượng **Garden Launcher** (hoặc **Garden JIT**) sẽ xuất hiện trên Màn hình chính.

> [!TIP]
> **Nếu bạn dùng bản chuẩn `0% JIT`:** Bạn đã hoàn tất bước sideload! Chuyển thẳng sang **[Bước 2 — Nhập Dữ Liệu Stardew Valley PC 1.6.15](../../INSTALL.vi.md#bước-2--nhập-dữ-liệu-bản-quyền-stardew-valley-pc-1615)**.

---

## 3. Kích Hoạt ⚡ ARM64 JIT Bằng StikDebug *(Tùy chọn — Chỉ Dành Cho Bản JIT)*

Chỉ làm mục này nếu bạn cài **`Garden-Launcher-2.0.6.1-JIT-iOS16-27.ipa`** (iOS 16.0 – 27+).

### Thiết lập StikDebug (1 lần duy nhất)
1. Tải file IPA **StikDebug** mới nhất từ [StephenDev0/StikDebug Releases](https://github.com/StephenDev0/StikDebug/releases) và cài qua SideStore.
2. Cắm cáp iPhone/iPad vào máy tính, mở **iloader → Manage Pairing File**, rồi bấm **Place** bên cạnh **StikDebug**.
3. Trên iPhone/iPad, bật **LocalDevVPN** và mở **StikDebug** 1 lần để xác nhận đã nhận máy.

### Cài đặt bổ sung cho iOS 26 / iOS 27 (TXM & Non-TXM)
1. Mở **StikDebug → Settings** và bật **Silent Audio** cùng **Background Location** (cấp quyền Vị trí khi được hỏi).
2. Kiểm tra dòng chip trên StikDebug:
   - **Máy có TXM (A15–A19 / M2–M4 chạy iOS 26/27):** Garden Launcher JIT đã nhúng sẵn `universal.js` và tự xuất ra **`Tệp → Trên iPhone của tôi → Garden JIT → universal.js`**. Chọn `universal.js` làm JIT script trong StikDebug.
   - **Máy không có TXM (A12–A14 / M1 chạy iOS 26):** Garden Launcher tự động chạy **Mode 4 Mirrored RX/RW** — không cần thêm script!

### Mở Game Kèm JIT
1. Bật **LocalDevVPN** (cần kết nối Wi-Fi; nếu dùng 4G/5G thì bật tạm Chế độ máy bay + LocalDevVPN cho tới khi game mở xong).
2. Mở **StikDebug** → nhấn **Connect App** → chọn **Garden JIT**.
3. Khi game mở lên, thanh bên **Mod Garden** sẽ hiện huy hiệu **`ARM64 JIT`**.

---

## Nhắc Gia Hạn Hàng Tuần

Ứng dụng ký bằng Apple ID miễn phí có hạn **7 ngày**. Trước khi hết hạn:
1. Bật **LocalDevVPN** khi đang kết nối Wi-Fi.
2. Mở **SideStore → My Apps → Refresh All**.
