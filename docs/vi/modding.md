# Hướng Dẫn Cài & Quản Lý Mod

[English](../modding.md) · **Tiếng Việt** · [← Trang chủ](../../README.vi.md) · [Trung tâm cài đặt](../../INSTALL.vi.md)

Garden Launcher tích hợp sẵn **SMAPI 4.5.2** (LGPL-3.0) cùng trình quản lý **Mod Garden** để bạn cài đặt, chẩn đoán lỗi và tùy chỉnh mod PC 1.6 trực tiếp ngay trên iPhone/iPad.

---

## Mở Mod Garden

- **Trong game:** **Chạm 3 ngón tay × 2 lần** bất kỳ đâu trên màn hình sau khi game tải xong.
- **Áp dụng thay đổi Mod:** Sau khi cài thêm hoặc bật/tắt mod, vuốt đóng hẳn ứng dụng trong đa nhiệm iOS rồi mở lại để SMAPI nạp sạch cấu hình mới.

---

## Cài Mod (Không Cần Tự Giải Nén)

1. Tải mod bản **Stardew Valley PC 1.6** từ [Nexus Mods](https://www.nexusmods.com/stardewvalley) hoặc [ModDrop](https://www.moddrop.com/stardew-valley).
2. Mở **Mod Garden → Cài đặt (Install)**.
3. Nhấn **Chọn tệp Mod** (hỗ trợ `.zip`, `.rar`, `.7z`, `.tar.gz`, `.xnb`) hoặc **Chọn thư mục Mod** — hỗ trợ chọn nhiều tệp cùng lúc.
4. Xem danh sách xem trước (tự động quét thiếu mod phụ thuộc & xung đột) rồi nhấn **Cài tất cả** (có nút **Hoàn tác / Undo** nếu cần).

> [!CAUTION]
> **Tránh 3 lỗi tải nhầm phổ biến nhất:**
> 1. **KHÔNG cài bản Mod SMAPI Android (`-nrt` / `-android`)** (vd: `SpaceCore-nrt`). Garden Launcher chạy nhân **Stardew Valley PC 1.6.15** — hãy luôn tải **bản PC 1.6 chính thức** trên Nexus Mods!
> 2. **KHÔNG tải file `Source code (zip)` trên GitHub** cho mod C# (vd: `SDV-Radiance`). File mã nguồn chỉ chứa `.csproj`/`.cs`, không có tệp `.dll` biên dịch nên sẽ báo `Thiếu tệp DLL`. Luôn tải bản đã biên dịch ở mục **Main Files** trên **Nexus Mods** (hoặc file đã build trong mục Releases).
> 3. **KHÔNG cài mod cũ Stardew 1.5 / Harmony 1.2** — chỉ tương thích mod SMAPI 4.x / Stardew 1.6.

---

## So Sánh Tương Thích: 0% JIT vs ⚡ ARM64 JIT (`v3.0.0`)

| Nhóm Mod | Bản chuẩn (`0% JIT`) | Bản ⚡ ARM64 JIT |
| :--- | :---: | :---: |
| Gói Content Patcher (`[CP]`), Retexture, Chân dung (Portrait), Việt hóa (`i18n`) | Hỗ trợ đầy đủ | Hỗ trợ đầy đủ |
| Bản mở rộng lớn (*Stardew Valley Expanded*, *Ridgeside Village*, *East Scarp*) | Hỗ trợ đầy đủ | Hỗ trợ đầy đủ *(tải nhanh hơn)* |
| Mod lõi (*Farm Type Manager*, *SpaceCore*, *Generic Mod Config Menu*) | Hỗ trợ đầy đủ | Hỗ trợ đầy đủ |
| Mod C# Harmony Detour (*Portraiture*, *HD Portraits*, *UI Info Suite 2*, *CJB*, *Automate*...) | **Hỗ trợ đầy đủ** *(Mono 8.0.33 Interpreter Detour — 0% JIT!)* | **Hỗ trợ đầy đủ** *(vá mã máy ARM64 5 tầng)* |
| Mod Shader (`.mgfxo` GLSL ES, vd: *SDV-Radiance*) | Hỗ trợ đầy đủ *(chỉnh preset Low Spec / Performance trên mobile)* | Hỗ trợ đầy đủ *(FPS ổn định nhất)* |

> [!TIP]
> **Chế độ An toàn Harmony (`v3.0.0`):** Nếu cần kiểm tra xung đột mod, bạn có thể tắt công tắc **Harmony Mod Engine** tại **Mod Garden → Điều khiển & Hiệu năng → Hiệu năng** rồi mở lại ứng dụng.

---

## Công Cụ Trong Mod Garden (Tab Thư Viện & Console)

- **Tab Thư viện (Library):** Bật/tắt mod, chỉnh sửa `config.json` trực quan bằng thanh trượt & công tắc, chuyển **Hồ sơ Mod** (*Bật tất cả*, *Chế độ an toàn*, hoặc hồ sơ tự tạo), và chạy **Sửa lỗi hoa-thường APFS** cho mod sai tên chữ hoa/thường.
- **Chẩn đoán tự động (Diagnostics):** Quét mod đã cài và `SMAPI-latest.txt` để phát hiện thiếu mod phụ thuộc, trùng `UniqueID`, xung đột `Action: Load` của Content Patcher, gói chân dung đè nhau, bản Android `-nrt`, DLL Harmony 1.2 cũ, và mod tải nhầm mã nguồn GitHub thiếu `.dll`.
- **Tab Console Log:** Xem trực tiếp `SMAPI-latest.txt`, `engine-latest.log` và `launcher-boot.log` ngay trên máy, có bộ lọc lỗi và nút sao chép/chia sẻ 1 chạm.
