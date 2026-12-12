using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input.Touch;
using StardewModdingAPI;
using StardewValley;
using StardewValley.Menus;
using StardewValley.Network;

namespace SDVMobileControls
{
    /// <summary>
    /// Upgraded Garden Launcher LAN Co-op Assistant:
    /// 1. Zero-mod-required Lidgren UDP (port 24642) auto LAN room discovery (0x88 -> 0x89) with
    ///    broadcast + saved recent IPs + paced /24 subnet sweep (works even when routers block broadcast!).
    /// 2. 1-tap Join from CoopMenu Join tab + recent LAN IP quick-chips (also works for Tailscale/ZeroTier IPs).
    /// 3. Native iOS Local Wi-Fi IP banner (en0 via getifaddrs) + 1-tap Clipboard Copy on CoopMenu (Join & Host).
    /// 4. Orphaned loadingMode (6) safety watchdog so a failed/cancelled handshake can never freeze on black screen.
    /// </summary>
    internal sealed class LanCoopHelper
    {
        public sealed class LanRoomInfo
        {
            public string Ip;
            public string Version;
            public int PingMs;
            public long LastSeenMs;
        }

        private const int StardewLanPort = 24642;
        private const int MaxRecentIps = 4;
        private const int MaxVisibleRooms = 3;
        private const long RoomExpireMs = 13000;
        private const int ScanWaveIntervalMs = 4200;

        // Exact Lidgren NetMessageType.Discovery (136 = 0x88) wire packet understood by unmodded PC/iOS Stardew Valley 1.6.15
        private static readonly byte[] LidgrenDiscoveryPacket = { 0x88, 0x00, 0x00, 0x00, 0x00 };

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int NativeGetLanIpDelegate(IntPtr outBuf, int cap);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate void NativeCopyClipboardDelegate([MarshalAs(UnmanagedType.LPUTF8Str)] string utf8);

        [DllImport("/usr/lib/libSystem.dylib", EntryPoint = "dlsym")]
        private static extern IntPtr DarwinDlsym(IntPtr handle, [MarshalAs(UnmanagedType.LPStr)] string symbol);

        private static bool _nativeResolved;
        private static NativeGetLanIpDelegate _fnGetLanIp;
        private static NativeCopyClipboardDelegate _fnCopyClipboard;
        private static readonly FieldInfo Game1MultiplayerField =
            typeof(Game1).GetField("multiplayer", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);

        private readonly IMonitor _monitor;
        private readonly string _historyFilePath;
        private readonly object _lock = new object();
        private readonly List<LanRoomInfo> _rooms = new List<LanRoomInfo>(8);
        private readonly List<string> _recentIps = new List<string>(MaxRecentIps);
        private readonly List<LanRoomInfo> _drawRoomsScratch = new List<LanRoomInfo>(8);
        private readonly List<string> _drawRecentScratch = new List<string>(MaxRecentIps);

        // Background scanner lifecycle
        private volatile bool _scanRunning;
        private int _scanGen;
        private Thread _scanThread;
        private UdpClient _activeUdp;
        private readonly AutoResetEvent _rescanSignal = new AutoResetEvent(false);
        private bool _historyLoaded;
        private int _scanWavesCompleted;

        // Cached local LAN IP
        private string _localIp = "";
        private long _localIpNextRefreshMs;

        // Interactive touch rects computed dynamically each frame
        private Rectangle _ipPillRect;
        private Rectangle _copyBtnRect;
        private Rectangle _panelRect;
        private Rectangle _scanBtnRect;
        private readonly Rectangle[] _roomRowRects = new Rectangle[MaxVisibleRooms];
        private readonly Rectangle[] _roomJoinRects = new Rectangle[MaxVisibleRooms];
        private readonly string[] _roomRowIps = new string[MaxVisibleRooms];
        private int _roomRowCount;
        private readonly Rectangle[] _recentChipRects = new Rectangle[MaxRecentIps];
        private readonly string[] _recentChipIps = new string[MaxRecentIps];
        private int _recentChipCount;

        // Visual feedback state
        private int _ownedTouchId = -1;
        private double _copiedUntilSec;
        private double _scanFlashUntilSec;
        private string _joiningIpText;
        private double _joiningUntilSec;

        // Orphaned loadingMode (6) watchdog
        private int _orphanedLoadingTicks;
        private string _lastRecordedFarmhandIp;

        public LanCoopHelper(string modDir, IMonitor monitor)
        {
            _monitor = monitor;
            _historyFilePath = ResolveHistoryPath(modDir);
        }

        private static string ResolveHistoryPath(string modDir)
        {
            try
            {
                string docsRoot = null;
                if (!string.IsNullOrEmpty(modDir))
                {
                    var modsDir = Directory.GetParent(modDir);
                    string candidate = modsDir?.Parent?.FullName;
                    if (!string.IsNullOrEmpty(candidate) && Directory.Exists(candidate))
                        docsRoot = candidate;
                }
                if (string.IsNullOrEmpty(docsRoot))
                {
                    string docs = Environment.GetFolderPath(Environment.SpecialFolder.Personal);
                    if (!string.IsNullOrEmpty(docs) && Directory.Exists(docs))
                        docsRoot = docs;
                }
                if (!string.IsNullOrEmpty(docsRoot))
                {
                    string gDir = Path.Combine(docsRoot, ".garden");
                    try { Directory.CreateDirectory(gDir); } catch { }
                    return Path.Combine(gDir, "sdv_lan_history.txt");
                }
            }
            catch { }
            return null;
        }

        private static void EnsureNativeResolved()
        {
            if (_nativeResolved) return;
            _nativeResolved = true;
            try
            {
                IntPtr rtldDefault = new IntPtr(-2);
                IntPtr pIp = DarwinDlsym(rtldDefault, "sdv_get_local_lan_ip");
                if (pIp != IntPtr.Zero)
                    _fnGetLanIp = Marshal.GetDelegateForFunctionPointer<NativeGetLanIpDelegate>(pIp);
                IntPtr pClip = DarwinDlsym(rtldDefault, "sdv_copy_to_clipboard");
                if (pClip != IntPtr.Zero)
                    _fnCopyClipboard = Marshal.GetDelegateForFunctionPointer<NativeCopyClipboardDelegate>(pClip);
            }
            catch { }
        }

        public string GetLocalLanIp(bool forceRefresh = false)
        {
            long now = Environment.TickCount64;
            if (!forceRefresh && !string.IsNullOrEmpty(_localIp) && now < _localIpNextRefreshMs)
                return _localIp;

            _localIpNextRefreshMs = now + 5000;
            string found = TryGetNativeLanIp();
            if (string.IsNullOrEmpty(found))
                found = TryGetManagedLanIp();
            if (!string.IsNullOrEmpty(found))
                _localIp = found;
            return _localIp;
        }

