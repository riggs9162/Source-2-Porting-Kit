namespace PortingKit.Addons.Porting;

/// <summary>Reads JPEG files, the format marketplace packs and hand-painted colour maps often arrive in.</summary>
/// <remarks>
/// <para>Decodes baseline and progressive Huffman-coded images with eight-bit samples, any chroma subsampling, restart intervals,
/// greyscale, and Adobe RGB, CMYK and YCCK files. Arithmetic-coded, lossless, hierarchical and twelve-bit files are refused with a
/// <see cref="TextureError"/>, since no texture tool writes them.</para>
/// <para>Subsampled chroma is upsampled bilinearly between sample centres, which for the common 2:1 case is libjpeg's fancy
/// upsampling, so colour edges do not come out in 16-pixel steps.</para>
/// </remarks>
public static class Jpeg
{
    private static readonly int[] ZigZag =
    [
        0, 1, 8, 16, 9, 2, 3, 10, 17, 24, 32, 25, 18, 11, 4, 5, 12, 19, 26, 33, 40, 48, 41, 34, 27, 20, 13, 6, 7, 14, 21, 28,
        35, 42, 49, 56, 57, 50, 43, 36, 29, 22, 15, 23, 30, 37, 44, 51, 58, 59, 52, 45, 38, 31, 39, 46, 53, 60, 61, 54, 47, 55, 62, 63
    ];

    /// <summary>The inverse DCT basis, indexed by sample position times eight plus frequency, with the 1/2 and 1/sqrt(2) factors folded in.</summary>
    private static readonly float[] Basis = BuildBasis();

    private static float[] BuildBasis()
    {
        var basis = new float[64];
        for (var x = 0; x < 8; x++)
        {
            for (var u = 0; u < 8; u++)
            {
                var scale = u == 0 ? 1.0 / Math.Sqrt(2.0) : 1.0;
                basis[x * 8 + u] = (float)(scale * Math.Cos((2 * x + 1) * u * Math.PI / 16.0) / 2.0);
            }
        }
        return basis;
    }

    /// <summary>Whether the bytes start with a JPEG start-of-image marker.</summary>
    public static bool Matches(ReadOnlySpan<byte> file) => file.Length >= 3 && file[0] == 0xFF && file[1] == 0xD8 && file[2] == 0xFF;

    /// <summary>Reads only the frame header, for reporting a map's size and bands without its pixels.</summary>
    public static SourceImage Probe(ReadOnlySpan<byte> file)
    {
        var at = 2;
        while (at + 1 < file.Length)
        {
            if (file[at] != 0xFF)
            {
                at++;
                continue;
            }
            int marker = file[at + 1];
            if (marker == 0xFF)
            {
                at++;
                continue;
            }
            at += 2;
            if (marker is 0x00 or 0x01 or 0xD8 or (>= 0xD0 and <= 0xD7)) continue;
            if (marker is 0xD9 or 0xDA || at + 1 >= file.Length) break;
            if (IsFrame(marker) && at + 7 < file.Length)
            {
                var width = file[at + 5] << 8 | file[at + 6];
                var height = file[at + 3] << 8 | file[at + 4];
                return SourceImage.Header(file[at + 7] == 1 ? "L" : "RGB", width, height);
            }
            at += file[at] << 8 | file[at + 1];
        }
        throw new TextureError("JPEG file has no frame header.");
    }

    /// <summary>Decodes a JPEG to greyscale or RGB pixels.</summary>
    public static SourceImage Decode(ReadOnlySpan<byte> file)
    {
        if (!Matches(file)) throw new TextureError("Not a JPEG file.");
        try
        {
            return new Decoder(file.ToArray()).Run();
        }
        catch (Exception error) when (error is IndexOutOfRangeException or ArgumentException)
        {
            throw new TextureError("Truncated or corrupt JPEG file.", error);
        }
    }

    private static bool IsFrame(int marker) => marker is >= 0xC0 and <= 0xCF and not (0xC4 or 0xC8 or 0xCC);

    private static int Extend(int value, int bits) => value < 1 << (bits - 1) ? value - (1 << bits) + 1 : value;

    private static TextureError Corrupt() => new("Corrupt JPEG scan data.");

