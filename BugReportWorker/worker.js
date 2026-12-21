// Garden Launcher iOS — Bug Report Bridge v2.3 (Cloudflare Worker -> Discord Forum / Text Webhook)
// Creates a Forum thread (thread_name + optional applied_tags, auto-falling back to Text channels)
// with rich Discord Embed + direct screenshot attachments (media0..media2) + BugReport-#GL-XXXXXX.zip:
//   - 00-BAO-LOI-TONG-HOP.md   (full human-readable report: description, device, iOS, RAM, mods, diagnostics)
//   - 01-report-metadata.json  (machine-readable JSON of all report fields & file inventory)
//   - logs/*                   (all sanitized log files extracted losslessly from ErrorLogs.zip)
//
// Required Secrets in Worker Settings -> Variables & Secrets:
//   DISCORD_WEBHOOK_URL   = <your-discord-webhook-url>
//   REPORT_CLIENT_KEY     = your-secret-client-key (must match SDV_BUG_REPORT_CLIENT_KEY at build time; fails closed if unset!)
// Optional Variables:
//   DISCORD_FORUM_TAG_IDS = comma-separated Discord Forum Tag IDs (only needed if "Require tags" is ON in Discord)
//   DISCORD_FORUM_MODE    = "0" to force classic Text channel mode on first attempt (auto-retries either way)

const MAX_ZIP_BYTES = 7.5 * 1024 * 1024;   // 7.5 MB cap for incoming ErrorLogs.zip
const MAX_MEDIA_BYTES = 7.5 * 1024 * 1024; // 7.5 MB per image
const MAX_TOTAL_BYTES = 9.0 * 1024 * 1024; // 9.0 MB combined (safe margin under Discord 10 MB limit)
const MAX_ZIP_ENTRIES = 128;               // Cap entries parsed from uploaded ErrorLogs.zip
const MAX_RATE_MAP_SIZE = 4096;            // Bounded in-memory rate limit table
const MIN_COOLDOWN_MS = 45 * 1000;         // 45s minimum between reports from same IP
const WINDOW_MS = 15 * 60 * 1000;          // 15-minute rolling window
const MAX_PER_WINDOW = 5;                  // Max 5 reports per 15 min per IP

const rateMap = new Map();
const textEncoder = new TextEncoder();
const textDecoder = new TextDecoder("utf-8", { fatal: false });

// Precomputed IEEE 802.3 CRC-32 table
const CRC32_TABLE = (() => {
  const t = new Uint32Array(256);
  for (let i = 0; i < 256; i++) {
    let c = i;
    for (let j = 0; j < 8; j++) {
      c = (c & 1) ? (0xedb88320 ^ (c >>> 1)) : (c >>> 1);
    }
    t[i] = c >>> 0;
  }
  return t;
})();

function crc32(bytes) {
  let c = 0xffffffff;
  for (let i = 0; i < bytes.length; i++) {
    c = CRC32_TABLE[(c ^ bytes[i]) & 0xff] ^ (c >>> 8);
  }
  return (c ^ 0xffffffff) >>> 0;
}

function dosDateTime(date) {
  // Store timestamps in Vietnam time (UTC+7) for intuitive viewing on Windows/iOS
  const vn = new Date(date.getTime() + 7 * 3600 * 1000);
  const year = Math.max(1980, Math.min(2107, vn.getUTCFullYear()));
  const month = vn.getUTCMonth() + 1;
  const day = vn.getUTCDate();
  const hours = vn.getUTCHours();
  const minutes = vn.getUTCMinutes();
  const seconds = Math.floor(vn.getUTCSeconds() / 2);
  return {
    dosTime: ((hours & 0x1f) << 11) | ((minutes & 0x3f) << 5) | (seconds & 0x1f),
    dosDate: (((year - 1980) & 0x7f) << 9) | ((month & 0x0f) << 5) | (day & 0x1f),
  };
}

function formatVnTimestamp(date) {
  const vn = new Date(date.getTime() + 7 * 3600 * 1000);
  const p = (n) => String(n).padStart(2, "0");
  return `${vn.getUTCFullYear()}-${p(vn.getUTCMonth() + 1)}-${p(vn.getUTCDate())} ${p(vn.getUTCHours())}:${p(vn.getUTCMinutes())}:${p(vn.getUTCSeconds())} (UTC+7)`;
}

