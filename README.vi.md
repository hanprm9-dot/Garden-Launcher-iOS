<div align="center">

<p>
  <a href="README.md">English</a> &nbsp;·&nbsp;
  <strong>Tiếng Việt</strong> &nbsp;·&nbsp;
  <a href="INSTALL.vi.md">Hướng dẫn cài đặt</a> &nbsp;·&nbsp;
  <a href="https://hanprm9-dot.github.io/Garden-Launcher-iOS/">Trang web</a> &nbsp;·&nbsp;
  <a href="https://discord.gg/tuTKv9xQ2Z">Discord</a>
</p>

<img src="assets/Garden-Launcher-Icon.png" alt="Logo Garden Launcher" width="104" height="104" />

<h1>Garden Launcher iOS</h1>

<p>
  Trình cài đặt, quản lý Mod và khởi chạy <strong>Stardew Valley PC 1.6.15</strong> + <strong>SMAPI 4.5.2</strong> trên iOS &amp; iPadOS — chạy gốc <strong>0% JIT</strong> và hỗ trợ tùy chọn <strong>⚡ ARM64 Mono JIT</strong>.
</p>

<p>
  <a href="https://github.com/hanprm9-dot/Garden-Launcher-iOS/releases/latest">
    <img src="https://img.shields.io/github/v/release/hanprm9-dot/Garden-Launcher-iOS?style=flat-square&color=2ea44f&label=Phiên%20bản" alt="Phiên bản mới nhất" />
  </a>
  <a href="https://github.com/hanprm9-dot/Garden-Launcher-iOS/releases">
    <img src="https://img.shields.io/github/downloads/hanprm9-dot/Garden-Launcher-iOS/total?style=flat-square&color=0969da&label=Lượt%20tải" alt="Lượt tải" />
  </a>
  <img src="https://img.shields.io/badge/iOS%20%2F%20iPadOS-14.0%20–%2027+-111827?style=flat-square&logo=apple&logoColor=white" alt="iOS 14-27+" />
  <img src="https://img.shields.io/badge/SMAPI-4.5.2-8957e5?style=flat-square" alt="SMAPI 4.5.2" />
  <a href="LICENSE">
    <img src="https://img.shields.io/badge/Giấy%20phép-MIT-f59e0b?style=flat-square" alt="Giấy phép MIT" />
  </a>
  <a href="https://discord.gg/tuTKv9xQ2Z">
    <img src="https://img.shields.io/badge/Discord-Tham%20gia-5865F2?style=flat-square&logo=discord&logoColor=white" alt="Discord" />
  </a>
  <a href="https://ko-fi.com/gardenlc/">
    <img src="https://img.shields.io/badge/Ko--fi-Ủng%20hộ-FF5E5B?style=flat-square&logo=ko-fi&logoColor=white" alt="Ko-fi" />
  </a>
</p>

</div>

> [!IMPORTANT]
> **Launcher mã nguồn mở sạch 100% (0% tệp bản quyền game)**
> Garden Launcher **không** chứa bất kỳ tệp tài nguyên hay tệp nhị phân bản quyền nào của ConcernedApe LLC. Bạn cần nạp dữ liệu từ bản **Stardew Valley PC 1.6.15** hợp pháp của chính mình (Steam hoặc GOG).

---

## Yêu cầu hệ thống

- **iOS / iPadOS 14.0 trở lên** *(khuyên dùng iOS 16.0+ cho bản `UIScene` và `⚡ ARM64 JIT`)*
- Dữ liệu bản quyền **Stardew Valley PC 1.6.15** (`Content/` + 4 tệp `.dll` lõi PC)
- Công cụ cài IPA trên iOS (**TrollStore**, **SideStore**, **LiveContainer**, **Sideloadly**, hoặc chứng chỉ ký)

---

## Tải về (`v3.0.15`)

Chọn đúng bản IPA phù hợp với phiên bản iOS và nhu cầu của bạn:

