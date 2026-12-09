# Hướng Dẫn Cài Đặt — TrollStore, Sideloadly & Chứng Chỉ Ký

[English](../install-trollstore-cert.md) · **Tiếng Việt** · [← Trung tâm cài đặt](../../INSTALL.vi.md)

---

## TrollStore

| iOS hỗ trợ | Cần máy tính? | Phiên bản hỗ trợ | Chi phí |
| :--- | :--- | :--- | :--- |
| iOS 14.0 – 17.0 *(trừ 16.7.x+ / 17.0.1+)* | Không | **0% JIT** & **⚡ ARM64 JIT** *(vĩnh viễn)* | Miễn phí |

1. Cài **TrollStore** theo hướng dẫn chuẩn tại [ios.cfw.guide/installing-trollstore](https://ios.cfw.guide/installing-trollstore/).
2. Tải đúng file IPA từ [Releases mới nhất](https://github.com/hanprm9-dot/Garden-Launcher-iOS/releases/latest):
   - **iOS 14.0 – 15.x:** `Garden-Launcher-2.0.6.1-iOS14-15.ipa`
   - **iOS 16.0 – 17.0 (0% JIT):** `Garden-Launcher-2.0.6.1-iOS16-27.ipa`
   - **iOS 16.0 – 17.0 (⚡ ARM64 JIT):** `Garden-Launcher-2.0.6.1-JIT-iOS16-27.ipa`
3. Mở file `.ipa` trong Safari / Tệp → nhấn **Chia sẻ** → chọn **TrollStore** → nhấn **Install**.
4. *(Chỉ cho bản JIT)* Trong TrollStore, chạm vào **Garden JIT** → chọn **Open with JIT** (JIT gốc vĩnh viễn — không cần VPN hay máy tính!).
5. Tiếp tục **[Bước 2 — Nhập Dữ Liệu Stardew Valley PC 1.6.15](../../INSTALL.vi.md#bước-2--nhập-dữ-liệu-bản-quyền-stardew-valley-pc-1615)**.

---

## Sideloadly

| iOS hỗ trợ | Cần máy tính? | Phiên bản hỗ trợ | Chi phí |
| :--- | :--- | :--- | :--- |
| iOS 14.0 – 27+ | Có (gia hạn mỗi 7 ngày) | **0% JIT** | Miễn phí |

1. Cài **[Sideloadly](https://sideloadly.io/)** trên máy tính Windows hoặc macOS *(Windows cần cài thêm iTunes)*.
2. Tải bản **0% JIT** tương ứng từ [Releases mới nhất](https://github.com/hanprm9-dot/Garden-Launcher-iOS/releases/latest):
   - `Garden-Launcher-2.0.6.1-iOS14-15.ipa` (iOS 14–15)
   - `Garden-Launcher-2.0.6.1-iOS16-27.ipa` (iOS 16–27+)
3. Cắm iPhone/iPad vào máy tính qua USB, kéo file `.ipa` vào Sideloadly, nhập Apple ID rồi bấm **Start**.
4. Trên điện thoại:
   - Tin cậy Apple ID tại **Cài đặt → Cài đặt chung → Quản lý VPN & Thiết bị**.
   - *(iOS 16+)* Bật **Chế độ nhà phát triển** tại **Cài đặt → Quyền riêng tư & Bảo mật → Chế độ nhà phát triển** và khởi động lại.
5. Tiếp tục **[Bước 2 — Nhập Dữ Liệu Stardew Valley PC 1.6.15](../../INSTALL.vi.md#bước-2--nhập-dữ-liệu-bản-quyền-stardew-valley-pc-1615)**.

---

## Chứng Chỉ Ký (KSign / ESign / Feather)

| iOS hỗ trợ | Cần máy tính? | Phiên bản hỗ trợ | Chi phí |
| :--- | :--- | :--- | :--- |
| iOS 14.0 – 27+ | Không *(cho bản 0% JIT)* | **0% JIT** *(khuyên dùng)* | Miễn phí / Có phí |

> [!WARNING]
> Chứng chỉ doanh nghiệp miễn phí / chia sẻ công khai có thể bị Apple thu hồi (revoke) bất kỳ lúc nào khiến ứng dụng không mở được cho tới khi ký lại. Hãy thường xuyên sao lưu Save qua **Mod Garden → Saves → Xuất Save**, hoặc dùng chứng chỉ Apple Developer cá nhân trả phí / SideStore.

1. Tải bản **0% JIT** tương ứng từ [Releases mới nhất](https://github.com/hanprm9-dot/Garden-Launcher-iOS/releases/latest):
   - `Garden-Launcher-2.0.6.1-iOS14-15.ipa` (iOS 14–15)
   - `Garden-Launcher-2.0.6.1-iOS16-27.ipa` (iOS 16–27+)
2. Nhập file `.ipa` vào **KSign**, **ESign**, hoặc **Feather**.
3. Ký bằng chứng chỉ của bạn *(giữ nguyên Bundle ID `com.gardenlauncher.sdvios` khi nâng cấp để không mất Save & Mod!)* rồi nhấn **Cài đặt**.
4. Nếu lần đầu mở hiện cảnh báo, vào **Cài đặt → Cài đặt chung → Quản lý VPN & Thiết bị** để tin cậy chứng chỉ.
5. Tiếp tục **[Bước 2 — Nhập Dữ Liệu Stardew Valley PC 1.6.15](../../INSTALL.vi.md#bước-2--nhập-dữ-liệu-bản-quyền-stardew-valley-pc-1615)**.
