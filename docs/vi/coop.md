# Hướng Dẫn Chơi Co-op LAN & VPN (2 Chiều PC ↔ iOS)

[English](../coop.md) · **Tiếng Việt** · [← Trang chủ](../../README.vi.md) · [Trung tâm cài đặt](../../INSTALL.vi.md)

Garden Launcher tích hợp sẵn nhân **Lidgren.Network** đã vá kèm bộ nén LZ4 gốc Apple `libcompression` (`liblwjgl_lz4`) và **Radar tự quét phòng LAN (`UDP 24642`)** giúp chơi chung **2 chiều mượt mà giữa iPhone/iPad và PC (Windows / macOS / Linux)**.

---

## Chuẩn Bị

1. **Cấp quyền Mạng cục bộ (Local Network):** Khi iOS hỏi cho phép tìm và kết nối thiết bị trong mạng nội bộ, chọn **Cho phép** *(hoặc vào **Cài đặt iOS → Garden Launcher → Mạng cục bộ** để bật)*.
2. **Cùng phiên bản game & Mod lối chơi (Mã `#COOP`):**
   - Cả Máy chủ (Host) lẫn Người chơi cùng (Farmhand) đều phải dùng **Stardew Valley `1.6.15`**.
   - Mở **Mod Garden → Co-op LAN** và đối chiếu mã vân tay mod **`#COOP-XXXXXX`** (nhấn **Sao chép danh sách** để gửi bạn bè kiểm tra).
   - Các gói thuần hình ảnh (đổi màu, chân dung) không bắt buộc giống nhau, nhưng mod mở rộng nội dung/lối chơi (vd: SVE, FTM, SpaceCore) phải đồng bộ giống nhau.

---

## Cách 1 — Chung Wi-Fi / Điểm Phát Sóng (Radar LAN Tự Động)

1. **Máy chủ (PC hoặc iOS):** Vào **Co-op → Host** trong Stardew Valley và tải nông trại *(đảm bảo đã xây đủ Nhà phụ / Cabin cho người chơi cùng)*.
2. **Người tham gia (iOS):** Mở **Mod Garden → Co-op LAN** — Garden Launcher tự động phát hiện phòng LAN đang mở qua cổng UDP `24642` (không cần cài thêm mod trên PC!) để bạn nhấn **Vào phòng (Join)** 1 chạm, **hoặc** chép địa chỉ IP Wi-Fi (`en0`) của Host rồi nhập vào **Co-op → Join LAN Game**.
3. Các địa chỉ IP đã chơi gần đây tự động lưu thành nút chọn nhanh 1 chạm cho lần vào sau.

---

## Cách 2 — Chơi Online Từ Xa Qua Internet (Tailscale / ZeroTier)

Muốn chơi chung khi ở khác nhà hoặc dùng 4G/5G?

1. Cài **[Tailscale](https://tailscale.com/)** hoặc **[ZeroTier One](https://www.zerotier.com/)** trên máy của mọi người chơi (iOS, Windows, macOS, Linux).
2. Tham gia chung một mạng ảo (Tailnet / Network ID).
3. **Máy chủ (Host):** Mở **Mod Garden → Co-op LAN** và nhấn **Sao chép** bên cạnh mục **`VPN / Tailscale / ZeroTier`** (`100.x.x.x` hoặc IP ZeroTier).
4. **Người tham gia (Farmhand):** Vào **Co-op → Join LAN Game** và dán địa chỉ IP VPN đó để kết nối.
