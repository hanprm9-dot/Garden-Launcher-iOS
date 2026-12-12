using System;
using System.Buffers.Binary;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using StardewModdingAPI;
using StardewValley;
using StardewValley.Network.Compress;

namespace SDVMobileControls
{
    /// <summary>
    /// 100% pure-managed, wire-compatible replacement for StardewValley.Network.Compress.LZ4NetCompression.
    /// Fixes `DllNotFoundException: liblwjgl_lz4` on iOS (both 0% JIT Mono Interpreter and ARM64 Mono JIT)
    /// when hosting or joining PC/iOS Stardew Valley 1.6.15 Co-op / LAN sessions.
    ///
    /// Wire format (identical to vanilla LZ4NetCompression):
    ///   [0]      = 127 (0x7F compression marker)
    ///   [1..4]   = int32 little-endian compressed block byte length
    ///   [5..8]   = int32 little-endian uncompressed byte length
    ///   [9..end] = raw LZ4 block stream (compatible with LWJGL LZ4_compress_default / LZ4_decompress_safe)
    /// </summary>
    internal sealed class ManagedLz4NetCompression : INetCompression
    {
        private const byte CompressionMarker = 127;
        private const int HeaderSize = 9;

        // Standard LZ4 block format constants
        private const int MinMatch = 4;
        private const int LastLiterals = 5;
        private const int MfLimit = 12;
        private const int MaxDistance = 65535;
        private const int HashLog = 12;
        private const int HashTableSize = 1 << HashLog;
        private const uint HashMultiplier = 2654435761u;

        [ThreadStatic]
        private static int[] _tlsHashTable;

        private static bool _installed;
        private static bool _resolverInstalled;

        [DllImport("/usr/lib/libSystem.dylib", EntryPoint = "dlopen")]
        private static extern IntPtr DarwinDlopen([MarshalAs(UnmanagedType.LPStr)] string path, int mode);