| Phiên bản | iOS hỗ trợ | Bundle ID | Kiến trúc / Hỗ trợ Mod | Link tải |
| :--- | :--- | :--- | :--- | :--- |
| **Bản chuẩn (iOS 14–15)** | iOS / iPadOS 14.0 – 15.x | `com.gardenlauncher.sdvios` | **0% JIT + Nhân Harmony thực** (Mono Interpreter Detour · Classic `UIApplicationDelegate`) | [`Garden-Launcher-3.0.15-iOS14-15.ipa`](https://github.com/hanprm9-dot/Garden-Launcher-iOS/releases/download/v3.0.15/Garden-Launcher-3.0.15-iOS14-15.ipa) |
| **Bản chuẩn (iOS 16–27+)** | iOS / iPadOS 16.0 – 27+ | `com.gardenlauncher.sdvios` | **0% JIT + Nhân Harmony thực** (Mono Interpreter Detour · Modern `UIScene`) | [`Garden-Launcher-3.0.15-iOS16-27.ipa`](https://github.com/hanprm9-dot/Garden-Launcher-iOS/releases/download/v3.0.15/Garden-Launcher-3.0.15-iOS16-27.ipa) |
| **⚡ ARM64 JIT (iOS 16–27+)** | iOS / iPadOS 16.0 – 27+ (A10–A19 / M1–M4) | `com.gardenlauncher.sdvios.jit` | **ARM64 Mono JIT thực + Harmony 5 tầng** (tốc độ tải nhanh nhất + hỗ trợ TXM) | [`Garden-Launcher-3.0.15-JIT-iOS16-27.ipa`](https://github.com/hanprm9-dot/Garden-Launcher-iOS/releases/download/v3.0.15/Garden-Launcher-3.0.15-JIT-iOS16-27.ipa) |

> [!TIP]
> Chưa biết chọn bản nào? Hãy bắt đầu với **Bản chuẩn (0% JIT)** — từ **`v3.0.0`**, bản 0% JIT đã chạy được **Mod C# Harmony thực** (Portraiture, SpaceCore, UI Info Suite 2, CJB, GMCM, Stardew Valley Expanded, Ridgeside Village, Shader...) trên mọi iPhone/iPad gốc không cần kích JIT. Chọn **⚡ ARM64 JIT** nếu bạn muốn thêm tốc độ biên dịch mã máy ARM64 và tải modpack nặng nhanh nhất qua **LiveContainer + StikDebug** hoặc **TrollStore**.

---

## Bắt đầu nhanh (4 bước)

1. Tải đúng tệp `.ipa` tại [Releases](https://github.com/hanprm9-dot/Garden-Launcher-iOS/releases/latest) (hoặc bảng ở trên).
2. Cài IPA theo hướng dẫn chi tiết tại **[Hướng dẫn cài đặt (`INSTALL.vi.md`)](INSTALL.vi.md)** — có đủ từng bước Tiếng Việt cho **TrollStore**, **SideStore**, **LiveContainer + StikDebug (gồm iOS 26/27 TXM)**, **Sideloadly** và **Chứng chỉ (KSign / ESign / Feather)**.
3. Mở **Garden Launcher** → chọn ngôn ngữ (**Tiếng Việt** hoặc **English**) → bấm **Nhập dữ liệu game** và chọn thư mục hoặc file nén (`.zip` / `.rar` / `.7z`) **Stardew Valley PC 1.6.15** của bạn.
4. Đóng rồi mở lại app. Khi game tải xong, **chạm 3 ngón tay × 2 lần** bất kỳ đâu để mở **Mod Garden**.

> [!NOTE]
> **Nâng cấp từ bản cũ?** Chỉ cần **cài đè trực tiếp IPA mới** với cùng Bundle ID — **KHÔNG xóa app cũ trước**. Toàn bộ Save, Mod, QuickSave và Cài đặt được giữ nguyên 100%.

---

## Tài liệu hướng dẫn (Tiếng Việt)

- **[Trung tâm cài đặt (`INSTALL.vi.md`)](INSTALL.vi.md)** — So sánh ưu/nhược điểm từng cách cài & hướng dẫn nạp dữ liệu PC 1.6.15
  - [Cài bằng SideStore](docs/vi/install-sidestore.md) · [Cài LiveContainer + StikDebug (⚡ JIT)](docs/vi/install-livecontainer.md) · [Cài TrollStore / Sideloadly / Chứng chỉ](docs/vi/install-trollstore-cert.md)
- **[Hướng dẫn cài Mod](docs/vi/modding.md)** — Cài Mod qua Mod Garden, hỗ trợ Harmony trên cả 0% JIT & JIT, sửa lỗi thiếu DLL / bản Android `-nrt`
- **[Hướng dẫn Co-op LAN & VPN](docs/vi/coop.md)** — Chơi chung 2 chiều PC ↔ iOS, Radar tự quét phòng LAN, Tailscale & ZeroTier
- **[Câu hỏi thường gặp & Sửa lỗi](docs/vi/faq.md)** — Tối ưu RAM cho máy 4GB/6GB, mẹo điều khiển & xử lý lỗi thường gặp
- **[Lịch sử phiên bản](CHANGELOG.md)** — Toàn bộ thay đổi từ `v1.0.0` đến `v3.0.15`

---

## Tính năng chính

- **Nhân Harmony Thực Kép (`v3.0.0`):** Chạy đầy đủ hook C# Harmony trên **cả hai** bản **0% JIT** (Mono 8.0.33 Interpreter Detour kèm no-inline chọn lọc — 0% ghi bộ nhớ thực thi, chạy iOS 14–27+ gốc) và **⚡ ARM64 Mono JIT** (vá mã máy ARM64 5 tầng, tự tích hợp `universal.js` TXM), có công tắc Chế độ An toàn trong **Cài đặt → Hiệu năng**.
- **Trình quản lý Mod Garden (7 Tab tối giản):** Chạm **3 ngón × 2** mọi lúc để cài `.zip`/`.rar`/`.7z`/`.xnb`/thư mục, sửa `config.json` trực quan, chuyển Hồ sơ Mod, sửa lỗi hoa-thường APFS, xem Console Log SMAPI trực tiếp và Chẩn đoán xung đột tự động.
- **Điều khiển Mobile & Thiết bị ngoài:** 4 chế độ cảm ứng (*Vô hình*, *2 Nút*, *Chạm đi A\**, *Kết hợp Hybrid*), nhắm chính xác từng ô chéo khi cuốc/trồng/tưới, **Auto-Tool** (tự bật ở Chạm đi), kéo thả nội thất trực tiếp kèm lưới xanh/đỏ, ô báo vị trí đặt/trồng, **Edit Layout** hút nam châm kèm nút Chữ nhật/Vuông/Tròn, cùng hỗ trợ đầy đủ tay cầm MFi / Xbox / PS5 và bàn phím/chuột Bluetooth.
- **Save đa nền tảng & Co-op LAN 2 chiều:** Nhập/xuất Save giữa PC, Android và iOS (tự xóa UTF-8 BOM & chuẩn hóa APFS), 20 ô QuickSave trong game, Radar tự quét phòng LAN (`UDP 24642`) 1 chạm vào ngay và mã đồng bộ `#COOP`.
- **Khiên RAM & Hiệu năng:** HUD RAM/FPS thực tùy chọn (mặc định tắt), tiết kiệm pin 60/45/30 FPS, tự dọn bộ nhớ trước khi iOS tràn Jetsam và cập nhật Safe Area tức thì khi xoay máy.

---

## Cộng đồng & Ủng hộ

- **Hỏi đáp & Báo lỗi:** Tham gia [Discord cộng đồng](https://discord.gg/tuTKv9xQ2Z) hoặc mở [GitHub Issue](https://github.com/hanprm9-dot/Garden-Launcher-iOS/issues/new/choose).

### Ủng hộ phát triển (Donate)

Garden Launcher iOS **miễn phí 100%, mã nguồn mở và không quảng cáo**. Nếu bạn muốn mời tác giả một ly cà phê tiếp lửa cập nhật:

| Việt Nam — VietQR (NAPAS 24/7) | Quốc tế — Ko-fi |
| :---: | :---: |
| **VietinBank** · STK: `14270686`<br /><img src="docs/assets/vietqr-garden.png" alt="VietQR VietinBank 14270686" width="190" /> | Hỗ trợ PayPal, Thẻ Visa/Master hoặc Apple Pay<br /><br /><a href="https://ko-fi.com/gardenlc/"><img src="https://img.shields.io/badge/Ko--fi-Ủng%20hộ-FF5E5B?style=for-the-badge&logo=ko-fi&logoColor=white" alt="Ủng hộ qua Ko-fi" /></a> |

---

## Ghi nhận & Giấy phép

- **ConcernedApe (Eric Barone)** — Tác giả *Stardew Valley*. Mọi bản quyền trò chơi thuộc về ConcernedApe LLC.
- **[DeadAKJ/SDViosport](https://github.com/DeadAKJ/SDViosport)**, **[SMAPI (Pathoschild)](https://smapi.io/)**, **Nguyễn Ngọc Nguyên ([@Mudkip267](https://github.com/Mudkip267/Garden-Launcher-iOS))**, **[LiveContainer](https://github.com/khanhduytran0/LiveContainer)**, **[StikDebug](https://github.com/StephenDev0/StikDebug)**, **[miniz](https://github.com/richgel999/miniz)**, **[zsign](https://github.com/zhlynn/zsign)**, **MonoGame** và **.NET 8**.
- Phát hành theo **[Giấy phép MIT](LICENSE)** · Dự án cộng đồng, không liên kết trực tiếp với ConcernedApe LLC.