        private static string TryGetNativeLanIp()
        {
            EnsureNativeResolved();
            if (_fnGetLanIp == null) return null;
            IntPtr buf = IntPtr.Zero;
            try
            {
                buf = Marshal.AllocHGlobal(64);
                int len = _fnGetLanIp(buf, 64);
                if (len > 0 && len < 64)
                {
                    string s = Marshal.PtrToStringUTF8(buf, len)?.Trim();
                    if (!string.IsNullOrEmpty(s) && IPAddress.TryParse(s, out IPAddress addr) && addr.AddressFamily == AddressFamily.InterNetwork)
                        return s;
                }
            }
            catch { }
            finally
            {
                if (buf != IntPtr.Zero)
                    Marshal.FreeHGlobal(buf);
            }
            return null;
        }

        private static string TryGetManagedLanIp()
        {
            // Fast UDP route-table probe (sends zero packets on the wire!)
            try
            {
                using var sock = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
                sock.Connect("192.168.1.1", StardewLanPort);
                if (sock.LocalEndPoint is IPEndPoint ep && IsUsableLanIpv4(ep.Address))
                    return ep.Address.ToString();
            }
            catch { }

            try
            {
                string fallback = null;
                foreach (NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up) continue;
                    if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                    string name = ni.Name ?? "";
                    if (name.StartsWith("pdp_ip", StringComparison.OrdinalIgnoreCase)) continue;
                    foreach (UnicastIPAddressInformation ua in ni.GetIPProperties().UnicastAddresses)
                    {
                        if (ua.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                        if (!IsUsableLanIpv4(ua.Address)) continue;
                        string ipStr = ua.Address.ToString();
                        if (string.Equals(name, "en0", StringComparison.OrdinalIgnoreCase))
                            return ipStr;
                        if (fallback == null)
                            fallback = ipStr;
                    }
                }
                return fallback;
            }
            catch { }
            return null;
        }

        private static bool IsUsableLanIpv4(IPAddress addr)
        {
            if (addr == null || addr.AddressFamily != AddressFamily.InterNetwork) return false;
            if (IPAddress.IsLoopback(addr)) return false;
            byte[] b = addr.GetAddressBytes();
            if (b.Length != 4) return false;
            if (b[0] == 0 || b[0] == 127) return false;
            if (b[0] == 169 && b[1] == 254) return false; // APIPA link-local
            return true;
        }

        public static bool CopyToClipboard(string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            bool ok = false;
            try
            {
                EnsureNativeResolved();
                if (_fnCopyClipboard != null)
                {
                    _fnCopyClipboard(text);
                    ok = true;
                }
            }
            catch { }

            if (!ok)
            {
                try
                {
                    DesktopClipboard.SetText(text);
                    ok = true;
                }
                catch { }
            }
            return ok;
        }

        private void EnsureHistoryLoaded()
        {
            if (_historyLoaded) return;
            _historyLoaded = true;
            var loaded = new List<string>(MaxRecentIps + 2);
            try
            {
                if (!string.IsNullOrEmpty(_historyFilePath) && File.Exists(_historyFilePath))
                {
                    foreach (string raw in File.ReadAllLines(_historyFilePath))
                    {
                        string ip = NormalizeIpEntry(raw);
                        if (!string.IsNullOrEmpty(ip) && !loaded.Contains(ip))
                            loaded.Add(ip);
                        if (loaded.Count >= MaxRecentIps) break;
                    }
                }
            }
            catch { }

            // Seed from Stardew's StartupPreferences.lastEnteredIP if not already present
            try
            {
                var prefs = new StartupPreferences();
                prefs.loadPreferences(async: false, applyLanguage: false);
                string lastIp = NormalizeIpEntry(prefs.lastEnteredIP);
                if (!string.IsNullOrEmpty(lastIp) && !loaded.Contains(lastIp))
                    loaded.Insert(0, lastIp);
            }
            catch { }

            lock (_lock)
            {
                _recentIps.Clear();
                for (int i = 0; i < loaded.Count && i < MaxRecentIps; i++)
                    _recentIps.Add(loaded[i]);
            }
        }

        private void RecordRecentIp(string ip)
        {
            string norm = NormalizeIpEntry(ip);
            if (string.IsNullOrEmpty(norm)) return;
            List<string> snapshot;
            lock (_lock)
            {
                _recentIps.RemoveAll(x => string.Equals(x, norm, StringComparison.OrdinalIgnoreCase));
                _recentIps.Insert(0, norm);
                while (_recentIps.Count > MaxRecentIps)
                    _recentIps.RemoveAt(_recentIps.Count - 1);
                snapshot = new List<string>(_recentIps);
            }
            try
            {
                if (!string.IsNullOrEmpty(_historyFilePath))
                    File.WriteAllLines(_historyFilePath, snapshot, Encoding.UTF8);
            }
            catch { }
        }

        private static string NormalizeIpEntry(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return null;
            string s = raw.Trim();
            // Strip optional :24642 suffix for display/probe consistency if default port
            int colon = s.LastIndexOf(':');
            if (colon > 0 && s.IndexOf(':') == colon)
            {
                string portPart = s.Substring(colon + 1);
                if (portPart == "24642")
                    s = s.Substring(0, colon);
            }
            if (s.Length < 4 || s.Length > 45) return null;
            if (string.Equals(s, "localhost", StringComparison.OrdinalIgnoreCase) || s == "127.0.0.1")
                return null;
            return s;
        }

        public void StartScan()
        {
            EnsureHistoryLoaded();
            if (_scanRunning) return;
            _scanRunning = true;
            int gen = Interlocked.Increment(ref _scanGen);
            try
            {
                _scanThread = new Thread(() => ScanWorkerLoop(gen))
                {
                    IsBackground = true,
                    Name = "GardenLanScanner",
                    Priority = ThreadPriority.BelowNormal
                };
                _scanThread.Start();
            }
            catch (Exception ex)
            {
                _scanRunning = false;
                _monitor?.Log($"[LanCoop] Scanner thread failed to start: {ex.Message}", LogLevel.Debug);
            }
        }

        public void TriggerRescan(double nowSec)
        {
            _scanFlashUntilSec = nowSec + 0.85;
            GetLocalLanIp(forceRefresh: true);
            if (!_scanRunning)
            {
                StartScan();
                return;
            }
            try { _rescanSignal.Set(); } catch { }
        }

