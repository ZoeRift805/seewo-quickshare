using System;
using System.Collections.Generic;
using System.Text;

namespace SeewoShare;

/// <summary>二维码编码器（字节模式，版本 1-10，纠错等级 M）。
/// 仅依赖 BCL，输出模块矩阵。</summary>
public static class QrCodeGenerator
{
    // 纠错等级 M 每块纠错码字数
    private static readonly int[] EcCodewordsPerBlock =
        { 0, 10, 16, 26, 18, 24, 16, 18, 22, 22, 26 };

    // 纠错等级 M 的块数
    private static readonly int[] NumEcBlocks =
        { 0, 1, 1, 1, 2, 2, 4, 4, 4, 5, 5 };

    // 各版本总码字数
    private static readonly int[] TotalCodewords =
        { 0, 26, 44, 70, 100, 134, 172, 196, 242, 292, 346 };

    // 对齐图形中心坐标
    private static readonly int[][] AlignmentCenters =
    {
        Array.Empty<int>(),
        Array.Empty<int>(),
        new[] { 6, 18 },
        new[] { 6, 22 },
        new[] { 6, 26 },
        new[] { 6, 30 },
        new[] { 6, 34 },
        new[] { 6, 22, 38 },
        new[] { 6, 24, 42 },
        new[] { 6, 26, 46 },
        new[] { 6, 28, 50 }
    };

    private const int MaskPattern = 0;

    public static bool[,] Encode(string text)
    {
        var data = Encoding.UTF8.GetBytes(text);
        int version = ChooseVersion(data.Length);
        if (version == 0)
            throw new ArgumentException("内容过长，超出本编码器支持范围", nameof(text));

        int size = version * 4 + 17;
        var modules = new bool[size, size];
        var isFunction = new bool[size, size];

        DrawFunctionPatterns(modules, isFunction, version);
        var codewords = BuildCodewords(data, version);
        DrawCodewords(modules, isFunction, codewords);
        ApplyMask(modules, isFunction);
        DrawFormatBits(modules, isFunction);

        return modules;
    }

    private static int ChooseVersion(int byteLength)
    {
        for (int v = 1; v <= 10; v++)
        {
            int totalBits = TotalCodewords[v] * 8;
            int ecBits = EcCodewordsPerBlock[v] * NumEcBlocks[v] * 8;
            int dataBits = totalBits - ecBits;
            int countBits = v <= 9 ? 8 : 16;
            if (4 + countBits + byteLength * 8 <= dataBits)
                return v;
        }
        return 0;
    }

    private static void DrawFunctionPatterns(bool[,] m, bool[,] f, int version)
    {
        int size = m.GetLength(0);

        // 定位图形
        DrawFinder(m, f, 3, 3);
        DrawFinder(m, f, size - 4, 3);
        DrawFinder(m, f, 3, size - 4);

        // 定时图形（与定位图形分离器间隔开）
        for (int i = 8; i < size - 8; i++)
        {
            bool dark = i % 2 == 0;
            SetFunction(m, f, i, 6, dark);
            SetFunction(m, f, 6, i, dark);
        }

        // 对齐图形
        var centers = AlignmentCenters[version];
        int n = centers.Length;
        for (int i = 0; i < n; i++)
        {
            for (int j = 0; j < n; j++)
            {
                // 跳过与三个定位图形重叠的位置
                bool overlapsFinder =
                    (i == 0 && j == 0) ||
                    (i == 0 && j == n - 1) ||
                    (i == n - 1 && j == 0);
                if (!overlapsFinder)
                    DrawAlignment(m, f, centers[i], centers[j]);
            }
        }

        // 预留格式信息区（先占位，稍后写入真实值）
        for (int i = 0; i < 9; i++)
        {
            if (i != 6)
            {
                SetFunction(m, f, 8, i, false);
                SetFunction(m, f, i, 8, false);
            }
        }
        SetFunction(m, f, 8, 8, false);
        for (int i = 0; i < 8; i++)
        {
            SetFunction(m, f, size - 1 - i, 8, false);
            if (i < 7) SetFunction(m, f, 8, size - 1 - i, false);
        }
        SetFunction(m, f, 8, size - 8, true); // 固定深色模块
    }