    /// <summary>A canonical Huffman table with a nine-bit lookahead for the short codes that make up most symbols.</summary>
    private sealed class Huffman
    {
        public byte[] Values { get; }
        public int[] MaxCode { get; } = new int[17];
        public int[] Offset { get; } = new int[17];
        public byte[] LookLength { get; } = new byte[512];
        public byte[] LookValue { get; } = new byte[512];

        public Huffman(ReadOnlySpan<byte> counts, byte[] values)
        {
            Values = values;
            int code = 0, index = 0;
            for (var size = 1; size <= 16; size++)
            {
                Offset[size] = index - code;
                for (var i = 0; i < counts[size - 1]; i++, code++, index++)
                {
                    if (size > 9) continue;
                    var first = code << (9 - size);
                    for (var fill = 0; fill < 1 << (9 - size); fill++)
                    {
                        LookLength[first + fill] = (byte)size;
                        LookValue[first + fill] = values[index];
                    }
                }
                MaxCode[size] = counts[size - 1] > 0 ? code - 1 : -1;
                code <<= 1;
            }
        }
    }

    /// <summary>One colour component of the frame and its coefficients, stored dequantization-ready in natural order.</summary>
    private sealed class Component(int id, int h, int v, int table)
    {
        public int Id { get; } = id;
        public int H { get; } = h;
        public int V { get; } = v;
        public int Table { get; } = table;
        public int Width { get; set; }
        public int Height { get; set; }
        public int BlocksPerLine { get; set; }
        public int BlocksPerColumn { get; set; }
        public int Stride { get; set; }
        public int Rows { get; set; }
        public short[] Coefficients { get; set; } = [];
        public Huffman? Dc { get; set; }
        public Huffman? Ac { get; set; }
        public int Prediction { get; set; }
    }

    /// <summary>Walks the marker segments, decodes every scan into coefficients, then reconstructs and colour-converts the pixels.</summary>
    /// <remarks>The progressive refinement logic follows the T.81 annex G procedures as structured in Mozilla's pdf.js decoder.</remarks>
    private sealed class Decoder(byte[] data)
    {
        private readonly ushort[]?[] quantization = new ushort[4][];
        private readonly Huffman?[] dcTables = new Huffman?[4];
        private readonly Huffman?[] acTables = new Huffman?[4];
        private readonly List<Component> components = [];
        private int width;
        private int height;
        private int maxH;
        private int maxV;
        private int mcusPerLine;
        private int mcusPerColumn;
        private int restartInterval;
        private bool progressive;
        private bool frameSeen;
        private int adobeTransform = -1;
        private int position;
        private uint buffer;
        private int bitCount;
        private bool hitMarker;
        private int scanStart;
        private int scanEnd;
        private int approxHigh;
        private int approxLow;
        private int eobrun;
        private int refineState;
        private int refineValue;

        public SourceImage Run()
        {
            position = 2;
            while (position + 1 < data.Length)
            {
                if (data[position] != 0xFF)
                {
                    position++;
                    continue;
                }
                int marker = data[position + 1];
                if (marker == 0xFF)
                {
                    position++;
                    continue;
                }
                position += 2;
                if (marker is 0x00 or 0x01 or 0xD8 or (>= 0xD0 and <= 0xD7)) continue;
                if (marker == 0xD9) break;
                var length = Word(position);
                var start = position + 2;
                var end = position + length;
                if (length < 2 || end > data.Length) throw new TextureError("Truncated JPEG segment.");
                switch (marker)
                {
                    case 0xDB:
                        ReadQuantization(start, end);
                        break;
                    case 0xC4:
                        ReadHuffman(start, end);
                        break;
                    case 0xDD:
                        restartInterval = Word(start);
                        break;
                    case 0xC0 or 0xC1 or 0xC2:
                        ReadFrame(start, marker == 0xC2);
                        break;
                    case 0xEE:
                        ReadAdobe(start, end);
                        break;
                    case 0xDA:
                        position = end;
                        ReadScan(start);
                        continue;
                    default:
                        if (IsFrame(marker)) throw new TextureError("Arithmetic-coded, lossless and hierarchical JPEG files are not supported.");
                        break;
                }
                position = end;
            }
            if (!frameSeen) throw new TextureError("JPEG file has no frame header.");
            return Output();
        }

        private int Word(int at) => data[at] << 8 | data[at + 1];