        public void StopScan()
        {
            if (!_scanRunning) return;
            _scanRunning = false;
            Interlocked.Increment(ref _scanGen);
            try { _rescanSignal.Set(); } catch { }
            try { _activeUdp?.Close(); } catch { }
            _activeUdp = null;
            _ownedTouchId = -1;
        }

        private void ScanWorkerLoop(int gen)
        {
            UdpClient udp = null;
            try
            {
                udp = new UdpClient(AddressFamily.InterNetwork);
                udp.Client.ReceiveTimeout = 200;
                try { udp.EnableBroadcast = true; } catch { }
                try { udp.Client.SendBufferSize = 65536; } catch { }
                try { udp.Client.ReceiveBufferSize = 65536; } catch { }
                _activeUdp = udp;

                while (_scanRunning && Volatile.Read(ref _scanGen) == gen)
                {
                    long waveStartMs = Stopwatch.GetTimestamp();
                    SendDiscoveryWave(udp, gen);
                    Interlocked.Increment(ref _scanWavesCompleted);

                    // Receive responses in tight non-blocking slices for up to ScanWaveIntervalMs
                    long listenUntil = Environment.TickCount64 + ScanWaveIntervalMs;
                    while (_scanRunning && Volatile.Read(ref _scanGen) == gen)
                    {
                        long nowMs = Environment.TickCount64;
                        PruneExpiredRooms(nowMs);

                        bool receivedAny = false;
                        try
                        {
                            while (_scanRunning && udp.Available > 0)
                            {
                                IPEndPoint remote = new IPEndPoint(IPAddress.Any, 0);
                                byte[] data = udp.Receive(ref remote);
                                if (remote != null && data != null &&
                                    ParseLidgrenDiscoveryResponse(data, out string version))
                                {
                                    string senderIp = remote.Address.ToString();
                                    string myIp = _localIp;
                                    if (!string.Equals(senderIp, myIp, StringComparison.OrdinalIgnoreCase) &&
                                        !IPAddress.IsLoopback(remote.Address))
                                    {
                                        double elapsedMs = (Stopwatch.GetTimestamp() - waveStartMs) * 1000.0 / Stopwatch.Frequency;
                                        int ping = Math.Clamp((int)Math.Round(elapsedMs), 1, 999);
                                        UpsertRoom(senderIp, version, ping, Environment.TickCount64);
                                        receivedAny = true;
                                    }
                                }
                            }
                        }
                        catch (SocketException) { }
                        catch (ObjectDisposedException) { return; }

                        if (nowMs >= listenUntil)
                            break;

                        // Wait 60ms or wake immediately on manual [SCAN] tap
                        if (!receivedAny)
                        {
                            if (_rescanSignal.WaitOne(60))
                                break;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                if (_scanRunning)
                    _monitor?.Log($"[LanCoop] Scanner exited: {ex.Message}", LogLevel.Trace);
            }
            finally
            {
                try { udp?.Close(); } catch { }
                try { udp?.Dispose(); } catch { }
                if (ReferenceEquals(_activeUdp, udp))
                    _activeUdp = null;
            }
        }

        private void SendDiscoveryWave(UdpClient udp, int gen)
        {
            string localIp = GetLocalLanIp(forceRefresh: false);

            // 1. Direct-probe saved recent LAN IPs FIRST (instant <5ms hit for PC/Tailscale hosts!)
            List<string> recentCopy;
            lock (_lock)
            {
                recentCopy = new List<string>(_recentIps);
            }
            for (int i = 0; i < recentCopy.Count; i++)
            {
                if (!_scanRunning || Volatile.Read(ref _scanGen) != gen) return;
                TrySendProbeHost(udp, recentCopy[i]);
            }

            // 2. Global LAN broadcast (255.255.255.255:24642)
            TrySendProbeIp(udp, IPAddress.Broadcast);

            // 3. Directed subnet broadcast (<a.b.c>.255) + paced /24 unicast sweep
            //    (Guaranteed discovery even on Wi-Fi routers with multicast/broadcast throttling!)
            if (!string.IsNullOrEmpty(localIp) && IPAddress.TryParse(localIp, out IPAddress localAddr) &&
                localAddr.AddressFamily == AddressFamily.InterNetwork)
            {
                byte[] b = localAddr.GetAddressBytes();
                if (b.Length == 4)
                {
                    byte myLast = b[3];
                    TrySendProbeIp(udp, new IPAddress(new byte[] { b[0], b[1], b[2], 255 }));

                    byte[] probeBytes = { b[0], b[1], b[2], 1 };
                    int sentInBurst = 0;
                    for (int host = 1; host <= 254; host++)
                    {
                        if (!_scanRunning || Volatile.Read(ref _scanGen) != gen) return;
                        if (host == myLast) continue;
                        probeBytes[3] = (byte)host;
                        TrySendProbeIp(udp, new IPAddress(probeBytes));
                        if (++sentInBurst >= 28)
                        {
                            sentInBurst = 0;
                            Thread.Sleep(8);
                        }
                    }
                }
            }
        }

        private static void TrySendProbeHost(UdpClient udp, string host)
        {
            if (string.IsNullOrWhiteSpace(host)) return;
            try
            {
                string trimmed = host.Trim();
                int port = StardewLanPort;
                int colon = trimmed.LastIndexOf(':');
                if (colon > 0 && trimmed.IndexOf(':') == colon)
                {
                    string portPart = trimmed.Substring(colon + 1);
                    if (int.TryParse(portPart, out int p) && p > 0 && p <= 65535)
                        port = p;
                    trimmed = trimmed.Substring(0, colon);
                }
                if (IPAddress.TryParse(trimmed, out IPAddress ip) && ip.AddressFamily == AddressFamily.InterNetwork)
                {
                    udp.Send(LidgrenDiscoveryPacket, LidgrenDiscoveryPacket.Length, new IPEndPoint(ip, port));
                }
            }
            catch { }
        }

        private static void TrySendProbeIp(UdpClient udp, IPAddress ip)
        {
            try
            {
                udp.Send(LidgrenDiscoveryPacket, LidgrenDiscoveryPacket.Length, new IPEndPoint(ip, StardewLanPort));
            }
            catch { }
        }

        /// <summary>
        /// Parses an unmodded Stardew Valley 1.6.15 Lidgren DiscoveryResponse packet (0x89):
        /// [0] = 0x89 (NetMessageType.DiscoveryResponse)
        /// [1..2] = sequence (LE16)
        /// [3..4] = payload bit length (LE16)
        /// [5..] = ReadString(protocolVersion) + ReadString("StardewValley")
        /// </summary>
        private static bool ParseLidgrenDiscoveryResponse(byte[] data, out string protocolVersion)
        {
            protocolVersion = "";
            if (data == null || data.Length < 10) return false;
            if (data[0] != 0x89) return false;

            int offset = 5;
            if (!TryReadLidgrenString(data, ref offset, out string ver))
                return false;
            if (!TryReadLidgrenString(data, ref offset, out string appName))
                return false;
            if (!string.Equals(appName, "StardewValley", StringComparison.Ordinal))
                return false;

            protocolVersion = string.IsNullOrWhiteSpace(ver) ? "1.6" : ver.Trim();
            return true;
        }

        private static bool TryReadLidgrenString(byte[] data, ref int offset, out string result)
        {
            result = null;
            if (offset >= data.Length) return false;
            int len = 0;
            int shift = 0;
            while (true)
            {
                if (offset >= data.Length || shift > 28) return false;
                byte b = data[offset++];
                len |= (b & 0x7F) << shift;
                if ((b & 0x80) == 0) break;
                shift += 7;
            }
            if (len < 0 || len > 128 || offset + len > data.Length) return false;
            result = Encoding.UTF8.GetString(data, offset, len);
            offset += len;
            return true;
        }

        private void UpsertRoom(string ip, string version, int pingMs, long nowMs)
        {
            lock (_lock)
            {
                for (int i = 0; i < _rooms.Count; i++)
                {
                    if (string.Equals(_rooms[i].Ip, ip, StringComparison.OrdinalIgnoreCase))
                    {
                        _rooms[i].Version = version;
                        _rooms[i].PingMs = Math.Min(_rooms[i].PingMs, pingMs);
                        _rooms[i].LastSeenMs = nowMs;
                        return;
                    }
                }
                _rooms.Add(new LanRoomInfo
                {
                    Ip = ip,
                    Version = version,
                    PingMs = pingMs,
                    LastSeenMs = nowMs
                });
                _rooms.Sort((a, b) => string.CompareOrdinal(a.Ip, b.Ip));
            }
        }

        private void PruneExpiredRooms(long nowMs)
        {
            lock (_lock)
            {
                for (int i = _rooms.Count - 1; i >= 0; i--)
                {
                    if (nowMs - _rooms[i].LastSeenMs > RoomExpireMs)
                        _rooms.RemoveAt(i);
                }
            }
        }

        /// <summary>
        /// Global 60Hz tick watchdog:
        /// 1. Keeps background scanner active ONLY while CoopMenu Join tab is open (zero battery drain elsewhere!).
        /// 2. Recovers automatically if Game1 ever gets orphaned in loadingMode (6) with no loader & no FarmhandMenu.
        /// </summary>
        public void TickGlobal()
        {
            IClickableMenu raw = Game1.activeClickableMenu;
            IClickableMenu top = (raw is TitleMenu && TitleMenu.subMenu != null) ? TitleMenu.subMenu : raw;
            bool onCoopJoin = top is CoopMenu cm && cm.currentTab == CoopMenu.Tab.JOIN_TAB;
            if (onCoopJoin)
            {
                if (!_scanRunning)
                    StartScan();
            }
            else if (_scanRunning)
            {
                StopScan();
            }

            // Remember manually-typed LAN IPs in Recent history too
            if (top is FarmhandMenu fhNow && fhNow.client is LidgrenClient lcNow &&
                !string.IsNullOrWhiteSpace(lcNow.address) &&
                !string.Equals(lcNow.address, _lastRecordedFarmhandIp, StringComparison.OrdinalIgnoreCase))
            {
                _lastRecordedFarmhandIp = lcNow.address;
                EnsureHistoryLoaded();
                RecordRecentIp(lcNow.address);
            }

            // Orphaned loadingMode (6) watchdog (safety net in addition to IL fix in QuickSaveManager.Update)
            bool isFarmhandLoading =
                raw is FarmhandMenu ||
                (raw is TitleMenu && TitleMenu.subMenu is FarmhandMenu);

            if (Game1.gameMode == 6 && Game1.currentLoader == null && !isFarmhandLoading)
            {
                if (++_orphanedLoadingTicks >= 240)
                {
                    _orphanedLoadingTicks = 0;
                    _monitor?.Log("[LanCoop] Watchdog detected orphaned loadingMode (6) with no active loader or FarmhandMenu — safely returning to Title.", LogLevel.Warn);
                    try { Game1.ExitToTitle(); } catch { }
                }
            }
            else
            {
                _orphanedLoadingTicks = 0;
            }
        }

        /// <summary>
        /// Computes responsive, zero-overlap layout rectangles for CoopMenu (both Join & Host tabs).
        /// </summary>
        private void ComputeLayout(
            IClickableMenu topMenu,
            Func<Point, Vector2> fnUiToVp,
            int vpW,
            int vpH,
            int safeLeftPx,
            int safeRightPx)
        {
            _ipPillRect = Rectangle.Empty;
            _copyBtnRect = Rectangle.Empty;
            _panelRect = Rectangle.Empty;
            _scanBtnRect = Rectangle.Empty;
            _roomRowCount = 0;
            _recentChipCount = 0;

            if (!(topMenu is CoopMenu cm))
                return;

            GetLocalLanIp(forceRefresh: false);
            EnsureHistoryLoaded();

            int pad = Math.Max(8, vpH / 88);
            int topY = Math.Max(12, (int)(vpH * 0.022f));

            // 1. Top-Right Local LAN IP Badge + [COPY] Button (always clear of top-left ESC pill & centered CoopMenu!)
            int pillH = Math.Clamp((int)(vpH * 0.072f), 40, 62);
            int copyW = Math.Clamp((int)(vpW * 0.088f), 78, 128);
            int pillW = Math.Clamp((int)(vpW * 0.30f), 250, Math.Min(430, vpW - safeLeftPx - safeRightPx - 140));
            int pillX = Math.Max(safeLeftPx + 110, vpW - safeRightPx - pillW - 14);
            _ipPillRect = new Rectangle(pillX, topY, pillW, pillH);
            _copyBtnRect = new Rectangle(_ipPillRect.Right - copyW - 6, _ipPillRect.Y + 5, copyW, pillH - 10);

            if (cm.currentTab != CoopMenu.Tab.JOIN_TAB)
                return;

            // 2. Auto LAN Room Radar Panel inside empty lower region of CoopMenu Join Tab
            Rectangle boxVp;
            if (fnUiToVp != null && cm.width > 100 && cm.height > 100)
            {
                Vector2 tl = fnUiToVp(new Point(cm.xPositionOnScreen + 28, cm.yPositionOnScreen + 28));
                Vector2 br = fnUiToVp(new Point(cm.xPositionOnScreen + cm.width - 28, cm.yPositionOnScreen + cm.height - 22));

                // Find bottom of ALL occupied vanilla Join slots (so >=3 rooms are never covered by the Radar panel!)
                int occupiedSlots = 1;
                try
                {
                    if (cm.MenuSlots != null && cm.MenuSlots.Count > 0)
                    {
                        int visCap = cm.slotButtons != null && cm.slotButtons.Count > 0 ? cm.slotButtons.Count : 4;
                        occupiedSlots = Math.Min(cm.MenuSlots.Count, visCap);
                    }
                }
                catch { }

                int slotBottomVpY = (int)tl.Y + Math.Max(68, (int)((br.Y - tl.Y) * 0.25f));
                try
                {
                    if (cm.slotButtons != null && cm.slotButtons.Count > 0)
                    {
                        int lastIdx = Math.Clamp(occupiedSlots - 1, 0, cm.slotButtons.Count - 1);
                        var sb = cm.slotButtons[lastIdx];
                        if (sb != null && sb.bounds.Height > 0)
                        {
                            Vector2 sBr = fnUiToVp(new Point(sb.bounds.Right, sb.bounds.Bottom));
                            slotBottomVpY = Math.Max(slotBottomVpY, (int)sBr.Y + Math.Max(10, pad));
                        }
                    }
                }
                catch { }

                int pX = Math.Clamp((int)tl.X, safeLeftPx + 16, vpW - 260);
                int pRight = Math.Clamp((int)br.X, pX + 240, vpW - safeRightPx - 16);
                int availH = (int)br.Y - slotBottomVpY;
                if (availH < 92)
                {
                    // Vanilla Join list already fills the menu -> dock compact Radar strip below the menu or hide to avoid overlap!
                    int belowY = (int)br.Y + 8;
                    if (vpH - belowY >= 92)
                        boxVp = new Rectangle(pX, belowY, pRight - pX, vpH - belowY - 8);
                    else
                        return;
                }
                else
                {
                    int pY = Math.Clamp(slotBottomVpY, topY + pillH + 14, vpH - 120);
                    int pBottom = Math.Clamp((int)br.Y, pY + 92, vpH - 16);
                    boxVp = new Rectangle(pX, pY, pRight - pX, pBottom - pY);
                }
            }
            else
            {
                int w = Math.Clamp((int)(vpW * 0.56f), 360, vpW - safeLeftPx - safeRightPx - 40);
                int h = Math.Clamp((int)(vpH * 0.42f), 170, vpH - topY - pillH - 40);
                boxVp = new Rectangle((vpW - w) / 2, vpH - h - 22, w, h);
            }

            if (boxVp.Height < 92 || boxVp.Width < 220)
                return;

            _panelRect = boxVp;

            int inPad = Math.Max(10, Math.Min(18, _panelRect.Width / 34));
            int hdrH = Math.Clamp((int)(_panelRect.Height * 0.20f), 30, 44);
            int scanW = Math.Clamp((int)(_panelRect.Width * 0.18f), 76, 118);
            _scanBtnRect = new Rectangle(_panelRect.Right - inPad - scanW, _panelRect.Y + inPad, scanW, hdrH);

            // Snapshot live rooms & non-duplicate recent IPs
            _drawRoomsScratch.Clear();
            _drawRecentScratch.Clear();
            long nowMs = Environment.TickCount64;
            lock (_lock)
            {
                for (int i = 0; i < _rooms.Count; i++)
                {
                    if (nowMs - _rooms[i].LastSeenMs <= RoomExpireMs)
                        _drawRoomsScratch.Add(_rooms[i]);
                }
                for (int i = 0; i < _recentIps.Count; i++)
                {
                    string rip = _recentIps[i];
                    bool alreadyLive = false;
                    for (int k = 0; k < _drawRoomsScratch.Count; k++)
                    {
                        if (string.Equals(_drawRoomsScratch[k].Ip, rip, StringComparison.OrdinalIgnoreCase))
                        {
                            alreadyLive = true;
                            break;
                        }
                    }
                    if (!alreadyLive)
                        _drawRecentScratch.Add(rip);
                }
            }

            int bodyTop = _panelRect.Y + inPad + hdrH + Math.Max(6, inPad / 2);
            int recentRowH = (_drawRecentScratch.Count > 0) ? Math.Clamp((int)(_panelRect.Height * 0.19f), 30, 42) : 0;
            int bodyBottom = _panelRect.Bottom - inPad - (recentRowH > 0 ? (recentRowH + 6) : 0);
            int bodyH = Math.Max(36, bodyBottom - bodyTop);

            // Live discovered LAN room rows (up to 3 rows)
            int showRooms = Math.Min(_drawRoomsScratch.Count, MaxVisibleRooms);
            if (showRooms > 0)
            {
                int rowGap = Math.Max(6, inPad / 2);
                int rowH = Math.Clamp((bodyH - rowGap * (showRooms - 1)) / Math.Max(1, showRooms), 38, 60);
                int joinW = Math.Clamp((int)(_panelRect.Width * 0.19f), 84, 132);
                for (int i = 0; i < showRooms; i++)
                {
                    int ry = bodyTop + i * (rowH + rowGap);
                    if (ry + rowH > bodyBottom + 4) break;
                    var rowR = new Rectangle(_panelRect.X + inPad, ry, _panelRect.Width - inPad * 2, rowH);
                    var joinR = new Rectangle(rowR.Right - joinW - 6, rowR.Y + 5, joinW, rowH - 10);
                    _roomRowRects[_roomRowCount] = rowR;
                    _roomJoinRects[_roomRowCount] = joinR;
                    _roomRowIps[_roomRowCount] = _drawRoomsScratch[i].Ip;
                    _roomRowCount++;
                }
            }

            // Recent LAN IP quick-tap chips along the bottom of the panel
            if (_drawRecentScratch.Count > 0 && recentRowH >= 28)
            {
                int chipY = _panelRect.Bottom - inPad - recentRowH;
                int labelW = Math.Clamp((int)(_panelRect.Width * 0.17f), 64, 102);
                int cx = _panelRect.X + inPad + labelW + 6;
                int availW = _panelRect.Right - inPad - cx;
                int count = Math.Min(_drawRecentScratch.Count, MaxRecentIps);
                int gap = 6;
                int maxChipW = Math.Clamp((availW - gap * (count - 1)) / Math.Max(1, count), 86, 175);
                for (int i = 0; i < count; i++)
                {
                    if (cx + 76 > _panelRect.Right - inPad) break;
                    int cw = Math.Min(maxChipW, _panelRect.Right - inPad - cx);
                    _recentChipRects[_recentChipCount] = new Rectangle(cx, chipY, cw, recentRowH);
                    _recentChipIps[_recentChipCount] = _drawRecentScratch[i];
                    _recentChipCount++;
                    cx += cw + gap;
                }
            }
        }

        /// <summary>
        /// Handles touches inside our LAN IP Copy pill, [SCAN] button, live LAN room rows, and Recent IP chips.
        /// Returns true if the touch was consumed by LanCoopHelper (so CoopMenu doesn't double-process it).
        /// </summary>
        public bool HandleTouches(
            IClickableMenu topMenu,
            TouchCollection touches,
            Func<Vector2, Vector2> fnRawToVp,
            Func<Point, Vector2> fnUiToVp,
            int vpW,
            int vpH,
            int safeLeftPx,
            int safeRightPx,
            double nowSec)
        {
            if (!(topMenu is CoopMenu cm))
            {
                _ownedTouchId = -1;
                return false;
            }

            ComputeLayout(topMenu, fnUiToVp, vpW, vpH, safeLeftPx, safeRightPx);

            if (touches.Count == 0)
            {
                _ownedTouchId = -1;
                return false;
            }

            bool consumed = false;
            for (int i = 0; i < touches.Count; i++)
            {
                TouchLocation tl = touches[i];
                bool active = tl.State == TouchLocationState.Pressed || tl.State == TouchLocationState.Moved;
                Vector2 vp = fnRawToVp != null ? fnRawToVp(tl.Position) : tl.Position;
                Point pt = new Point((int)vp.X, (int)vp.Y);

                if (_ownedTouchId >= 0 && tl.Id == _ownedTouchId)
                {
                    consumed = true;
                    if (!active)
                        _ownedTouchId = -1;
                    continue;
                }

                if (tl.State != TouchLocationState.Pressed)
                    continue;

                // 1. Copy Local LAN IP pill (tapping anywhere on the IP pill or [COPY] copies the IP!)
                if (!_ipPillRect.IsEmpty && _ipPillRect.Contains(pt))
                {
                    _ownedTouchId = tl.Id;
                    consumed = true;
                    string ip = GetLocalLanIp(forceRefresh: true);
                    if (!string.IsNullOrEmpty(ip))
                    {
                        CopyToClipboard(ip);
                        _copiedUntilSec = nowSec + 2.2;
                        try { Game1.playSound("coin"); } catch { }
                    }
                    else
                    {
                        try { Game1.playSound("cancel"); } catch { }
                    }
                    continue;
                }

                if (cm.currentTab != CoopMenu.Tab.JOIN_TAB || _panelRect.IsEmpty)
                    continue;

                // 2. [SCAN] button
                if (!_scanBtnRect.IsEmpty && _scanBtnRect.Contains(pt))
                {
                    _ownedTouchId = tl.Id;
                    consumed = true;
                    TriggerRescan(nowSec);
                    try { Game1.playSound("smallSelect"); } catch { }
                    continue;
                }

                // 3. Discovered live LAN room row (1-tap anywhere on row or [JOIN] button!)
                bool hitRoom = false;
                for (int r = 0; r < _roomRowCount; r++)
                {
                    if (_roomRowRects[r].Contains(pt) || _roomJoinRects[r].Contains(pt))
                    {
                        _ownedTouchId = tl.Id;
                        consumed = true;
                        hitRoom = true;
                        JoinLanIp(cm, _roomRowIps[r], nowSec);
                        break;
                    }
                }
                if (hitRoom) continue;

                // 4. Recent LAN IP chip (1-tap direct join!)
                bool hitRecent = false;
                for (int c = 0; c < _recentChipCount; c++)
                {
                    if (_recentChipRects[c].Contains(pt))
                    {
                        _ownedTouchId = tl.Id;
                        consumed = true;
                        hitRecent = true;
                        JoinLanIp(cm, _recentChipIps[c], nowSec);
                        break;
                    }
                }
                if (hitRecent) continue;

                // Swallow stray taps inside our radar panel body so they don't click empty vanilla slots underneath
                if (_panelRect.Contains(pt))
                {
                    _ownedTouchId = tl.Id;
                    consumed = true;
                }
            }

            return consumed;
        }

        private void JoinLanIp(CoopMenu coopMenu, string ip, double nowSec)
        {
            if (string.IsNullOrWhiteSpace(ip)) return;
            ip = ip.Trim();
            _joiningIpText = ip;
            _joiningUntilSec = nowSec + 1.5;
            RecordRecentIp(ip);
            StopScan();

            // Persist into Stardew's StartupPreferences.lastEnteredIP exactly like vanilla CoopMenu
            try
            {
                var prefs = new StartupPreferences();
                prefs.loadPreferences(async: false, applyLanguage: false);
                prefs.lastEnteredIP = ip;
                prefs.savePreferences(async: false, update_language_from_ingame_language: false);
            }
            catch { }

            try
            {
                Game1.playSound("bigSelect");
            }
            catch { }

            try
            {
                _monitor?.Log($"[LanCoop] 1-Tap Join LAN host: {ip}:{StardewLanPort}", LogLevel.Info);
                var mp = Game1MultiplayerField?.GetValue(null) as Multiplayer;
                if (mp == null)
                    throw new InvalidOperationException("Game1.multiplayer unavailable");
                Client client = mp.InitClient(new LidgrenClient(ip));
                var fhMenu = new FarmhandMenu(client);
                if (Game1.activeClickableMenu is TitleMenu)
                    TitleMenu.subMenu = fhMenu;
                else
                    Game1.activeClickableMenu = fhMenu;
            }
            catch (Exception ex)
            {
                _monitor?.Log($"[LanCoop] Failed to start LidgrenClient for {ip}: {ex.Message}", LogLevel.Error);
                try { Game1.playSound("cancel"); } catch { }
            }
        }

        public void Draw(
            SpriteBatch sb,
            Texture2D pixel,
            PadBridge bridge,
            IClickableMenu topMenu,
            Func<Point, Vector2> fnUiToVp,
            int vpW,
            int vpH,
            int safeLeftPx,
            int safeRightPx,
            double nowSec)
        {
            if (sb == null || pixel == null) return;

            // Optional crisp connecting badge on FarmhandMenu top-right
            if (topMenu is FarmhandMenu fh && fh.client is LidgrenClient lc && !string.IsNullOrEmpty(lc.address))
            {
                int badgeH = Math.Clamp((int)(vpH * 0.062f), 36, 52);
                int badgeW = Math.Clamp((int)(vpW * 0.25f), 200, 320);
                var badgeR = new Rectangle(vpW - safeRightPx - badgeW - 14, Math.Max(12, (int)(vpH * 0.022f)), badgeW, badgeH);
                PixelUi.DrawParchmentBox(sb, pixel, badgeR, PixelUi.Step(vpH), 0.94f);
                string statusTxt = fh.approvingFarmhand
                    ? $"LAN: {lc.address} · LOADING"
                    : $"LAN: {lc.address}";
                float fSc = Math.Clamp(vpH / 920f, 0.65f, 1.15f);
                DrawBilingualText(sb, pixel, bridge, statusTxt, statusTxt, statusTxt, badgeR, Game1.textColor, fSc, Math.Max(1, vpH / 330));
                return;
            }

            if (!(topMenu is CoopMenu cm))
                return;

            ComputeLayout(topMenu, fnUiToVp, vpW, vpH, safeLeftPx, safeRightPx);

            int px = PixelUi.Step(vpH);
            float fBase = Math.Clamp(vpH / 860f, 0.68f, 1.28f);
            int smallFs = Math.Max(1, vpH / 340);
            Color ink = Game1.textColor;

            // 1. Top-Right Local LAN IP Badge + [COPY]
            if (!_ipPillRect.IsEmpty)
            {
                PixelUi.DrawParchmentBox(sb, pixel, _ipPillRect, px, 0.96f);

                string myIp = string.IsNullOrEmpty(_localIp)
                    ? GardenLang.L("No Wi-Fi", "Chua co Wi-Fi")
                    : _localIp;
                string ipLabel = $"IP: {myIp}";
                var textR = new Rectangle(_ipPillRect.X + 10, _ipPillRect.Y + 4, Math.Max(40, _copyBtnRect.X - _ipPillRect.X - 14), _ipPillRect.Height - 8);
                DrawBilingualText(sb, pixel, bridge, ipLabel, ipLabel, ipLabel, textR, ink, fBase * 0.86f, smallFs);

                bool copied = nowSec < _copiedUntilSec;
                Color btnTint = copied ? new Color(188, 250, 194) : new Color(255, 246, 214);
                PixelUi.DrawNativeButton(sb, pixel, bridge, _copyBtnRect, null, btnTint, fBase * 0.78f, vpH, drawShadow: false);
                DrawBilingualText(
                    sb, pixel, bridge,
                    copied ? "Copied!" : "Copy",
                    copied ? "Đã chép!" : "Chép IP",
                    copied ? "DA CHEP!" : "COPY",
                    _copyBtnRect,
                    copied ? new Color(26, 108, 44) : ink,
                    fBase * 0.78f,
                    smallFs);

                // On HOST_TAB: subtle 1-line guide tucked right below the IP pill
                if (cm.currentTab == CoopMenu.Tab.HOST_TAB && !string.IsNullOrEmpty(_localIp))
                {
                    int hintH = Math.Clamp((int)(vpH * 0.048f), 28, 38);
                    var hintR = new Rectangle(_ipPillRect.X, _ipPillRect.Bottom + 4, _ipPillRect.Width, hintH);
                    PixelUi.DrawNativeSubBox(sb, pixel, hintR, new Color(255, 248, 224), 0.92f);
                    DrawBilingualText(
                        sb, pixel, bridge,
                        "Friends join via LAN IP (port 24642)",
                        "Bạn bè nhập IP này để vào LAN (24642)",
                        "BAN BE NHAP IP NAY DE VAO (24642)",
                        hintR,
                        ink * 0.90f,
                        fBase * 0.68f,
                        Math.Max(1, smallFs));
                }
            }

            if (cm.currentTab != CoopMenu.Tab.JOIN_TAB || _panelRect.IsEmpty)
                return;

            // 2. Auto LAN Room Discovery Panel
            PixelUi.DrawNativeSubBox(sb, pixel, _panelRect, new Color(252, 238, 206), 0.94f);

            int inPad = Math.Max(10, Math.Min(18, _panelRect.Width / 34));
            int hdrH = _scanBtnRect.Height;

            // Pulsing emerald radar indicator dot
            float pulse = 0.55f + 0.45f * (float)Math.Sin(nowSec * 5.0);
            int dotSz = Math.Clamp(hdrH / 3, 8, 14);
            var dotR = new Rectangle(_panelRect.X + inPad, _panelRect.Y + inPad + (hdrH - dotSz) / 2, dotSz, dotSz);
            sb.Draw(pixel, new Rectangle(dotR.X - 2, dotR.Y - 2, dotSz + 4, dotSz + 4), new Color(36, 168, 72) * (0.28f * pulse));
            sb.Draw(pixel, dotR, (_roomRowCount > 0 ? new Color(46, 198, 86) : new Color(224, 168, 42)) * (0.85f + 0.15f * pulse));

            var hdrTextR = new Rectangle(dotR.Right + 8, _panelRect.Y + inPad, Math.Max(60, _scanBtnRect.X - dotR.Right - 14), hdrH);
            string enHdr = _roomRowCount > 0
                ? $"LAN Rooms Found ({_roomRowCount})"
                : "LAN Auto-Radar (Port 24642)";
            string viHdr = _roomRowCount > 0
                ? $"Phòng LAN tìm thấy ({_roomRowCount})"
                : "Tự động quét phòng LAN (24642)";
            string asciiHdr = _roomRowCount > 0
                ? $"PHONG LAN ({_roomRowCount})"
                : "TU DONG QUET LAN (24642)";
            DrawBilingualText(sb, pixel, bridge, enHdr, viHdr, asciiHdr, hdrTextR, ink, fBase * 0.84f, smallFs, leftAlign: true);

            // [SCAN] button
            bool scanFlash = nowSec < _scanFlashUntilSec;
            PixelUi.DrawNativeButton(sb, pixel, bridge, _scanBtnRect, null, scanFlash ? new Color(214, 246, 255) : new Color(255, 246, 214), fBase * 0.76f, vpH, drawShadow: false);
            DrawBilingualText(sb, pixel, bridge, "Scan", "Quét lại", "QUET", _scanBtnRect, ink, fBase * 0.76f, smallFs);

            // Room rows or scanning placeholder
            if (_roomRowCount > 0)
            {
                string myVer = Multiplayer.protocolVersion ?? Game1.version ?? "1.6.15";
                for (int r = 0; r < _roomRowCount && r < _drawRoomsScratch.Count; r++)
                {
                    LanRoomInfo room = _drawRoomsScratch[r];
                    Rectangle rowR = _roomRowRects[r];
                    Rectangle joinR = _roomJoinRects[r];

                    PixelUi.DrawNativeSubBox(sb, pixel, rowR, new Color(255, 250, 232), 0.98f);

                    // Green online pip
                    int pipSz = Math.Clamp(rowR.Height / 4, 8, 12);
                    var pipR = new Rectangle(rowR.X + 12, rowR.Center.Y - pipSz / 2, pipSz, pipSz);
                    sb.Draw(pixel, pipR, new Color(42, 186, 78));

                    bool verMatch = string.IsNullOrEmpty(room.Version) || string.Equals(room.Version, myVer, StringComparison.OrdinalIgnoreCase);
                    string infoStr = $"{room.Ip}   v{room.Version} · {room.PingMs}ms";
                    var infoR = new Rectangle(pipR.Right + 10, rowR.Y + 4, Math.Max(60, joinR.X - pipR.Right - 16), rowR.Height - 8);
                    DrawBilingualText(sb, pixel, bridge, infoStr, infoStr, infoStr, infoR, verMatch ? ink : new Color(168, 72, 24), fBase * 0.84f, smallFs, leftAlign: true);

                    PixelUi.DrawNativeButton(sb, pixel, bridge, joinR, null, new Color(198, 248, 198), fBase * 0.80f, vpH, drawShadow: false);
                    DrawBilingualText(sb, pixel, bridge, "Join", "Vào phòng", "VAO", joinR, new Color(24, 96, 36), fBase * 0.80f, smallFs);
                }
            }
            else
            {
                int bodyTop = _panelRect.Y + inPad + hdrH + 8;
                int bodyBottom = _recentChipCount > 0 ? (_recentChipRects[0].Y - 6) : (_panelRect.Bottom - inPad);
                var emptyR = new Rectangle(_panelRect.X + inPad, bodyTop, _panelRect.Width - inPad * 2, Math.Max(28, bodyBottom - bodyTop));
                int dots = ((int)(nowSec * 2.5)) % 4;
                string dotStr = dots == 0 ? "" : (dots == 1 ? "." : (dots == 2 ? ".." : "..."));
                bool scannedOnce = Volatile.Read(ref _scanWavesCompleted) > 0;
                string enEmpty = scannedOnce
                    ? $"Listening for PC / iOS LAN hosts on Wi-Fi{dotStr}"
                    : $"Scanning Wi-Fi for Stardew LAN hosts{dotStr}";
                string viEmpty = scannedOnce
                    ? $"Đang lắng nghe phòng LAN từ PC / iPhone cùng Wi-Fi{dotStr}"
                    : $"Đang quét Wi-Fi tìm phòng PC / iPhone{dotStr}";
                string asciiEmpty = $"DANG QUET WIFI TIM PHONG LAN{dotStr}";
                DrawBilingualText(sb, pixel, bridge, enEmpty, viEmpty, asciiEmpty, emptyR, ink * 0.78f, fBase * 0.76f, smallFs);
            }

            // Recent LAN IP quick-tap row
            if (_recentChipCount > 0)
            {
                int chipY = _recentChipRects[0].Y;
                int chipH = _recentChipRects[0].Height;
                var lblR = new Rectangle(_panelRect.X + inPad, chipY, Math.Max(48, _recentChipRects[0].X - (_panelRect.X + inPad) - 4), chipH);
                DrawBilingualText(sb, pixel, bridge, "Recent:", "Gần đây:", "GAN DAY:", lblR, ink * 0.82f, fBase * 0.72f, smallFs, leftAlign: true);

                for (int c = 0; c < _recentChipCount; c++)
                {
                    Rectangle cr = _recentChipRects[c];
                    string rip = _recentChipIps[c];
                    PixelUi.DrawNativeButton(sb, pixel, bridge, cr, null, new Color(246, 236, 212), fBase * 0.72f, vpH, drawShadow: false);
                    DrawBilingualText(sb, pixel, bridge, rip, rip, rip, cr, ink, fBase * 0.72f, smallFs);
                }
            }

            // Brief feedback banner if joining
            if (nowSec < _joiningUntilSec && !string.IsNullOrEmpty(_joiningIpText))
            {
                string jTxt = $"Connecting to {_joiningIpText}...";
                var jR = new Rectangle(_panelRect.X + inPad, _panelRect.Bottom - inPad - 34, _panelRect.Width - inPad * 2, 32);
                PixelUi.DrawParchmentBox(sb, pixel, jR, px, 0.96f);
                DrawBilingualText(sb, pixel, bridge, jTxt, $"Đang kết nối {_joiningIpText}...", $"DANG KET NOI {_joiningIpText}...", jR, new Color(28, 102, 42), fBase * 0.78f, smallFs);
            }
        }

        private static void DrawBilingualText(
            SpriteBatch sb,
            Texture2D pixel,
            PadBridge bridge,
            string enText,
            string viText,
            string asciiFallback,
            Rectangle r,
            Color color,
            float scale,
            int fallbackFs,
            bool leftAlign = false)
        {
            string primary = GardenLang.L(enText, viText);
            if (string.IsNullOrEmpty(primary)) return;

            if (TryDrawSmallFont(sb, primary, r, color, scale, leftAlign))
                return;

            // If a Vietnamese glyph isn't present in vanilla Game1.smallFont (no Vietnamese font mod installed),
            // cleanly retry Game1.smallFont with ASCII-safe text before falling back to pixel bitmap font!
            if (!string.IsNullOrEmpty(asciiFallback) && !string.Equals(primary, asciiFallback, StringComparison.Ordinal))
            {
                if (TryDrawSmallFont(sb, asciiFallback, r, color, scale, leftAlign))
                    return;
            }

            bridge?.DrawCenteredString(sb, pixel, asciiFallback ?? enText, r, color, fallbackFs);
        }

        private static bool TryDrawSmallFont(SpriteBatch sb, string text, Rectangle r, Color color, float scale, bool leftAlign)
        {
            try
            {
                if (Game1.smallFont == null || r.Width < 12 || r.Height < 10)
                    return false;
                Vector2 sz = Game1.smallFont.MeasureString(text) * scale;
                if (sz.X <= 0.5f || sz.Y <= 0.5f)
                    return false;
                float maxW = Math.Max(10f, r.Width - 10f);
                if (sz.X > maxW)
                {
                    float fit = maxW / sz.X;
                    scale *= fit;
                    sz *= fit;
                }
                float maxH = Math.Max(10f, r.Height - 4f);
                if (sz.Y > maxH)
                {
                    float fit = maxH / sz.Y;
                    scale *= fit;
                    sz *= fit;
                }
                float x = leftAlign ? (r.X + 4f) : (r.X + (r.Width - sz.X) * 0.5f);
                float y = r.Y + (r.Height - sz.Y) * 0.5f + 1f;
                Utility.drawTextWithShadow(sb, text, Game1.smallFont, new Vector2(x, y), color, scale);
                return true;
            }
            catch
            {
                return false;
            }
        }
    }
}