        public static void EnsureInstalled(IMonitor monitor)
        {
            if (!_installed)
            {
                try
                {
                    Type progType = typeof(Game1).Assembly.GetType("StardewValley.Program", throwOnError: false);
                    if (progType != null)
                    {
                        FieldInfo fNet = progType.GetField("netCompression", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
                        if (fNet != null)
                        {
                            var codec = new ManagedLz4NetCompression();
                            fNet.SetValue(null, codec);
                            _installed = true;
                            monitor?.Log("[LAN/Co-op] Installed pure-managed LZ4NetCompression on Program.netCompression (fixes liblwjgl_lz4 DllNotFoundException on iOS).", LogLevel.Info);
                        }
                        else
                        {
                            monitor?.Log("[LAN/Co-op] Warning: Program.netCompression field not found.", LogLevel.Warn);
                        }
                    }
                }
                catch (Exception ex)
                {
                    monitor?.Log($"[LAN/Co-op] Failed to install ManagedLz4NetCompression: {ex}", LogLevel.Warn);
                }
            }

            if (!_resolverInstalled)
            {
                _resolverInstalled = true;
                try
                {
                    // Also map direct P/Invoke calls to "liblwjgl_lz4" into the host process image
                    // (where ModGarden exports native Java_org_lwjgl_util_lz4_LZ4_* symbols).
                    NativeLibrary.SetDllImportResolver(typeof(Game1).Assembly, (libraryName, assembly, searchPath) =>
                    {
                        if (string.Equals(libraryName, "liblwjgl_lz4", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(libraryName, "lwjgl_lz4", StringComparison.OrdinalIgnoreCase))
                        {
                            try
                            {
                                IntPtr selfHandle = DarwinDlopen(null, 2 /* RTLD_NOW */);
                                if (selfHandle != IntPtr.Zero)
                                    return selfHandle;
                            }
                            catch { }
                        }
                        return IntPtr.Zero;
                    });
                }
                catch
                {
                    // Resolver may already be registered by another component; Program.netCompression already handles all game traffic.
                }
            }
        }

        public static int CompressBound(int inputSize)
        {
            if (inputSize < 0 || inputSize > 0x7E000000)
                return 0;
            return inputSize + (inputSize / 255) + 16;
        }

        public byte[] CompressAbove(byte[] data, int minSizeToCompress = 256)
        {
            if (data == null || data.Length < minSizeToCompress)
                return data;

            if (data.Length == 0)
                return new byte[HeaderSize] { CompressionMarker, 0, 0, 0, 0, 0, 0, 0, 0 };

            int maxCompressed = CompressBound(data.Length);
            if (maxCompressed <= 0)
                return data;

            byte[] scratch = new byte[HeaderSize + maxCompressed];
            int compLen = EncodeBlock(data, 0, data.Length, scratch, HeaderSize, maxCompressed);
            if (compLen <= 0)
                return data;

            scratch[0] = CompressionMarker;
            BinaryPrimitives.WriteInt32LittleEndian(scratch.AsSpan(1, 4), compLen);
            BinaryPrimitives.WriteInt32LittleEndian(scratch.AsSpan(5, 4), data.Length);

            int finalLen = HeaderSize + compLen;
            if (finalLen == scratch.Length)
                return scratch;

            byte[] result = new byte[finalLen];
            Buffer.BlockCopy(scratch, 0, result, 0, finalLen);
            return result;
        }

        private const int MaxDecompressedBytes = 32 * 1024 * 1024;

        public byte[] DecompressBytes(byte[] data)
        {
            if (data == null || data.Length == 0 || data[0] != CompressionMarker)
                return data;

            if (data.Length < HeaderSize)
                throw new InvalidDataException($"Truncated LZ4 packet header ({data.Length} bytes).");

            int compLen = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(1, 4));
            int origLen = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(5, 4));
            if (origLen < 0 || origLen > MaxDecompressedBytes)
                throw new InvalidDataException($"Invalid LZ4 uncompressed length: {origLen} (max {MaxDecompressedBytes}).");
            int availComp = data.Length - HeaderSize;
            int srcLen = (compLen > 0 && compLen <= availComp) ? compLen : availComp;
            if (compLen < 0 || compLen > availComp)
                throw new InvalidDataException($"Invalid LZ4 compressed length: {compLen} (avail={availComp}).");

            byte[] output = new byte[origLen];
            if (origLen == 0)
                return output;

            int decoded = DecodeBlock(data, HeaderSize, srcLen, output, 0, origLen);
            if (decoded < 0)
                throw new InvalidDataException($"LZ4 block decompression failed (srcLen={srcLen}, expectedDst={origLen}).");

            return output;
        }

        public bool TryDecompressStream(Stream dataStream, out byte[] decompressed)
        {
            decompressed = null;
            if (dataStream == null || !dataStream.CanSeek || !dataStream.CanRead)
                throw new ArgumentException("dataStream must support both reading and seeking");

            long startPos = dataStream.Position;
            int marker = dataStream.ReadByte();
            if (marker != CompressionMarker)
            {
                dataStream.Seek(startPos, SeekOrigin.Begin);
                return false;
            }

            byte[] hdr = new byte[8];
            if (!ReadExact(dataStream, hdr, 0, 8))
            {
                dataStream.Seek(startPos, SeekOrigin.Begin);
                return false;
            }

            int compLen = BinaryPrimitives.ReadInt32LittleEndian(hdr.AsSpan(0, 4));
            int origLen = BinaryPrimitives.ReadInt32LittleEndian(hdr.AsSpan(4, 4));
            if (compLen < 0 || origLen < 0 || compLen > MaxDecompressedBytes || origLen > MaxDecompressedBytes)
                throw new InvalidDataException($"Invalid LZ4 stream header (compLen={compLen}, origLen={origLen}).");

            byte[] compBuf = new byte[compLen];
            if (compLen > 0 && !ReadExact(dataStream, compBuf, 0, compLen))
                throw new EndOfStreamException($"Truncated LZ4 payload in stream (expected {compLen} bytes).");

            byte[] output = new byte[origLen];
            if (origLen > 0)
            {
                int decoded = DecodeBlock(compBuf, 0, compLen, output, 0, origLen);
                if (decoded < 0)
                    throw new InvalidDataException($"LZ4 stream decompression failed (compLen={compLen}, origLen={origLen}).");
            }

            decompressed = output;
            return true;
        }