    private static void DrawFinder(bool[,] m, bool[,] f, int cx, int cy)
    {
        for (int dy = -4; dy <= 4; dy++)
        {
            for (int dx = -4; dx <= 4; dx++)
            {
                int x = cx + dx, y = cy + dy;
                if (x < 0 || y < 0 || x >= m.GetLength(0) || y >= m.GetLength(0)) continue;
                int dist = Math.Max(Math.Abs(dx), Math.Abs(dy));
                SetFunction(m, f, x, y, dist != 2 && dist != 4);
            }
        }
    }

    private static void DrawAlignment(bool[,] m, bool[,] f, int cx, int cy)
    {
        for (int dy = -2; dy <= 2; dy++)
        {
            for (int dx = -2; dx <= 2; dx++)
            {
                int dist = Math.Max(Math.Abs(dx), Math.Abs(dy));
                SetFunction(m, f, cx + dx, cy + dy, dist != 1);
            }
        }
    }

    private static void SetFunction(bool[,] m, bool[,] f, int x, int y, bool dark)
    {
        if (x < 0 || y < 0 || x >= m.GetLength(0) || y >= m.GetLength(0)) return;
        m[y, x] = dark;
        f[y, x] = true;
    }

    private static byte[] BuildCodewords(byte[] data, int version)
    {
        int dataBits = TotalCodewords[version] * 8 - EcCodewordsPerBlock[version] * NumEcBlocks[version] * 8;

        var bits = new List<bool>(dataBits);
        AppendBits(bits, 0b0100, 4);                       // 字节模式
        AppendBits(bits, data.Length, version <= 9 ? 8 : 16);
        foreach (var b in data) AppendBits(bits, b, 8);

        int terminator = Math.Min(4, dataBits - bits.Count);
        AppendBits(bits, 0, terminator);
        while (bits.Count % 8 != 0) bits.Add(false);

        var dataBytes = new List<byte>();
        for (int i = 0; i < bits.Count; i += 8)
        {
            int v = 0;
            for (int j = 0; j < 8; j++) v = (v << 1) | (bits[i + j] ? 1 : 0);
            dataBytes.Add((byte)v);
        }

        // 填充码字
        bool pad = true;
        while (dataBytes.Count < dataBits / 8)
        {
            dataBytes.Add((byte)(pad ? 0xEC : 0x11));
            pad = !pad;
        }

        // 分块 + RS 纠错
        int blockCount = NumEcBlocks[version];
        int ecLen = EcCodewordsPerBlock[version];
        int totalDataCodewords = dataBits / 8;
        int shortBlockLen = totalDataCodewords / blockCount;
        int numLongBlocks = totalDataCodewords % blockCount;
        int shortDataLen = shortBlockLen;

        var dataBlocks = new List<byte[]>();
        var ecBlocks = new List<byte[]>();
        int offset = 0;
        for (int i = 0; i < blockCount; i++)
        {
            int len = shortDataLen + (i >= blockCount - numLongBlocks ? 1 : 0);
            var block = new byte[len];
            Array.Copy(dataBytes.ToArray(), offset, block, 0, len);
            offset += len;
            dataBlocks.Add(block);
            ecBlocks.Add(ReedSolomon(block, ecLen));
        }

        // 交织
        var result = new List<byte>(TotalCodewords[version]);
        int maxLen = shortDataLen + (numLongBlocks > 0 ? 1 : 0);
        for (int i = 0; i < maxLen; i++)
            foreach (var block in dataBlocks)
                if (i < block.Length) result.Add(block[i]);
        for (int i = 0; i < ecLen; i++)
            foreach (var block in ecBlocks)
                result.Add(block[i]);

        return result.ToArray();
    }

    private static void AppendBits(List<bool> bits, int value, int length)
    {
        for (int i = length - 1; i >= 0; i--)
            bits.Add(((value >> i) & 1) != 0);
    }

    private static readonly byte[] GfExp = new byte[512];
    private static readonly byte[] GfLog = new byte[256];