        private void ReadQuantization(int at, int end)
        {
            while (at < end)
            {
                var wide = data[at] >> 4 != 0;
                var slot = data[at] & 3;
                at++;
                var table = new ushort[64];
                for (var i = 0; i < 64; i++)
                {
                    table[ZigZag[i]] = (ushort)(wide ? Word(at) : data[at]);
                    at += wide ? 2 : 1;
                }
                quantization[slot] = table;
            }
        }

        private void ReadHuffman(int at, int end)
        {
            while (at < end)
            {
                var classAndSlot = data[at];
                var counts = data.AsSpan(at + 1, 16);
                var total = 0;
                foreach (var count in counts) total += count;
                var table = new Huffman(counts, data.AsSpan(at + 17, total).ToArray());
                if (classAndSlot >> 4 == 0) dcTables[classAndSlot & 3] = table;
                else acTables[classAndSlot & 3] = table;
                at += 17 + total;
            }
        }

        private void ReadAdobe(int at, int end)
        {
            if (end - at >= 12 && data.AsSpan(at, 5).SequenceEqual("Adobe"u8)) adobeTransform = data[at + 11];
        }

        private void ReadFrame(int at, bool isProgressive)
        {
            if (frameSeen) throw new TextureError("JPEG file has more than one frame.");
            if (data[at] != 8) throw new TextureError($"{data[at]}-bit JPEG files are not supported.");
            height = Word(at + 1);
            width = Word(at + 3);
            if (width == 0 || height == 0) throw new TextureError("JPEG files that defer their height to a DNL marker are not supported.");
            var count = data[at + 5];
            for (var i = 0; i < count; i++)
            {
                var entry = at + 6 + i * 3;
                var h = data[entry + 1] >> 4;
                var v = data[entry + 1] & 15;
                if (h is < 1 or > 4 || v is < 1 or > 4) throw new TextureError("JPEG component has an invalid sampling factor.");
                components.Add(new Component(data[entry], h, v, data[entry + 2] & 3));
            }
            maxH = components.Max(component => component.H);
            maxV = components.Max(component => component.V);
            mcusPerLine = (width + 8 * maxH - 1) / (8 * maxH);
            mcusPerColumn = (height + 8 * maxV - 1) / (8 * maxV);
            foreach (var component in components)
            {
                component.Width = (width * component.H + maxH - 1) / maxH;
                component.Height = (height * component.V + maxV - 1) / maxV;
                component.BlocksPerLine = (component.Width + 7) / 8;
                component.BlocksPerColumn = (component.Height + 7) / 8;
                component.Stride = mcusPerLine * component.H;
                component.Rows = mcusPerColumn * component.V;
                component.Coefficients = new short[checked(component.Stride * component.Rows * 64)];
            }
            progressive = isProgressive;
            frameSeen = true;
        }

        private void ReadScan(int at)
        {
            if (!frameSeen) throw new TextureError("JPEG scan comes before the frame header.");
            var count = data[at];
            var scan = new Component[count];
            for (var i = 0; i < count; i++)
            {
                var id = data[at + 1 + i * 2];
                var tables = data[at + 2 + i * 2];
                var component = components.Find(candidate => candidate.Id == id) ?? throw new TextureError("JPEG scan names an unknown component.");
                component.Dc = dcTables[tables >> 4 & 3];
                component.Ac = acTables[tables & 3];
                scan[i] = component;
            }
            var parameters = at + 1 + count * 2;
            scanStart = data[parameters];
            scanEnd = data[parameters + 1];
            approxHigh = data[parameters + 2] >> 4;
            approxLow = data[parameters + 2] & 15;
            if (!progressive)
            {
                scanStart = 0;
                scanEnd = 63;
            }
            if (scanEnd > 63 || scanStart > scanEnd) throw Corrupt();
            DecodeScan(scan);
        }