        private static bool ReadExact(Stream s, byte[] buf, int offset, int count)
        {
            int total = 0;
            while (total < count)
            {
                int n = s.Read(buf, offset + total, count - total);
                if (n <= 0)
                    return false;
                total += n;
            }
            return true;
        }

        private static uint ReadUInt32LE(byte[] buf, int pos)
        {
            return (uint)(buf[pos] | (buf[pos + 1] << 8) | (buf[pos + 2] << 16) | (buf[pos + 3] << 24));
        }

        private static int Hash4(byte[] buf, int pos)
        {
            return (int)((ReadUInt32LE(buf, pos) * HashMultiplier) >> (32 - HashLog));
        }

        /// <summary>
        /// Standard raw LZ4 block encoder (100% compatible with LZ4_decompress_safe).
        /// Returns compressed byte count, or 0 on insufficient dstCapacity.
        /// </summary>
        public static int EncodeBlock(byte[] src, int srcOffset, int srcLen, byte[] dst, int dstOffset, int dstCapacity)
        {
            if (srcLen == 0)
                return 0;

            int srcEnd = srcOffset + srcLen;
            int dstEnd = dstOffset + dstCapacity;
            int op = dstOffset;
            int anchor = srcOffset;

            if (srcLen >= MfLimit + 1)
            {
                int[] hashTable = _tlsHashTable;
                if (hashTable == null)
                {
                    hashTable = new int[HashTableSize];
                    _tlsHashTable = hashTable;
                }
                else
                {
                    Array.Clear(hashTable, 0, HashTableSize);
                }

                int mfLimit = srcEnd - MfLimit;
                int matchLimit = srcEnd - LastLiterals;

                // Store (pos - srcOffset + 1) so 0 unambiguously means "empty slot"
                hashTable[Hash4(src, srcOffset)] = 1;
                int ip = srcOffset + 1;

                while (ip <= mfLimit)
                {
                    int h = Hash4(src, ip);
                    int stored = hashTable[h];
                    hashTable[h] = (ip - srcOffset) + 1;

                    int refPos = stored > 0 ? (srcOffset + stored - 1) : -1;
                    int distance = ip - refPos;

                    if (refPos < srcOffset || distance <= 0 || distance > MaxDistance ||
                        ReadUInt32LE(src, refPos) != ReadUInt32LE(src, ip))
                    {
                        int step = 1 + ((ip - anchor) >> 6);
                        ip += step;
                        continue;
                    }

                    // Extend match backwards while both stay in bounds (improves ratio slightly)
                    while (ip > anchor && refPos > srcOffset && src[ip - 1] == src[refPos - 1])
                    {
                        ip--;
                        refPos--;
                    }

                    int litLen = ip - anchor;
                    int tokenPos = op++;
                    if (op >= dstEnd)
                        return 0;

                    // Literal length
                    if (litLen >= 15)
                    {
                        dst[tokenPos] = 0xF0;
                        int rem = litLen - 15;
                        while (rem >= 255)
                        {
                            if (op >= dstEnd) return 0;
                            dst[op++] = 255;
                            rem -= 255;
                        }
                        if (op >= dstEnd) return 0;
                        dst[op++] = (byte)rem;
                    }
                    else
                    {
                        dst[tokenPos] = (byte)(litLen << 4);
                    }

                    // Copy literals
                    if (litLen > 0)
                    {
                        if (op + litLen > dstEnd) return 0;
                        Buffer.BlockCopy(src, anchor, dst, op, litLen);
                        op += litLen;
                    }

                    // Write 2-byte little-endian match offset
                    if (op + 2 > dstEnd) return 0;
                    int offset = ip - refPos;
                    dst[op++] = (byte)(offset & 0xFF);
                    dst[op++] = (byte)((offset >> 8) & 0xFF);

                    // Extend match forwards up to matchLimit (keeps last 5 bytes strictly as literals!)
                    int matchLen = MinMatch;
                    int maxMatch = matchLimit - ip;
                    while (matchLen < maxMatch && src[refPos + matchLen] == src[ip + matchLen])
                        matchLen++;

                    // Match length
                    int mlCode = matchLen - MinMatch;
                    if (mlCode >= 15)
                    {
                        dst[tokenPos] |= 0x0F;
                        int rem = mlCode - 15;
                        while (rem >= 255)
                        {
                            if (op >= dstEnd) return 0;
                            dst[op++] = 255;
                            rem -= 255;
                        }
                        if (op >= dstEnd) return 0;
                        dst[op++] = (byte)rem;
                    }
                    else
                    {
                        dst[tokenPos] |= (byte)mlCode;
                    }

                    ip += matchLen;
                    anchor = ip;

                    if (ip <= mfLimit)
                    {
                        int backPos = ip - 2;
                        hashTable[Hash4(src, backPos)] = (backPos - srcOffset) + 1;
                    }
                }
            }

            // Final literal-only sequence (required by LZ4 block format)
            int lastRun = srcEnd - anchor;
            int lastTokenPos = op++;
            if (op > dstEnd) return 0;

            if (lastRun >= 15)
            {
                dst[lastTokenPos] = 0xF0;
                int rem = lastRun - 15;
                while (rem >= 255)
                {
                    if (op >= dstEnd) return 0;
                    dst[op++] = 255;
                    rem -= 255;
                }
                if (op >= dstEnd) return 0;
                dst[op++] = (byte)rem;
            }
            else
            {
                dst[lastTokenPos] = (byte)(lastRun << 4);
            }

            if (lastRun > 0)
            {
                if (op + lastRun > dstEnd) return 0;
                Buffer.BlockCopy(src, anchor, dst, op, lastRun);
                op += lastRun;
            }

            return op - dstOffset;
        }

