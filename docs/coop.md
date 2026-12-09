# Multiplayer & Co-op Guide (2-Way PC ↔ iOS)

**English** · [Tiếng Việt](vi/coop.md) · [← Back to README](../README.md) · [Installation Hub](../INSTALL.md)

Garden Launcher ships a patched **Lidgren.Network** stack with native Apple `libcompression` LZ4 (`liblwjgl_lz4`) and an automatic **LAN UDP Radar (`24642`)** for seamless **2-way Co-op** between **iPhone/iPad and PC (Windows / macOS / Linux)**.

---

## Prerequisites

1. **Allow Local Network Access:** When iOS asks to find and connect to devices on your local network, tap **Allow** *(or enable **iOS Settings → Garden Launcher → Local Network**)*.
2. **Same Game Version & Gameplay Mods (`#COOP` Code):**
   - Both Host and Farmhands must run **Stardew Valley `1.6.15`**.
   - Open **Mod Garden → Co-op LAN** and compare your **`#COOP-XXXXXX`** modlist fingerprint (tap **Copy List** to share with friends).
   - Purely visual client-side packs (recolors, portraits) don't need to match, but content/gameplay expansions (e.g., SVE, FTM, SpaceCore) must match.

---

## Option 1 — Same Wi-Fi / Hotspot (Auto LAN Radar)

1. **Host (PC or iOS):** Open **Co-op → Host** in Stardew Valley and load your farm *(make sure Cabins are built for farmhands)*.
2. **Farmhand (iOS):** Open **Mod Garden → Co-op LAN** — Garden Launcher automatically detects active LAN rooms on UDP port `24642` (no PC mod required!) so you can tap **Join** directly, **or** copy the Host's Wi-Fi IP (`en0`) and enter it under **Co-op → Join LAN Game**.
3. Recent Host IPs are saved as 1-tap quick chips for faster rejoining.

---

## Option 2 — Play Online Over the Internet (Tailscale / ZeroTier)

Want to play across different houses or cellular data?

1. Install **[Tailscale](https://tailscale.com/)** or **[ZeroTier One](https://www.zerotier.com/)** on every player's device (iOS, Windows, macOS, Linux).
2. Join the same virtual network / Tailnet.
3. **Host:** Open **Mod Garden → Co-op LAN** and tap **Copy** next to your **`VPN / Tailscale / ZeroTier`** IP (`100.x.x.x` or ZeroTier IP).
4. **Farmhands:** Open **Co-op → Join LAN Game** and enter that VPN IP.