        private void DecodeScan(Component[] scan)
        {
            ResetEntropy(scan);
            var single = scan.Length == 1;
            var total = single ? scan[0].BlocksPerLine * scan[0].BlocksPerColumn : mcusPerLine * mcusPerColumn;
            var mcu = 0;
            while (mcu < total)
            {
                var batch = restartInterval > 0 ? Math.Min(restartInterval, total - mcu) : total - mcu;
                for (var i = 0; i < batch; i++, mcu++)
                {
                    if (single)
                    {
                        var component = scan[0];
                        DecodeBlock(component, mcu / component.BlocksPerLine, mcu % component.BlocksPerLine);
                        continue;
                    }
                    var row = mcu / mcusPerLine;
                    var column = mcu % mcusPerLine;
                    foreach (var component in scan)
                    {
                        for (var v = 0; v < component.V; v++)
                        {
                            for (var h = 0; h < component.H; h++) DecodeBlock(component, row * component.V + v, column * component.H + h);
                        }
                    }
                }
                if (mcu >= total || !SkipRestartMarker()) break;
                ResetEntropy(scan);
            }
        }

        private void ResetEntropy(Component[] scan)
        {
            buffer = 0;
            bitCount = 0;
            hitMarker = false;
            eobrun = 0;
            refineState = 0;
            foreach (var component in scan) component.Prediction = 0;
        }

        /// <summary>Moves past the next restart marker, or stops at any other marker and reports that the scan ended early.</summary>
        private bool SkipRestartMarker()
        {
            while (position + 1 < data.Length)
            {
                if (data[position] == 0xFF)
                {
                    int next = data[position + 1];
                    if (next is >= 0xD0 and <= 0xD7)
                    {
                        position += 2;
                        return true;
                    }
                    if (next is not (0x00 or 0xFF)) return false;
                }
                position++;
            }
            return false;
        }

        private void DecodeBlock(Component component, int row, int column)
        {
            var offset = (row * component.Stride + column) * 64;
            if (!progressive) DecodeBaseline(component, offset);
            else if (scanStart == 0)
            {
                if (approxHigh == 0) DecodeDcFirst(component, offset);
                else DecodeDcRefine(component, offset);
            }
            else if (approxHigh == 0) DecodeAcFirst(component, offset);
            else DecodeAcRefine(component, offset);
        }

        private void Fill()
        {
            while (bitCount <= 24)
            {
                var next = 0;
                if (!hitMarker && position < data.Length)
                {
                    next = data[position];
                    if (next == 0xFF)
                    {
                        var follow = position + 1 < data.Length ? data[position + 1] : 0xD9;
                        if (follow == 0) position += 2;
                        else
                        {
                            hitMarker = true;
                            next = 0;
                        }
                    }
                    else position++;
                }
                buffer = buffer << 8 | (uint)next;
                bitCount += 8;
            }
        }

        private int ReadBits(int count)
        {
            if (count == 0) return 0;
            Fill();
            bitCount -= count;
            return (int)(buffer >> bitCount & ((1u << count) - 1));
        }

        private int DecodeSymbol(Huffman? table)
        {
            if (table is null) throw new TextureError("JPEG scan uses an undefined Huffman table.");
            Fill();
            var look = (int)(buffer >> (bitCount - 9) & 0x1FF);
            var length = table.LookLength[look];
            if (length > 0)
            {
                bitCount -= length;
                return table.LookValue[look];
            }
            bitCount -= 9;
            var code = look;
            for (var size = 10; size <= 16; size++)
            {
                code = code << 1 | ReadBits(1);
                if (code <= table.MaxCode[size]) return table.Values[code + table.Offset[size]];
            }
            throw Corrupt();
        }

        private int ReceiveExtend(int bits) => bits == 0 ? 0 : Extend(ReadBits(bits), bits);

        private void DecodeBaseline(Component component, int offset)
        {
            component.Prediction += ReceiveExtend(DecodeSymbol(component.Dc));
            component.Coefficients[offset] = (short)component.Prediction;
            for (var k = 1; k < 64;)
            {
                var symbol = DecodeSymbol(component.Ac);
                var size = symbol & 15;
                var run = symbol >> 4;
                if (size == 0)
                {
                    if (run < 15) break;
                    k += 16;
                    continue;
                }
                k += run;
                if (k > 63) throw Corrupt();
                component.Coefficients[offset + ZigZag[k]] = (short)ReceiveExtend(size);
                k++;
            }
        }

        private void DecodeDcFirst(Component component, int offset)
        {
            component.Prediction += ReceiveExtend(DecodeSymbol(component.Dc)) * (1 << approxLow);
            component.Coefficients[offset] = (short)component.Prediction;
        }

        private void DecodeDcRefine(Component component, int offset)
        {
            if (ReadBits(1) != 0) component.Coefficients[offset] = unchecked((short)((ushort)component.Coefficients[offset] | 1 << approxLow));
        }