function sanitizeZipRelPath(raw) {
  const norm = String(raw || "")
    .replace(/\\/g, "/")
    .split("/")
    .map((seg) => seg.replace(/[:*?"<>|\x00-\x1f]/g, "_").replace(/^[.\s]+|[.\s]+$/g, "").slice(0, 96))
    .filter((seg) => seg && seg !== "." && seg !== "..")
    .slice(0, 8)
    .join("/");
  return norm || "file.log";
}

function escapeCodeFence(s) {
  return String(s || "").replace(/```/g, "``\u200b`");
}

// Losslessly parse entries from an existing ZIP (preserves original compression method, CRC32 & raw bytes)
function parseZipEntries(arrayBuf) {
  const bytes = new Uint8Array(arrayBuf);
  const view = new DataView(bytes.buffer, bytes.byteOffset, bytes.byteLength);
  if (bytes.length < 22) throw new Error("ZIP too small");

  // Locate End of Central Directory (EOCD: 0x06054b50)
  const minPos = Math.max(0, bytes.length - 65557);
  let eocdPos = -1;
  for (let i = bytes.length - 22; i >= minPos; i--) {
    if (
      bytes[i] === 0x50 &&
      bytes[i + 1] === 0x4b &&
      bytes[i + 2] === 0x05 &&
      bytes[i + 3] === 0x06
    ) {
      const commentLen = view.getUint16(i + 20, true);
      if (i + 22 + commentLen === bytes.length) {
        eocdPos = i;
        break;
      }
    }
  }
  if (eocdPos < 0) throw new Error("EOCD not found");

  const entryCount = view.getUint16(eocdPos + 10, true);
  const cdSize = view.getUint32(eocdPos + 12, true);
  const cdOffset = view.getUint32(eocdPos + 16, true);
  if (entryCount === 0xffff || cdSize === 0xffffffff || cdOffset === 0xffffffff) {
    throw new Error("ZIP64 not supported");
  }
  if (entryCount > MAX_ZIP_ENTRIES) {
    throw new Error("Too many ZIP entries");
  }
  if (cdOffset + cdSize > bytes.length) throw new Error("Central Directory out of range");

  const entries = [];
  const usedNames = new Set();
  let totalCompBytes = 0;
  let pos = cdOffset;
  for (let idx = 0; idx < entryCount; idx++) {
    if (pos + 46 > bytes.length || view.getUint32(pos, true) !== 0x02014b50) {
      throw new Error("Invalid Central Directory signature");
    }
    const flags = view.getUint16(pos + 8, true);
    const method = view.getUint16(pos + 10, true);
    const dosTime = view.getUint16(pos + 12, true);
    const dosDate = view.getUint16(pos + 14, true);
    const entryCrc = view.getUint32(pos + 16, true);
    const compSize = view.getUint32(pos + 20, true);
    const uncompSize = view.getUint32(pos + 24, true);
    const nameLen = view.getUint16(pos + 28, true);
    const extraLen = view.getUint16(pos + 30, true);
    const commentLen = view.getUint16(pos + 32, true);
    const lfhOffset = view.getUint32(pos + 42, true);
    if (compSize === 0xffffffff || uncompSize === 0xffffffff || lfhOffset === 0xffffffff) {
      throw new Error("ZIP64 entry not supported");
    }

    const nameRaw = textDecoder.decode(bytes.subarray(pos + 46, pos + 46 + nameLen));
    pos += 46 + nameLen + extraLen + commentLen;

    if (nameRaw.endsWith("/")) continue; // skip directory placeholders
    if (lfhOffset + 30 > bytes.length || view.getUint32(lfhOffset, true) !== 0x04034b50) {
      throw new Error("Invalid Local File Header signature");
    }
    const lfhNameLen = view.getUint16(lfhOffset + 26, true);
    const lfhExtraLen = view.getUint16(lfhOffset + 28, true);
    const dataStart = lfhOffset + 30 + lfhNameLen + lfhExtraLen;
    if (dataStart + compSize > bytes.length) {
      throw new Error("Compressed data out of range");
    }
    totalCompBytes += compSize;
    if (totalCompBytes > MAX_ZIP_BYTES) {
      throw new Error("Cumulative compressed data exceeds limit");
    }

    let cleanName = sanitizeZipRelPath(nameRaw);
    if (usedNames.has(cleanName.toLowerCase())) {
      const dot = cleanName.lastIndexOf(".");
      const stem = dot > cleanName.lastIndexOf("/") ? cleanName.slice(0, dot) : cleanName;
      const ext = dot > cleanName.lastIndexOf("/") ? cleanName.slice(dot) : "";
      let suffix = 2;
      while (usedNames.has(`${stem}_${suffix}${ext}`.toLowerCase())) suffix++;
      cleanName = `${stem}_${suffix}${ext}`;
    }
    usedNames.add(cleanName.toLowerCase());

    entries.push({
      name: cleanName,
      method,
      flags: (flags & ~0x0008) | 0x0800, // clear data-descriptor bit, set UTF-8 flag
      dosTime,
      dosDate,
      crc32: entryCrc,
      compSize,
      uncompSize,
      rawData: bytes.subarray(dataStart, dataStart + compSize),
    });
  }
  return entries;
}

// Build a clean standard PKZIP archive from prepared entries (STORE + preserved DEFLATE entries)
function buildZipArchive(entries) {
  const prepared = entries.map((e) => {
    const nameBytes = textEncoder.encode(e.name);
    return { ...e, nameBytes };
  });

  let localTotal = 0;
  let cdTotal = 0;
  for (const e of prepared) {
    localTotal += 30 + e.nameBytes.length + e.rawData.length;
    cdTotal += 46 + e.nameBytes.length;
  }

  const out = new Uint8Array(localTotal + cdTotal + 22);
  const view = new DataView(out.buffer);
  const offsets = new Uint32Array(prepared.length);

  // 1. Write Local File Headers + File Data
  let offset = 0;
  for (let i = 0; i < prepared.length; i++) {
    const e = prepared[i];
    offsets[i] = offset;
    view.setUint32(offset, 0x04034b50, true); // Local file header signature
    view.setUint16(offset + 4, 20, true);     // Version needed (2.0)
    view.setUint16(offset + 6, e.flags, true);
    view.setUint16(offset + 8, e.method, true);
    view.setUint16(offset + 10, e.dosTime, true);
    view.setUint16(offset + 12, e.dosDate, true);
    view.setUint32(offset + 14, e.crc32 >>> 0, true);
    view.setUint32(offset + 18, e.compSize >>> 0, true);
    view.setUint32(offset + 22, e.uncompSize >>> 0, true);
    view.setUint16(offset + 26, e.nameBytes.length, true);
    view.setUint16(offset + 28, 0, true);     // Extra field length
    out.set(e.nameBytes, offset + 30);
    offset += 30 + e.nameBytes.length;
    out.set(e.rawData, offset);
    offset += e.rawData.length;
  }

  // 2. Write Central Directory Headers
  const cdOffset = offset;
  for (let i = 0; i < prepared.length; i++) {
    const e = prepared[i];
    view.setUint32(offset, 0x02014b50, true); // Central directory signature
    view.setUint16(offset + 4, 20, true);     // Version made by
    view.setUint16(offset + 6, 20, true);     // Version needed
    view.setUint16(offset + 8, e.flags, true);
    view.setUint16(offset + 10, e.method, true);
    view.setUint16(offset + 12, e.dosTime, true);
    view.setUint16(offset + 14, e.dosDate, true);
    view.setUint32(offset + 16, e.crc32 >>> 0, true);
    view.setUint32(offset + 20, e.compSize >>> 0, true);
    view.setUint32(offset + 24, e.uncompSize >>> 0, true);
    view.setUint16(offset + 28, e.nameBytes.length, true);
    view.setUint16(offset + 30, 0, true);     // Extra length
    view.setUint16(offset + 32, 0, true);     // Comment length
    view.setUint16(offset + 34, 0, true);     // Disk number start
    view.setUint16(offset + 36, 0, true);     // Internal file attributes
    view.setUint32(offset + 38, 0, true);     // External file attributes
    view.setUint32(offset + 42, offsets[i], true);
    out.set(e.nameBytes, offset + 46);
    offset += 46 + e.nameBytes.length;
  }

  // 3. Write End of Central Directory (EOCD)
  view.setUint32(offset, 0x06054b50, true);
  view.setUint16(offset + 4, 0, true);
  view.setUint16(offset + 6, 0, true);
  view.setUint16(offset + 8, prepared.length, true);
  view.setUint16(offset + 10, prepared.length, true);
  view.setUint32(offset + 12, cdTotal, true);
  view.setUint32(offset + 16, cdOffset, true);
  view.setUint16(offset + 20, 0, true);

  return out;
}

function makeStoredEntry(name, rawData, dt) {
  const bytes = rawData instanceof Uint8Array ? rawData : new Uint8Array(rawData);
  return {
    name,
    method: 0,      // STORE
    flags: 0x0800,  // UTF-8 filename
    dosTime: dt.dosTime,
    dosDate: dt.dosDate,
    crc32: crc32(bytes),
    compSize: bytes.length,
    uncompSize: bytes.length,
    rawData: bytes,
  };
}

function checkRateLimit(key) {
  const now = Date.now();
  let rec = rateMap.get(key);
  if (!rec || now - rec.winStart > WINDOW_MS) {
    rec = { winStart: now, count: 0, lastAt: 0 };
  }
  if (rec.lastAt && now - rec.lastAt < MIN_COOLDOWN_MS) {
    const waitSec = Math.ceil((MIN_COOLDOWN_MS - (now - rec.lastAt)) / 1000);
    return { ok: false, retryAfter: waitSec, reason: `Vui lòng đợi ${waitSec} giây trước khi gửi báo lỗi tiếp theo.` };
  }
  if (rec.count >= MAX_PER_WINDOW) {
    const remainSec = Math.max(1, Math.ceil((WINDOW_MS - (now - rec.winStart)) / 1000));
    return { ok: false, retryAfter: remainSec, reason: "Bạn đã gửi quá nhiều báo lỗi trong 15 phút qua. Vui lòng thử lại sau." };
  }
  rec.count += 1;
  rec.lastAt = now;
  rateMap.delete(key);
  rateMap.set(key, rec);
  if (rateMap.size > MAX_RATE_MAP_SIZE) {
    for (const [k, v] of rateMap) {
      if (now - v.winStart > WINDOW_MS) rateMap.delete(k);
    }
    while (rateMap.size > MAX_RATE_MAP_SIZE) {
      const oldestKey = rateMap.keys().next().value;
      if (oldestKey === undefined) break;
      rateMap.delete(oldestKey);
    }
  }
  return { ok: true };
}

function clampStr(val, maxLen, fallback = "") {
  const s = (typeof val === "string" ? val : "").trim();
  if (!s) return fallback;
  return s.length > maxLen ? s.slice(0, maxLen - 1) + "…" : s;
}

function categoryColor(cat) {
  const low = (cat || "").toLowerCase();
  if (low.includes("crash") || low.includes("văng")) return 0xe53935;
  if (low.includes("mod") || low.includes("xung")) return 0xfb8c00;
  if (low.includes("điều khiển") || low.includes("cảm ứng") || low.includes("tay cầm")) return 0x1e88e5;
  if (low.includes("đồ họa") || low.includes("shader")) return 0x8e24aa;
  if (low.includes("âm thanh")) return 0x00897b;
  return 0xfbc02d;
}

function makeReportId() {
  const chars = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
  const bytes = new Uint8Array(6);
  crypto.getRandomValues(bytes);
  let out = "GL-";
  for (let i = 0; i < bytes.length; i++) out += chars[bytes[i] % chars.length];
  return out;
}

function detectAllowedMedia(buf) {
  const b = new Uint8Array(buf, 0, Math.min(16, buf.byteLength));
  if (b.length < 8) return null;
  if (b[0] === 0xff && b[1] === 0xd8 && b[2] === 0xff) {
    return { ext: "jpg", mime: "image/jpeg" };
  }
  if (b[0] === 0x89 && b[1] === 0x50 && b[2] === 0x4e && b[3] === 0x47) {
    return { ext: "png", mime: "image/png" };
  }
  if (b[0] === 0x47 && b[1] === 0x49 && b[2] === 0x46 && b[3] === 0x38) {
    return { ext: "gif", mime: "image/gif" };
  }
  if (
    b.length >= 12 &&
    b[0] === 0x52 && b[1] === 0x49 && b[2] === 0x46 && b[3] === 0x46 &&
    b[8] === 0x57 && b[9] === 0x45 && b[10] === 0x42 && b[11] === 0x50
  ) {
    return { ext: "webp", mime: "image/webp" };
  }
  if (b.length >= 12 && b[4] === 0x66 && b[5] === 0x74 && b[6] === 0x79 && b[7] === 0x70) {
    const brand = String.fromCharCode(b[8], b[9], b[10], b[11]);
    const allowedHeicBrands = ["heic", "heix", "mif1", "msf1"];
    if (allowedHeicBrands.includes(brand)) {
      return { ext: "heic", mime: "image/heic" };
    }
    return null;
  }
  return null;
}

function parseForumTagIds(raw) {
  if (typeof raw !== "string" || !raw.trim()) return [];
  const seen = new Set();
  const out = [];
  for (const part of raw.split(",")) {
    const id = part.trim();
    if (/^\d{15,22}$/.test(id) && !seen.has(id)) {
      seen.add(id);
      out.push(id);
      if (out.length >= 5) break;
    }
  }
  return out;
}

function buildForumThreadName(reportId, category, appVersion, device, iosVersion, description) {
  const cleanCat = String(category || "Khác").replace(/\s+/g, " ").trim();
  const oneLineDesc = String(description || "").replace(/\s+/g, " ").trim();
  const prefix = `[#${reportId}] ${cleanCat} — `;
  const fallbackMeta = `v${appVersion} · ${device} · iOS ${iosVersion}`;
  const tail = oneLineDesc.length >= 8 ? oneLineDesc : fallbackMeta;
  const maxTail = Math.max(12, 100 - prefix.length);
  const clippedTail = tail.length > maxTail ? `${tail.slice(0, maxTail - 1)}…` : tail;
  const full = `${prefix}${clippedTail}`;
  return full.length > 100 ? `${full.slice(0, 99)}…` : full;
}

function jsonResp(obj, status = 200, extraHeaders = null) {
  return new Response(JSON.stringify(obj), {
    status,
    headers: {
      "Content-Type": "application/json; charset=utf-8",
      "Cache-Control": "no-store",
      ...(extraHeaders || {}),
    },
  });
}

function buildSummaryMarkdown(meta, logFileNames, mediaFileNames) {
  const lines = [
    `# 🐞 BÁO LỖI TỔNG HỢP GARDEN LAUNCHER — #${meta.reportId}`,
    ``,
    `- **Thời gian gửi:** ${meta.timestampVn} (\`${meta.timestampIso}\`)`,
    `- **Loại lỗi:** ${meta.category}`,
    `- **Phiên bản App:** Garden Launcher v${meta.appVersion}`,
    `- **Thiết bị:** ${meta.device} · iOS ${meta.iosVersion}`,
    `- **RAM:** ${meta.ramInfo}`,
    `- **Chế độ điều khiển:** ${meta.controlMode}`,
    `- **Liên hệ người gửi:** ${meta.contact}`,
    `- **Mã thiết bị ẩn danh:** \`${meta.deviceHash}\``,
    ``,
    `## 📝 Mô tả lỗi từ người dùng`,
    ``,
    meta.description,
    ``,
    `## 🧩 Danh sách Mod đang bật (${meta.modCount})`,
    ``,
    "```text",
    escapeCodeFence(meta.modsSummary),
    "```",
  ];

  if (meta.issueSummary) {
    lines.push(
      ``,
      `## ⚠️ Cảnh báo Mod Garden phát hiện`,
      ``,
      "```text",
      escapeCodeFence(meta.issueSummary),
      "```"
    );
  }

  lines.push(
    ``,
    `## 📦 Thành phần đính kèm`,
    ``,
    `### 1. Nhật ký hệ thống & SMAPI trong ZIP (${logFileNames.length} tệp)`,
    ...(logFileNames.length
      ? logFileNames.map((n) => `- \`${n}\``)
      : [`- *(Không có tệp log đính kèm)*`]),
    ``,
    `### 2. Ảnh chụp màn hình đính kèm trực tiếp trên bài viết (${mediaFileNames.length} ảnh)`,
    ...(mediaFileNames.length
      ? mediaFileNames.map((n) => `- \`${n}\``)
      : [`- *(Không có ảnh đính kèm)*`]),
    ``
  );

  return lines.join("\n");
}

export default {
  async fetch(request, env) {
    const url = new URL(request.url);

    if (request.method === "GET") {
      return jsonResp({
        ok: true,
        service: "Garden Launcher Bug Report Bridge",
        version: "2.3",
        consolidatedBundle: true,
        forumSupport: true,
        imagesOnly: true,
        maxPhotos: 3,
        mediaSupport: true,
        configured: Boolean(env.DISCORD_WEBHOOK_URL && env.REPORT_CLIENT_KEY),
        endpoint: `${url.origin}/report`,
      });
    }

    if (request.method !== "POST") {
      return jsonResp({ ok: false, error: "Method not allowed" }, 405);
    }

    if (!env.DISCORD_WEBHOOK_URL || !env.REPORT_CLIENT_KEY) {
      return jsonResp({ ok: false, error: "Máy chủ chưa cấu hình đầy đủ khóa bảo mật báo lỗi." }, 503);
    }

    const appHdr = request.headers.get("X-Garden-App") || "";
    const keyHdr = request.headers.get("X-Garden-Key") || "";
    if (appHdr !== "GardenLauncher-iOS" || keyHdr !== env.REPORT_CLIENT_KEY) {
      return jsonResp({ ok: false, error: "Yêu cầu không hợp lệ." }, 403);
    }

    const clHdr = Number(request.headers.get("Content-Length") || "0");
    if (Number.isFinite(clHdr) && clHdr > MAX_TOTAL_BYTES + 512 * 1024) {
      return jsonResp({ ok: false, error: "Tổng dung lượng yêu cầu vượt quá giới hạn cho phép (9.5 MB)." }, 413);
    }

    const ip = request.headers.get("CF-Connecting-IP") || "unknown";
    let form;
    try {
      form = await request.formData();
    } catch {
      return jsonResp({ ok: false, error: "Dữ liệu gửi lên không đúng định dạng multipart/form-data." }, 400);
    }

    const deviceHash = clampStr(form.get("deviceHash"), 64, "anon");

    const category = clampStr(form.get("category"), 80, "Khác");
    const fullDescription = clampStr(form.get("description"), 8000, "");
    const embedDescription = clampStr(fullDescription, 2000, "");
    const contact = clampStr(form.get("contact"), 140, "Không cung cấp");
    const appVersion = clampStr(form.get("appVersion"), 40, "3.0.15");
    const iosVersion = clampStr(form.get("iosVersion"), 40, "?");
    const device = clampStr(form.get("device"), 64, "iPhone");
    const ramInfo = clampStr(form.get("ramInfo"), 120, "?");
    const controlMode = clampStr(form.get("controlMode"), 60, "?");
    const modCount = clampStr(form.get("modCount"), 32, "0");
    const fullModsSummary = clampStr(form.get("modsSummary"), 4000, "Không có");
    const embedModsSummary = clampStr(escapeCodeFence(fullModsSummary), 1000, "Không có");
    const fullIssueSummary = clampStr(form.get("issueSummary"), 4000, "");
    const embedIssueSummary = clampStr(escapeCodeFence(fullIssueSummary), 1000, "");

    if (fullDescription.length < 8) {
      return jsonResp({ ok: false, error: "Vui lòng nhập mô tả lỗi ít nhất 8 ký tự." }, 400);
    }

    let totalBytes = 0;

    // 1. Validate optional ErrorLogs.zip attachment
    let zipFile = null;
    const rawFile = form.get("file");
    if (rawFile && typeof rawFile === "object" && typeof rawFile.arrayBuffer === "function" && rawFile.size > 0) {
      if (rawFile.size > MAX_ZIP_BYTES) {
        return jsonResp({ ok: false, error: "Tệp ErrorLogs.zip vượt quá giới hạn 7.5 MB." }, 413);
      }
      const buf = await rawFile.arrayBuffer();
      const head = new Uint8Array(buf, 0, Math.min(4, buf.byteLength));
      const isZipLocal = head.length >= 4 && head[0] === 0x50 && head[1] === 0x4b && head[2] === 0x03 && head[3] === 0x04;
      const isZipEmpty = head.length >= 4 && head[0] === 0x50 && head[1] === 0x4b && head[2] === 0x05 && head[3] === 0x06;
      if (!isZipLocal && !isZipEmpty) {
        return jsonResp({ ok: false, error: "Tệp đính kèm không phải định dạng .ZIP hợp lệ." }, 400);
      }
      zipFile = buf;
      totalBytes += buf.byteLength;
    }

    // 2. Validate up to 3 optional photo attachments (media0, media1, media2 — images only!)
    const mediaList = [];
    for (let i = 0; i < 3; i++) {
      const m = form.get(`media${i}`);
      if (!m || typeof m !== "object" || typeof m.arrayBuffer !== "function" || m.size <= 0) continue;
      if (m.size > MAX_MEDIA_BYTES) {
        return jsonResp({ ok: false, error: "Tệp ảnh vượt quá giới hạn 7.5 MB." }, 413);
      }
      const mbuf = await m.arrayBuffer();
      const det = detectAllowedMedia(mbuf);
      if (!det) {
        return jsonResp({ ok: false, error: "Chỉ hỗ trợ đính kèm hình ảnh (JPG/PNG/WEBP/GIF/HEIC)." }, 400);
      }
      if (totalBytes + mbuf.byteLength > MAX_TOTAL_BYTES) {
        return jsonResp({ ok: false, error: "Tổng dung lượng các tệp đính kèm vượt quá 9 MB." }, 413);
      }
      totalBytes += mbuf.byteLength;
      mediaList.push({ buf: mbuf, ext: det.ext, mime: det.mime });
    }

    // Only consume IP rate-limit quota AFTER payload validation passes (IP-only prevents spoofed deviceHash bypass)
    const rl = checkRateLimit(ip);
    if (!rl.ok) {
      return jsonResp({ ok: false, error: rl.reason }, 429, { "Retry-After": String(rl.retryAfter || 60) });
    }

    const now = new Date();
    const dt = dosDateTime(now);
    const reportId = makeReportId();

    // 3. Collect summary markdown + metadata JSON + logs into BugReport ZIP (screenshots attach directly for Forum preview)
    const bundleEntries = [];
    const logFileNames = [];
    const mediaFileNames = [];

    if (zipFile) {
      try {
        const parsedLogs = parseZipEntries(zipFile);
        for (const le of parsedLogs) {
          const targetName = `logs/${le.name}`;
          logFileNames.push(targetName);
          bundleEntries.push({ ...le, name: targetName });
        }
      } catch {
        // Fallback: preserve original zip intact if its layout is non-standard
        const rawLogName = `logs/ErrorLogs-${reportId}.zip`;
        logFileNames.push(rawLogName);
        bundleEntries.push(makeStoredEntry(rawLogName, new Uint8Array(zipFile), dt));
      }
    }

    for (let i = 0; i < mediaList.length; i++) {
      const m = mediaList[i];
      const fname = `screenshot-${reportId}-${i + 1}.${m.ext}`;
      m.filename = fname;
      mediaFileNames.push(fname);
    }

    const reportMeta = {
      reportId,
      timestampIso: now.toISOString(),
      timestampVn: formatVnTimestamp(now),
      category,
      description: fullDescription,
      contact,
      appVersion,
      device,
      iosVersion,
      ramInfo,
      controlMode,
      modCount,
      modsSummary: fullModsSummary,
      issueSummary: fullIssueSummary,
      deviceHash,
      includedLogs: logFileNames,
      includedMedia: mediaFileNames,
    };

    const summaryMd = buildSummaryMarkdown(reportMeta, logFileNames, mediaFileNames);
    const metaJson = JSON.stringify(reportMeta, null, 2);

    // Place human-readable summary & JSON metadata at the top of the consolidated archive
    const finalEntries = [
      makeStoredEntry("00-BAO-LOI-TONG-HOP.md", textEncoder.encode(summaryMd), dt),
      makeStoredEntry("01-report-metadata.json", textEncoder.encode(metaJson), dt),
      ...bundleEntries,
    ];
    const consolidatedZip = buildZipArchive(finalEntries);
    const bundleFilename = `BugReport-${reportId}.zip`;

    // 4. Build rich Discord Embed + ZIP + direct screenshot attachments (Forum thread supported + Text fallback)
    const fields = [
      { name: "Loại lỗi", value: `\`${category}\``, inline: true },
      { name: "Phiên bản", value: `\`Garden Launcher v${appVersion}\``, inline: true },
      { name: "Thiết bị", value: `\`${device}\` · iOS \`${iosVersion}\``, inline: true },
      { name: "RAM", value: `\`${ramInfo}\``, inline: true },
      { name: "Điều khiển", value: `\`${controlMode}\``, inline: true },
      { name: "Liên hệ", value: contact, inline: true },
      { name: `Mod đang bật (${modCount})`, value: `\`\`\`\n${embedModsSummary}\n\`\`\``, inline: false },
    ];
    if (embedIssueSummary) {
      fields.push({ name: "Cảnh báo Mod Garden phát hiện", value: `\`\`\`\n${embedIssueSummary}\n\`\`\``, inline: false });
    }

    const bundleKb = Math.max(1, Math.round(consolidatedZip.byteLength / 1024));
    const packageSummary = [
      `📦 ${bundleFilename} (${bundleKb} KB)`,
      `Báo cáo tổng hợp + ${logFileNames.length} log`,
      ...(mediaFileNames.length ? [`${mediaFileNames.length} ảnh`] : []),
    ].join(" · ");

    const threadName = buildForumThreadName(reportId, category, appVersion, device, iosVersion, fullDescription);
    const appliedTags = parseForumTagIds(env.DISCORD_FORUM_TAG_IDS || "");
    const attachmentsMeta = [
      { id: 0, filename: bundleFilename },
      ...mediaList.map((m, idx) => ({ id: idx + 1, filename: m.filename })),
    ];

    const buildDiscordForm = (includeForumFields) => {
      const df = new FormData();
      df.append("files[0]", new Blob([consolidatedZip], { type: "application/zip" }), bundleFilename);
      for (let i = 0; i < mediaList.length; i++) {
        const m = mediaList[i];
        df.append(`files[${i + 1}]`, new Blob([m.buf], { type: m.mime }), m.filename);
      }
      const payload = {
        username: "Garden Launcher Bug Bot",
        allowed_mentions: { parse: [] },
        embeds: [
          {
            title: `🐞 Báo lỗi #${reportId} — ${category}`,
            description: embedDescription,
            color: categoryColor(category),
            fields,
            footer: { text: packageSummary },
            timestamp: now.toISOString(),
          },
        ],
        attachments: attachmentsMeta,
      };
      if (includeForumFields) {
        payload.thread_name = threadName;
        if (appliedTags.length) {
          payload.applied_tags = appliedTags;
        }
      }
      df.append("payload_json", JSON.stringify(payload));
      return df;
    };

    const webhookUrl = env.DISCORD_WEBHOOK_URL.includes("?")
      ? `${env.DISCORD_WEBHOOK_URL}&wait=true`
      : `${env.DISCORD_WEBHOOK_URL}?wait=true`;

    const wantForum = env.DISCORD_FORUM_MODE !== "0";
    let dResp = await fetch(webhookUrl, { method: "POST", body: buildDiscordForm(wantForum) });
    let errTxt = dResp.ok ? "" : await dResp.text().catch(() => "");

    if (!dResp.ok && dResp.status === 400) {
      const isForumMismatch =
        wantForum &&
        (errTxt.includes("220003") || /only.*forum|cannot.*thread_name|thread_name.*forum/i.test(errTxt));
      const needsThreadName =
        !wantForum && (errTxt.includes("220001") || /thread_name/i.test(errTxt));
      if (isForumMismatch || needsThreadName) {
        dResp = await fetch(webhookUrl, { method: "POST", body: buildDiscordForm(!wantForum) });
        errTxt = dResp.ok ? "" : await dResp.text().catch(() => "");
      }
    }

    if (!dResp.ok) {
      if (dResp.status === 400 && (errTxt.includes("40067") || /applied_tags|require.*tag/i.test(errTxt))) {
        return jsonResp(
          {
            ok: false,
            error: "Kênh Forum đang bật bắt buộc chọn Tag — hãy tắt 'Bắt buộc chọn Tag' hoặc đặt biến DISCORD_FORUM_TAG_IDS trên Cloudflare Worker.",
            detail: errTxt.slice(0, 200),
          },
          502
        );
      }
      return jsonResp(
        { ok: false, error: `Discord từ chối gửi báo lỗi (HTTP ${dResp.status}).`, detail: errTxt.slice(0, 200) },
        502
      );
    }

    return jsonResp(
      {
        ok: true,
        reportId,
        bundleFilename,
        logCount: logFileNames.length,
        mediaCount: mediaFileNames.length,
      },
      200
    );
  },
};
