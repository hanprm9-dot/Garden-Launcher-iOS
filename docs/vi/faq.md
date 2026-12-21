# Câu Hỏi Thường Gặp & Sửa Lỗi (FAQ)

[English](../faq.md) · **Tiếng Việt** · [← Trang chủ](../../README.vi.md) · [Trung tâm cài đặt](../../INSTALL.vi.md)

---

### Garden Launcher hỗ trợ những phiên bản iOS / iPadOS nào?
Garden Launcher `v3.0.15` phát hành **3 bản IPA chính thức** cho **iOS & iPadOS 14.0 – 27+**:
- **`Garden-Launcher-3.0.15-iOS14-15.ipa`** — **0% JIT + Nhân Harmony thực**, Classic `UIApplicationDelegate` (`iOS 14.0 – 15.x`).
- **`Garden-Launcher-3.0.15-iOS16-27.ipa`** — **0% JIT + Nhân Harmony thực**, Modern `UIScene` (`iOS 16.0 – 27+`).
- **`Garden-Launcher-3.0.15-JIT-iOS16-27.ipa`** — **⚡ ARM64 Mono JIT + Harmony 5 tầng** (`iOS 16.0 – 27+`, chip A10–A19 / M1–M4 qua LiveContainer + StikDebug hoặc TrollStore).

---

### Cập nhật bản mới có làm mất Save hoặc Mod không?
**Không!** Hãy cài đè trực tiếp file `.ipa` mới **lên trên** app cũ với **cùng Bundle ID** (`com.gardenlauncher.sdvios` cho 0% JIT, hoặc `com.gardenlauncher.sdvios.jit` cho JIT). **Tuyệt đối không gỡ app cũ trước.**

---

### Đổi ngôn ngữ giữa Tiếng Việt và English ở đâu?
- Lần đầu mở app, chọn **Tiếng Việt** hoặc **English**.
- Bất cứ lúc nào sau đó, mở **Mod Garden** (chạm 3 ngón × 2) → nhấn nút **`EN | VI`** ở góc trên phải hoặc đổi trong **Cài đặt → Hiệu năng (Engine)**. Toàn bộ giao diện đổi tức thì không cần khởi động lại.

---

### Mod Garden báo `Thiếu tệp DLL` (vd: `SDV-Radiance`)
Lỗi này xảy ra khi thư mục mod có `manifest.json` khai báo `EntryDll` nhưng thiếu file `.dll` biên dịch — thường do:
1. Bạn tải nhầm file **`Source code (zip)` trên GitHub** (chỉ có `.csproj`/thư mục mã nguồn, không có `.dll`), **hoặc**
2. Bạn chỉ cài **gói Việt hóa (`i18n/`)** mà chưa cài mod gốc trước.

**Cách sửa:** Xóa thư mục mod bị lỗi trong **Mod Garden → Thư viện**, tải lại bản **Main Files `.zip`** đã biên dịch từ **Nexus Mods**, rồi cài lại.
*(Mẹo cho **SDV-Radiance**: vì iOS chạy nhân PC, hãy mở Generic Mod Config Menu hoặc gắn phím `F6` rồi chỉnh preset sang **Low Spec** hoặc **Performance** để đạt FPS mượt.)*

---

### Treo màn hình "Saving..." vô tận khi dùng SpaceCore / Polyamory Sweet
- Từ `v2.0.6+`, Garden Launcher tích hợp sẵn **Cầu tuần tự hóa SpaceCore Zero-Harmony** tự động vá lỗi treo khi lưu khu vực tùy chỉnh (vd: `LantanaLagoon`).
- Hãy kiểm tra chắc chắn bạn đã cài **bản PC 1.6 chính thức** của **SpaceCore** từ Nexus Mods — **không** dùng bản Android SMAPI `-nrt`.

---

### Mẹo Điều Khiển Cảm Ứng (`v2.0.6.1`)
- **Cuốc đất, Trồng cây & Tưới nước chính xác:** Trong chế độ Chạm đi, cầm **Cuốc** chạm ô đất sẽ tự đi tới và cuốc như Mobile (không tự đổi sang Cuốc khi cầm vật khác); chạm ô chéo khi trồng hạt hoặc tưới nước đánh trúng chính xác ô đã chạm.
- **Tự chọn công cụ (Auto-Tool):** Mặc định **TẮT** từ `v2.0.6.1` (bật lại trong **Mod Garden → Điều khiển → Hỗ trợ & Chiến đấu** nếu muốn tự chọn công cụ khi chạm mục tiêu hoặc bấm `USE`).
- **Chặt cây / Đào đá:** Nhấn **giữ tay** lên cây hoặc đá để chặt/đào liên tục kiểu Mobile (thả tay là dừng ngay).
- **Xếp & Nhặt nội thất:** Cầm món đồ nội thất rồi kéo trực tiếp khắp phòng (hiện lưới xanh/đỏ + nút `PUT`/`X`). Để nhặt đồ đã đặt (gồm cả thảm & tranh tường), bấm **`USE` bằng tay không** hoặc **nhấn giữ** trong chế độ Chạm đi.
- **Thanh Edit Layout che mất nút?** Kéo trực tiếp thanh **Edit Layout** đi chỗ khác, hoặc nhấn **`Xuống` / `Lên`** để lật thanh xuống đáy màn hình.

---

### Game bị văng (crash) do thiếu RAM trên iPhone 4GB / 6GB
Các bộ mod mở rộng nặng (SVE + Ridgeside + East Scarp) dễ chạm trần bộ nhớ Jetsam của iOS:
1. Mở **Mod Garden → Điều khiển & Hiệu năng → tab Hiệu năng (Engine)**:
   - Bật **Giảm hạt thời tiết thừa** và **Cảnh báo lưu khi RAM 85% / 90%**.
   - Đặt **Giới hạn FPS** về **45 FPS** hoặc **30 FPS**.
   - Có thể bật **Thanh đo RAM & FPS nổi** để theo dõi mức RAM thực tế khi test mod.
2. Khi thấy cảnh báo **RAM 85% / 90%**, hãy bấm **SAVE** trong game để bảo vệ tiến trình.
3. Mở **Mod Garden → Thư viện → Chẩn đoán** để gỡ mod trùng lặp, mod lỗi hoặc mod bản Android `-nrt`.

---

### Báo lỗi ở đâu?
Mở **[GitHub Issue](https://github.com/hanprm9-dot/Garden-Launcher-iOS/issues/new/choose)** hoặc hỏi tại **[Discord cộng đồng](https://discord.gg/tuTKv9xQ2Z)** — nhớ đính kèm tệp **`SMAPI-latest.txt`** (sao chép trực tiếp tại **Mod Garden → Console Log**).