        private void DecodeAcFirst(Component component, int offset)
        {
            if (eobrun > 0)
            {
                eobrun--;
                return;
            }
            for (var k = scanStart; k <= scanEnd;)
            {
                var symbol = DecodeSymbol(component.Ac);
                var size = symbol & 15;
                var run = symbol >> 4;
                if (size == 0)
                {
                    if (run < 15)
                    {
                        eobrun = ReadBits(run) + (1 << run) - 1;
                        break;
                    }
                    k += 16;
                    continue;
                }
                k += run;
                if (k > 63) throw Corrupt();
                component.Coefficients[offset + ZigZag[k]] = (short)(ReceiveExtend(size) * (1 << approxLow));
                k++;
            }
        }

        /// <summary>Refines AC coefficients by one bit, as a state machine whose zero-run and end-of-band states carry between blocks.</summary>
        /// <remarks>States: 0 reads the next symbol, 1 skips a run of zero coefficients, 2 skips a run and then places a new coefficient,
        /// 3 places the new coefficient at the next zero, and 4 only refines the remaining non-zero coefficients of an end-of-band run.</remarks>
        private void DecodeAcRefine(Component component, int offset)
        {
            var run = 0;
            var k = scanStart;
            while (k <= scanEnd)
            {
                var at = offset + ZigZag[k];
                var coefficient = component.Coefficients[at];
                var sign = coefficient < 0 ? -1 : 1;
                switch (refineState)
                {
                    case 0:
                    {
                        var symbol = DecodeSymbol(component.Ac);
                        var size = symbol & 15;
                        run = symbol >> 4;
                        if (size == 0)
                        {
                            if (run < 15)
                            {
                                eobrun = ReadBits(run) + (1 << run);
                                refineState = 4;
                            }
                            else
                            {
                                run = 16;
                                refineState = 1;
                            }
                        }
                        else
                        {
                            if (size != 1) throw Corrupt();
                            refineValue = ReceiveExtend(1);
                            refineState = run != 0 ? 2 : 3;
                        }
                        continue;
                    }
                    case 1:
                    case 2:
                        if (coefficient != 0) component.Coefficients[at] = (short)(coefficient + sign * (ReadBits(1) << approxLow));
                        else if (--run == 0) refineState = refineState == 2 ? 3 : 0;
                        break;
                    case 3:
                        if (coefficient != 0) component.Coefficients[at] = (short)(coefficient + sign * (ReadBits(1) << approxLow));
                        else
                        {
                            component.Coefficients[at] = (short)(refineValue * (1 << approxLow));
                            refineState = 0;
                        }
                        break;
                    case 4:
                        if (coefficient != 0) component.Coefficients[at] = (short)(coefficient + sign * (ReadBits(1) << approxLow));
                        break;
                }
                k++;
            }
            if (refineState == 4 && --eobrun == 0) refineState = 0;
        }

        private SourceImage Output()
        {
            var planes = components.Select(component => Upsample(component, Reconstruct(component))).ToArray();
            var pixelCount = width * height;
            if (planes.Length == 1) return new SourceImage("L", width, height, planes[0]);
            if (planes.Length is not (3 or 4)) throw new TextureError($"JPEG files with {planes.Length} components are not supported.");
            var rgb = new byte[pixelCount * 3];
            if (planes.Length == 3)
            {
                var isRgb = adobeTransform == 0 || adobeTransform < 0 && components[0].Id == 'R' && components[1].Id == 'G' && components[2].Id == 'B';
                for (var i = 0; i < pixelCount; i++)
                {
                    if (isRgb)
                    {
                        rgb[i * 3] = planes[0][i];
                        rgb[i * 3 + 1] = planes[1][i];
                        rgb[i * 3 + 2] = planes[2][i];
                    }
                    else YccToRgb(planes[0][i], planes[1][i], planes[2][i], rgb.AsSpan(i * 3, 3));
                }
                return new SourceImage("RGB", width, height, rgb);
            }
            Span<byte> ink = stackalloc byte[3];
            for (var i = 0; i < pixelCount; i++)
            {
                var black = planes[3][i];
                if (adobeTransform == 2)
                {
                    YccToRgb(planes[0][i], planes[1][i], planes[2][i], ink);
                    for (var channel = 0; channel < 3; channel++) rgb[i * 3 + channel] = Multiply(255 - ink[channel], black);
                }
                else
                {
                    for (var channel = 0; channel < 3; channel++) rgb[i * 3 + channel] = Multiply(planes[channel][i], black);
                }
            }
            return new SourceImage("RGB", width, height, rgb);
        }

