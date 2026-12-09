# Hướng Dẫn Cài Đặt — LiveContainer + StikDebug (Khuyên Dùng Cho ⚡ ARM64 JIT)

[English](../install-livecontainer.md) · **Tiếng Việt** · [← Trung tâm cài đặt](../../INSTALL.vi.md)

| iOS hỗ trợ | Cần máy tính? | Phiên bản hỗ trợ | Chi phí |
| :--- | :--- | :--- | :--- |
| iOS 15.0 – 27+ | Chỉ lần cài đầu tiên | **0% JIT** & **⚡ ARM64 JIT** *(A10–A19 / M1–M4, iOS 16–27 TXM)* | Miễn phí |

LiveContainer giúp bạn cài Garden Launcher **không tốn giới hạn 3 ứng dụng của Apple** và cho phép tạo **nhiều thùng chứa (container) tách biệt** cho từng bộ mod (ví dụ: 1 container cài Stardew Valley Expanded nặng và 1 container sạch để chơi Co-op).

---

## Chuẩn Bị

- Máy tính Windows, macOS hoặc Linux + cáp USB *(chỉ cần 1 lần cài đầu)*
- **[iloader](https://github.com/nab138/iloader/releases)** trên máy tính
- **[LocalDevVPN](https://apps.apple.com/us/app/localdevvpn/id6755608044)** tải từ App Store
- **[StikDebug](https://github.com/StephenDev0/StikDebug/releases)** *(bắt buộc cho ⚡ ARM64 JIT trên iOS 17.4 – 27+)*
- File IPA Garden Launcher tại [Releases mới nhất](https://github.com/hanprm9-dot/Garden-Launcher-iOS/releases/latest):
  - **Khuyên dùng:** `Garden-Launcher-2.0.6.1-JIT-iOS16-27.ipa` *(iOS 16–27+)*
  - **Hoặc 0% JIT:** `Garden-Launcher-2.0.6.1-iOS16-27.ipa`

---

## 1. Cài LiveContainer + SideStore

1. Kết nối iPhone/iPad với máy tính qua cáp USB và chọn **Tin cậy** (*Trust*).
2. Mở **iloader**, đăng nhập Apple ID, và ở mục **Installers** chọn:
   - **LiveContainer + SideStore (Stable)** cho iOS 15 – 26.3
   - **LiveContainer + SideStore (Nightly)** cho iOS 26.4+
3. Trên iPhone/iPad, tin cậy Apple ID tại **Cài đặt → Cài đặt chung → Quản lý VPN & Thiết bị**.
4. **iOS 16+:** Bật **Chế độ nhà phát triển** tại **Cài đặt → Quyền riêng tư & Bảo mật → Chế độ nhà phát triển** và khởi động lại máy.
5. Bật **LocalDevVPN**, mở **LiveContainer**, và hoàn tất bước nhập chứng chỉ SideStore ban đầu khi app hỏi.

---

## 2. Cài Garden Launcher Bên Trong LiveContainer

1. Mở **LiveContainer → tab Apps**.
2. Nhấn **`+`** ở góc trên bên phải và chọn file `Garden-Launcher-2.0.6.1-*.ipa` vừa tải.
3. Chọn **Private App** *(khuyên dùng để mỗi container có thư mục Documents/Mods/Saves độc lập, sạch sẽ)*.

---

## 3. Cấu Hình LiveContainer

### Cho Bản **0% JIT** (`Garden-Launcher-2.0.6.1-iOS16-27.ipa`)
1. Nhấn giữ vào **Garden Launcher** trong LiveContainer → chọn **Settings**.
2. Bật **Fix File Picker** (nếu dùng bản LiveContainer cũ).
3. Chạy trực tiếp — **không cần StikDebug hay kích JIT!**

### Cho Bản **⚡ ARM64 JIT** (`Garden-Launcher-2.0.6.1-JIT-iOS16-27.ipa`)
1. Cài **StikDebug** qua SideStore (cài ngoài hoặc cùng LiveContainer) và đặt pairing file bằng **iloader → Manage Pairing File → Place**.
2. Nhấn giữ **Garden JIT** trong LiveContainer → chọn **Settings**:
   - Bật **ON** mục **`Launch with JIT`**.
   - Đặt **JIT Enabler** thành **StikDebug** (hoặc **SideStore** trên iOS 16).
   - **Máy TXM iOS 26 / iOS 27 (A15–A19 / M2–M4):** Garden Launcher JIT (`v2.0.5+`) tự động nhúng sẵn `universal.js`, xuất ra `Documents/universal.js` và tự cấu hình `LCAppInfo.plist` cho LiveContainer!
   - Trong **StikDebug → Settings**, nhớ bật **Silent Audio** và **Background Location**.
3. Bật **LocalDevVPN** rồi nhấn **Run** trên **Garden JIT** trong LiveContainer.
4. Khi game tải xong, mở **Mod Garden** (chạm 3 ngón × 2) — thanh bên sẽ hiển thị **`ARM64 JIT`** kèm tầng nhân JIT đang hoạt động (Modes 1–5).

---

## 4. Nhập Dữ Liệu Stardew Valley PC `1.6.15`

Làm theo **[Bước 2 — Nhập Dữ Liệu Bản Quyền Stardew Valley PC 1.6.15](../../INSTALL.vi.md#bước-2--nhập-dữ-liệu-bản-quyền-stardew-valley-pc-1615)** ngay ở màn hình khởi chạy đầu tiên của Garden Launcher (nhấn **Nhập dữ liệu game**).

> [!TIP]
> **Chạy nhiều bộ Mod song song:** Trong LiveContainer, nhấn giữ **Garden JIT → Manage Data Folders** để tạo nhiều thư mục dữ liệu riêng biệt (vd: `SVE-Modded` và `Coop-Sach`) mà không cần cài lại IPA!

---

## Nhắc Gia Hạn Hàng Tuần

1. Bật **LocalDevVPN** khi đang kết nối Wi-Fi.
2. Mở **SideStore** (bên trong LiveContainer) → **My Apps → Refresh All**.