        /// <summary>
        /// Standard raw LZ4 block decoder (100% compatible with LZ4_compress_default / LZ4_compress_HC).
        /// Returns decompressed byte count, or negative on corrupt/truncated input.
        /// </summary>
        public static int DecodeBlock(byte[] src, int srcOffset, int srcLen, byte[] dst, int dstOffset, int dstCapacity)
        {
            if (srcLen == 0)
                return 0;

            int ip = srcOffset;
            int srcEnd = srcOffset + srcLen;
            int op = dstOffset;
            int dstEnd = dstOffset + dstCapacity;

            while (ip < srcEnd)
            {
                int token = src[ip++];

                // 1. Literal length
                int litLen = token >> 4;
                if (litLen == 15)
                {
                    int b;
                    do
                    {
                        if (ip >= srcEnd) return -1;
                        b = src[ip++];
                        litLen += b;
                        if (litLen < 0) return -1;
                    } while (b == 255);
                }

                // 2. Copy literals
                if (ip + litLen > srcEnd || op + litLen > dstEnd)
                    return -2;
                if (litLen > 0)
                {
                    Buffer.BlockCopy(src, ip, dst, op, litLen);
                    ip += litLen;
                    op += litLen;
                }

                // End of block (final sequence has literals only)
                if (ip >= srcEnd)
                    break;

                // 3. Match offset (2-byte LE)
                if (ip + 2 > srcEnd)
                    return -3;
                int offset = src[ip] | (src[ip + 1] << 8);
                ip += 2;
                if (offset <= 0 || offset > (op - dstOffset))
                    return -4;

                // 4. Match length
                int matchLen = (token & 0x0F) + MinMatch;
                if ((token & 0x0F) == 15)
                {
                    int b;
                    do
                    {
                        if (ip >= srcEnd) return -5;
                        b = src[ip++];
                        matchLen += b;
                        if (matchLen < 0) return -5;
                    } while (b == 255);
                }

                if (op + matchLen > dstEnd)
                    return -6;

                // 5. Copy match (MUST support overlapping RLE when offset < matchLen!)
                int matchPos = op - offset;
                if (offset >= matchLen)
                {
                    Buffer.BlockCopy(dst, matchPos, dst, op, matchLen);
                    op += matchLen;
                }
                else
                {
                    for (int i = 0; i < matchLen; i++)
                        dst[op + i] = dst[matchPos + i];
                    op += matchLen;
                }
            }

            return op - dstOffset;
        }
    }
}