        private static byte Multiply(int a, int b) => (byte)((a * b + 127) / 255);

        private static void YccToRgb(int luma, int blue, int red, Span<byte> output)
        {
            var cb = blue - 128f;
            var cr = red - 128f;
            output[0] = ToByte(luma + 1.402f * cr);
            output[1] = ToByte(luma - 0.344136f * cb - 0.714136f * cr);
            output[2] = ToByte(luma + 1.772f * cb);
        }

        private static byte ToByte(float value) => (byte)Math.Clamp((int)MathF.Round(value), 0, 255);

        /// <summary>Dequantizes and inverse-transforms every block of a component into a plane of samples, one block row per task.</summary>
        private byte[] Reconstruct(Component component)
        {
            var table = quantization[component.Table] ?? throw new TextureError("JPEG component uses an undefined quantization table.");
            var planeWidth = component.Stride * 8;
            var plane = new byte[checked(planeWidth * component.Rows * 8)];
            Parallel.For(0, component.BlocksPerColumn, row =>
            {
                Span<float> block = stackalloc float[64];
                Span<float> rows = stackalloc float[64];
                for (var column = 0; column < component.BlocksPerLine; column++)
                {
                    var offset = (row * component.Stride + column) * 64;
                    for (var i = 0; i < 64; i++) block[i] = component.Coefficients[offset + i] * table[i];
                    InverseDct(block, rows);
                    for (var y = 0; y < 8; y++)
                    {
                        var target = (row * 8 + y) * planeWidth + column * 8;
                        for (var x = 0; x < 8; x++) plane[target + x] = ToByte(block[y * 8 + x] + 128f);
                    }
                }
            });
            return plane;
        }

        private static void InverseDct(Span<float> block, Span<float> rows)
        {
            for (var v = 0; v < 8; v++)
            {
                for (var x = 0; x < 8; x++)
                {
                    var sum = 0f;
                    for (var u = 0; u < 8; u++) sum += Basis[x * 8 + u] * block[v * 8 + u];
                    rows[v * 8 + x] = sum;
                }
            }
            for (var y = 0; y < 8; y++)
            {
                for (var x = 0; x < 8; x++)
                {
                    var sum = 0f;
                    for (var v = 0; v < 8; v++) sum += Basis[y * 8 + v] * rows[v * 8 + x];
                    block[y * 8 + x] = sum;
                }
            }
        }

        /// <summary>Brings a component plane to the full image size, sampling between sample centres when it was subsampled.</summary>
        private byte[] Upsample(Component component, byte[] plane)
        {
            var planeWidth = component.Stride * 8;
            var full = new byte[width * height];
            if (component.H == maxH && component.V == maxV)
            {
                for (var y = 0; y < height; y++) Array.Copy(plane, y * planeWidth, full, y * width, width);
                return full;
            }
            var scaleX = component.H / (double)maxH;
            var scaleY = component.V / (double)maxV;
            var lastX = component.Width - 1;
            var lastY = component.Height - 1;
            Parallel.For(0, height, y =>
            {
                var sourceY = Math.Clamp((y + 0.5) * scaleY - 0.5, 0.0, lastY);
                var top = (int)sourceY;
                var bottom = Math.Min(top + 1, lastY);
                var weightY = (float)(sourceY - top);
                for (var x = 0; x < width; x++)
                {
                    var sourceX = Math.Clamp((x + 0.5) * scaleX - 0.5, 0.0, lastX);
                    var left = (int)sourceX;
                    var right = Math.Min(left + 1, lastX);
                    var weightX = (float)(sourceX - left);
                    var upper = plane[top * planeWidth + left] + (plane[top * planeWidth + right] - plane[top * planeWidth + left]) * weightX;
                    var lower = plane[bottom * planeWidth + left] + (plane[bottom * planeWidth + right] - plane[bottom * planeWidth + left]) * weightX;
                    full[y * width + x] = ToByte(upper + (lower - upper) * weightY);
                }
            });
            return full;
        }
    }
}