    static QrCodeGenerator()
    {
        int x = 1;
        for (int i = 0; i < 255; i++)
        {
            GfExp[i] = (byte)x;
            GfLog[x] = (byte)i;
            x <<= 1;
            if (x >= 0x100) x ^= 0x11D;
        }
        for (int i = 255; i < 512; i++) GfExp[i] = GfExp[i - 255];
    }

    private static byte GfMul(byte a, byte b)
    {
        if (a == 0 || b == 0) return 0;
        return GfExp[GfLog[a] + GfLog[b]];
    }

    private static byte[] ReedSolomon(byte[] data, int ecLen)
    {
        // 生成多项式 (x - α^0)(x - α^1)...(x - α^(ecLen-1))
        var gen = new byte[ecLen];
        gen[ecLen - 1] = 1;
        byte root = 1;
        for (int i = 0; i < ecLen; i++)
        {
            for (int j = 0; j < ecLen; j++)
            {
                gen[j] = GfMul(gen[j], root);
                if (j + 1 < ecLen) gen[j] ^= gen[j + 1];
            }
            root = GfMul(root, 0x02);
        }

        var result = new byte[ecLen];
        foreach (var b in data)
        {
            byte factor = (byte)(b ^ result[0]);
            Array.Copy(result, 1, result, 0, ecLen - 1);
            result[ecLen - 1] = 0;
            for (int i = 0; i < ecLen; i++)
                result[i] ^= GfMul(gen[i], factor);
        }
        return result;
    }

    private static void DrawCodewords(bool[,] m, bool[,] f, byte[] codewords)
    {
        int size = m.GetLength(0);
        int totalBits = codewords.Length * 8;
        int bitIndex = 0;

        for (int right = size - 1; right >= 1; right -= 2)
        {
            if (right == 6) right = 5; // 跳过定时列
            for (int vert = 0; vert < size; vert++)
            {
                for (int j = 0; j < 2; j++)
                {
                    int x = right - j;
                    bool upward = ((right + 1) & 2) == 0;
                    int y = upward ? size - 1 - vert : vert;
                    if (!f[y, x])
                    {
                        bool bit = bitIndex < totalBits &&
                                   ((codewords[bitIndex >> 3] >> (7 - (bitIndex & 7))) & 1) != 0;
                        m[y, x] = bit;
                        bitIndex++;
                    }
                }
            }
        }
    }

    private static void ApplyMask(bool[,] m, bool[,] f)
    {
        int size = m.GetLength(0);
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                if (f[y, x]) continue;
                // 掩码 0：(x + y) % 2 == 0
                if ((x + y) % 2 == 0) m[y, x] = !m[y, x];
            }
        }
    }

    private static void DrawFormatBits(bool[,] m, bool[,] f)
    {
        int size = m.GetLength(0);
        // 纠错等级 M = 0b00，掩码 0 -> 数据位 00000
        int data = (0 << 3) | MaskPattern;
        int rem = data;
        for (int i = 0; i < 10; i++)
            rem = (rem << 1) ^ ((rem >> 9) * 0x537);
        int bits = ((data << 10) | rem) ^ 0x5412;

        // 左上
        for (int i = 0; i <= 5; i++) SetFunction(m, f, 8, i, GetBit(bits, i));
        SetFunction(m, f, 8, 7, GetBit(bits, 6));
        SetFunction(m, f, 8, 8, GetBit(bits, 7));
        SetFunction(m, f, 7, 8, GetBit(bits, 8));
        for (int i = 9; i < 15; i++) SetFunction(m, f, 14 - i, 8, GetBit(bits, i));

        // 右上 + 左下
        for (int i = 0; i < 8; i++) SetFunction(m, f, size - 1 - i, 8, GetBit(bits, i));
        for (int i = 8; i < 15; i++) SetFunction(m, f, 8, size - 15 + i, GetBit(bits, i));

        SetFunction(m, f, 8, size - 8, true); // 固定深色模块
    }

    private static bool GetBit(int value, int index) => ((value >> index) & 1) != 0;
}
