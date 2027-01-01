using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using JsonObject = System.Collections.Generic.Dictionary<string, object>;

namespace LiftoffPassthru
{
    internal readonly struct ArenaTileCoord : IEquatable<ArenaTileCoord>
    {
        internal readonly int X, Y, Zoom;
        internal ArenaTileCoord(int x, int y, int zoom = 16) { X = x; Y = y; Zoom = zoom; }
        internal string CacheFileName => $"z{Zoom}_{X}_{Y}.grpk";
        internal string ResourcePath => $"ArenaTiles/z{Zoom}_{X}_{Y}";
        public bool Equals(ArenaTileCoord other) => X == other.X && Y == other.Y && Zoom == other.Zoom;
        public override bool Equals(object obj) => obj is ArenaTileCoord other && Equals(other);
        public override int GetHashCode() => unchecked((X * 397 ^ Y) * 397 ^ Zoom);
    }

    // Only open elevation, canopy and OpenStreetMap data enter this cache.
    internal sealed class ArenaTileFetcher : IDisposable
    {
        private readonly SemaphoreSlim _slots = new SemaphoreSlim(2, 2);
        private readonly HashSet<ArenaTileCoord> _pending = new HashSet<ArenaTileCoord>();
        private readonly CancellationTokenSource _stop = new CancellationTokenSource();
        private readonly string _directory = Path.Combine(PlatformPaths.DataRoot(
            RuntimeInformation.IsOSPlatform(OSPlatform.OSX),
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)), "Cache", "ArenaTiles");

        internal bool PreferUsgs3DepInUs { get; set; }
        internal event Action<ArenaTileCoord, byte[], string> TileReady;
        internal string GetTileCachePath(int x, int y) => Path.Combine(_directory, new ArenaTileCoord(x, y).CacheFileName);

        public void Dispose()
        {
            _stop.Cancel();
            TileReady = null;
        }

        internal void RequestTile(ArenaTileCoord tile)
        {
            lock (_pending)
                if (_stop.IsCancellationRequested || ViewerBoot.IsQuitting || !_pending.Add(tile)) return;
            Task.Run(async () =>
            {
                byte[] data = null;
                string error = null;
                try
                {
                    await _slots.WaitAsync(_stop.Token).ConfigureAwait(false);
                    try
                    {
                        if (tile.Zoom != 16 || (uint)tile.X >= 65536 || (uint)tile.Y >= 65536)
                            throw new ArgumentOutOfRangeException(nameof(tile));
                        string path = GetTileCachePath(tile.X, tile.Y);
                        // The streamer requests a rebuild only after parsing the bundled and cached packs.
                        var builder = new Builder(tile, _stop.Token);
                        data = builder.Build(PreferUsgs3DepInUs, out bool cacheable);
                        if (cacheable) Save(path, data);
                    }
                    finally { _slots.Release(); }
                }
                catch (OperationCanceledException) { return; }
                catch (Exception ex) { error = ex.Message; }
                finally { lock (_pending) _pending.Remove(tile); }
                var ready = TileReady;
                if (ready == null || _stop.IsCancellationRequested || ViewerBoot.IsQuitting) return;
                foreach (Action<ArenaTileCoord, byte[], string> subscriber in ready.GetInvocationList())
                {
                    try { subscriber(tile, data, error); }
                    catch (Exception ex) { System.Diagnostics.Trace.TraceError("Arena tile subscriber failed: " + ex.Message); }
                }
            });
        }

        private bool CanWrite => !_stop.IsCancellationRequested && !ViewerBoot.IsQuitting && !UiTourRunner.SuppressDiskWrites;

        private void Save(string path, byte[] data)
        {
            if (!CanWrite) return;
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                Directory.CreateDirectory(_directory);
                try
                {
                    File.WriteAllBytes(temp, data);
                    if (!CanWrite) return;
                    if (File.Exists(path)) File.Replace(temp, path, null);
                    else File.Move(temp, path);
                }
                finally { File.Delete(temp); }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        private static void Check(bool valid)
        {
            if (!valid) throw new InvalidDataException("Invalid arena source data");
        }

        private static byte[] Inflate(byte[] zlib, int length)
        {
            Check(zlib.Length >= 6);
            using var stream = new DeflateStream(new MemoryStream(zlib, 2, zlib.Length - 6), CompressionMode.Decompress);
            byte[] raw = new byte[length];
            for (int n = 0; n < length;)
            {
                int read = stream.Read(raw, n, length - n);
                Check(read > 0);
                n += read;
            }
            Check(stream.ReadByte() == -1);
            return raw;
        }

        private static float[] TerrariumPng(byte[] png)
        {
            int Big(int i) => IPAddress.NetworkToHostOrder(BitConverter.ToInt32(png, i));
            Check(png.Length >= 33 && Big(0) == unchecked((int)0x89504e47) && Big(4) == 0x0d0a1a0a &&
                Big(12) == 0x49484452 && Big(16) == 256 && Big(20) == 256 && png[24] == 8 &&
                png[26] == 0 && png[27] == 0 && png[28] == 0);
            int channels = png[25] == 2 ? 3 : png[25] == 6 ? 4 : png[25] == 3 ? 1 : 0;
            Check(channels > 0);
            using var compressed = new MemoryStream();
            int palette = 0, colors = 0;
            for (int i = 8; i <= png.Length - 12;)
            {
                int n = Big(i), kind = Big(i + 4);
                Check(n >= 0 && n <= png.Length - i - 12);
                if (kind == 0x504c5445) { palette = i + 8; colors = n / 3; }
                if (kind == 0x49444154) compressed.Write(png, i + 8, n);
                if (kind == 0x49454e44) break;
                i += 12 + n;
            }
            int stride = channels * 256 + 1;
            byte[] raw = Inflate(compressed.ToArray(), stride * 256);
            float[] heights = new float[65536];
            for (int y = 0; y < 256; y++)
            {
                int start = y * stride, filter = raw[start];
                Check(filter <= 4);
                for (int i = start + 1; i < start + stride; i++)
                {
                    int a = i > start + channels ? raw[i - channels] : 0;
                    int b = y > 0 ? raw[i - stride] : 0;
                    int c = y > 0 && i > start + channels ? raw[i - stride - channels] : 0;
                    int pa = Math.Abs(b - c), pb = Math.Abs(a - c), pc = Math.Abs(a + b - 2 * c);
                    int paeth = pa <= pb && pa <= pc ? a : pb <= pc ? b : c;
                    raw[i] = unchecked((byte)(raw[i] + (filter == 0 ? 0 : filter == 1 ? a :
                        filter == 2 ? b : filter == 3 ? (a + b) / 2 : paeth)));
                }
                for (int x = 0; x < 256; x++)
                {
                    int i = start + 1 + x * channels;
                    byte[] rgb = raw;
                    if (channels == 1) { Check(raw[i] < colors); i = palette + 3 * raw[i]; rgb = png; }
                    heights[y * 256 + x] = rgb[i] * 256 + rgb[i + 1] + rgb[i + 2] / 256f - 32768;
                }
            }
            return heights;
        }

        private sealed class Builder
        {
            private const int N = 512, D = 129;
            private const double World = 2 * Math.PI * 6378137, Span = World / 65536;
            private readonly ArenaTileCoord _tile;
            private readonly CancellationToken _token;
            private readonly double _west, _north, _lat, _lon;
            private readonly float _size;
            private float[] _dem;
            private readonly float[] _chm = new float[N * N];

            private static double Latitude(double y) => Math.Atan(Math.Sinh(y / World * 2 * Math.PI)) * 180 / Math.PI;

            internal Builder(ArenaTileCoord tile, CancellationToken token)
            {
                _tile = tile;
                _token = token;
                _west = (tile.X - 32768) * Span;
                _north = (32768 - tile.Y) * Span;
                _lat = Latitude(_north - Span / 2);
                _lon = (_west + Span / 2) * 360 / World;
                double phi = _lat * Math.PI / 180, sin = Math.Sin(phi);
                _size = (float)(2 * 6378137 * Math.Cos(phi) * Math.Sin(Math.PI / 65536) /
                    Math.Sqrt(1 - .0066943799901413165 * sin * sin));
            }

            private byte[] Get(string url, long start = 0, int length = 0, int timeout = 18000)
            {
                _token.ThrowIfCancellationRequested();
                var request = (HttpWebRequest)WebRequest.Create(url);
                request.UserAgent = "LiftoffEarth-Arena/1.0";
                request.Timeout = request.ReadWriteTimeout = timeout;
                if (length > 0) request.AddRange(start, checked(start + length - 1));
                using var registration = _token.Register(request.Abort);
                using var response = (HttpWebResponse)request.GetResponse();
                if (length > 0)
                {
                    string prefix = FormattableString.Invariant($"bytes {start}-{start + length - 1}/");
                    Check(response.StatusCode == HttpStatusCode.PartialContent &&
                        response.Headers["Content-Range"]?.StartsWith(prefix, StringComparison.Ordinal) == true);
                }
                using var source = response.GetResponseStream();
                using var data = new MemoryStream();
                byte[] buffer = new byte[32768];
                int count;
                while ((count = source.Read(buffer, 0, buffer.Length)) > 0)
                {
                    Check(data.Length + count <= (length > 0 ? length : 16 << 20));
                    data.Write(buffer, 0, count);
                }
                Check(length == 0 || data.Length == length);
                return data.ToArray();
            }

            private float[] Terrarium(int zoom)
            {
                var images = new Dictionary<(int, int), float[]>();
                int world = 256 << zoom;
                float Pixel(int x, int y)
                {
                    x = (x + world) % world;
                    y = Math.Max(0, Math.Min(world - 1, y));
                    var key = (x / 256, y / 256);
                    if (!images.TryGetValue(key, out var pixels))
                    {
                        string url = $"https://s3.amazonaws.com/elevation-tiles-prod/terrarium/{zoom}/{key.Item1}/{key.Item2}.png";
                        images.Add(key, pixels = TerrariumPng(Get(url)));
                    }
                    return pixels[(y % 256) * 256 + x % 256];
                }
                var dem = new float[D * D];
                double scale = world / 65536.0;
                Func<int, int, float> sample = Pixel;
                for (int y = 0; y < D; y++)
                for (int x = 0; x < D; x++)
                    dem[y * D + x] = Bilinear(sample, (_tile.X + x / 128.0) * scale - .5,
                        (_tile.Y + 1 - y / 128.0) * scale - .5);
                return dem;
            }

            private static float Bilinear(Func<int, int, float> pixel, double x, double y)
            {
                int i = (int)Math.Floor(x), j = (int)Math.Floor(y);
                x -= i; y -= j;
                return (float)((1 - y) * ((1 - x) * pixel(i, j) + x * pixel(i + 1, j)) +
                    y * ((1 - x) * pixel(i, j + 1) + x * pixel(i + 1, j + 1)));
            }

            private float[] Elevation(bool preferUsgs)
            {
                if (preferUsgs && _lat >= 18 && _lat <= 72 && _lon >= -180 && _lon <= -65)
                {
                    try
                    {
                        double pad = Span / 256;
                        string bbox = FormattableString.Invariant($"{_west-pad},{_north-Span-pad},{_west+Span+pad},{_north+pad}");
                        byte[] bytes = Get("https://elevation.nationalmap.gov/arcgis/rest/services/3DEPElevation/ImageServer/exportImage?bbox=" +
                            bbox + "&bboxSR=3857&imageSR=3857&size=129,129&format=tiff&pixelType=F32&compression=LZ77&noData=-9999&interpolation=RSP_BilinearInterpolation&f=image", timeout: 3500);
                        return new Tiff((offset, length) =>
                        {
                            byte[] slice = new byte[length];
                            Buffer.BlockCopy(bytes, checked((int)offset), slice, 0, length);
                            return slice;
                        }).Elevation();
                    }
                    catch (Exception) { _token.ThrowIfCancellationRequested(); }
                }
                try { return Terrarium(15); }
                catch (WebException ex) when ((ex.Response as HttpWebResponse)?.StatusCode == HttpStatusCode.NotFound)
                {
                    ex.Response.Dispose();
                    return Terrarium(14);
                }
            }

            // Little-endian TIFF and BigTIFF. Keep offset/count arrays remote until the row window is known.
            private sealed class Tiff
            {
                private readonly Func<long, int, byte[]> _read;
                private readonly Dictionary<int, (int type, long count, int index)> _tags =
                    new Dictionary<int, (int, long, int)>();
                private readonly byte[] _entries;
                private readonly int _ptr, _width, _height, _compression, _predictor;

                private static long Value(byte[] b, int i, int width) => width == 8 ? BitConverter.ToInt64(b, i) :
                    width == 4 ? BitConverter.ToUInt32(b, i) : width == 2 ? BitConverter.ToUInt16(b, i) : b[i];

                internal Tiff(Func<long, int, byte[]> read)
                {
                    _read = read;
                    byte[] h = read(0, 16);
                    int magic = BitConverter.ToUInt16(h, 2);
                    Check(h[0] == 'I' && h[1] == 'I' && (magic == 42 || magic == 43 && Value(h, 4, 4) == 8));
                    _ptr = magic == 42 ? 4 : 8;
                    long offset = Value(h, _ptr, _ptr);
                    int prefix = magic == 42 ? 2 : 8, stride = 4 + 2 * _ptr;
                    long count = Value(read(offset, prefix), 0, prefix);
                    Check(count > 0 && count <= 4096);
                    _entries = read(checked(offset + prefix), stride * (int)count);
                    for (int i = 0; i < _entries.Length; i += stride)
                        _tags[BitConverter.ToUInt16(_entries, i)] = (BitConverter.ToUInt16(_entries, i + 2),
                            Value(_entries, i + 4, _ptr), i + 4 + _ptr);
                    _width = Scalar(256); _height = Scalar(257);
                    _compression = Scalar(259, 1); _predictor = Scalar(317, 1);
                    Check(_width > 0 && _height > 0 && _width <= 65536 && _height <= 65536 && Scalar(277, 1) == 1 &&
                        (_compression == 1 || _compression == 8 || _compression == 32946));
                }

                private byte[] Slice(int tag, int start, int count, out int width)
                {
                    var t = _tags[tag];
                    width = t.type == 1 ? 1 : t.type == 3 ? 2 : t.type == 4 ? 4 :
                        t.type == 12 || t.type == 16 ? 8 : 0;
                    Check(width > 0 && start >= 0 && count > 0 && start + (long)count <= t.count && count <= 65536);
                    if (t.count > _ptr / width)
                        return _read(checked(Value(_entries, t.index, _ptr) + start * (long)width), count * width);
                    var result = new byte[count * width];
                    Buffer.BlockCopy(_entries, t.index + start * width, result, 0, result.Length);
                    return result;
                }

                private long[] Values(int tag, int start, int count)
                {
                    byte[] b = Slice(tag, start, count, out int width);
                    var values = new long[count];
                    for (int i = 0; i < count; i++) values[i] = Value(b, i * width, width);
                    return values;
                }

                private int Scalar(int tag, int fallback = 0) => _tags.ContainsKey(tag) ?
                    checked((int)Values(tag, 0, 1)[0]) : fallback;

                private byte[] Block(byte[] b, int expected)
                {
                    if (_compression != 1) b = Inflate(b, expected);
                    Check(b.Length == expected);
                    return b;
                }

                internal float[] Elevation()
                {
                    Check(_width == D && _height == D && Scalar(258) == 32 && Scalar(339) == 3 && _predictor >= 1 && _predictor <= 3);
                    var dem = new float[D * D];
                    bool tiled = _tags.ContainsKey(324);
                    int w = tiled ? Scalar(322) : D, h = tiled ? Scalar(323) : Math.Min(D, Scalar(278, D));
                    Check(w > 0 && h > 0 && w <= 1024 && h <= 1024);
                    int block = 0;
                    for (int y = 0; y < D; y += h)
                    for (int x = 0; x < D; x += w, block++)
                    {
                        long offset = Values(tiled ? 324 : 273, block, 1)[0];
                        long count = Values(tiled ? 325 : 279, block, 1)[0];
                        Check(count > 0 && count <= 8 << 20);
                        byte[] b = Block(_read(offset, (int)count), w * (tiled ? h : Math.Min(h, D - y)) * 4);
                        if (_predictor == 3)
                        {
                            // TIFF floating-point prediction stores most-significant byte planes first.
                            var row = new byte[w * 4];
                            for (int at = 0; at < b.Length; at += row.Length)
                            {
                                row[0] = b[at];
                                for (int i = 1; i < row.Length; i++) row[i] = unchecked((byte)(b[at + i] + row[i - 1]));
                                for (int i = 0; i < row.Length; i++) b[at + i] = row[(3 - i % 4) * w + i / 4];
                            }
                        }
                        else if (_predictor == 2)
                        {
                            var words = new uint[b.Length / 4];
                            Buffer.BlockCopy(b, 0, words, 0, b.Length);
                            for (int i = 1; i < words.Length; i++)
                                if (i % w != 0) words[i] = unchecked(words[i] + words[i - 1]);
                            Buffer.BlockCopy(words, 0, b, 0, b.Length);
                        }
                        for (int j = 0; j < h && y + j < D; j++)
                        for (int i = 0; i < w && x + i < D; i++)
                        {
                            float value = BitConverter.ToSingle(b, 4 * (j * w + i));
                            Check(value > -9999 && value < 10000);
                            dem[(D - 1 - y - j) * D + x + i] = value;
                        }
                    }
                    return dem;
                }

                internal void Canopy(double west, double north, float[] result)
                {
                    Check(Scalar(258) == 8 && Scalar(278) == 1 && Scalar(339, 1) == 1 && (_predictor == 1 || _predictor == 2));
                    byte[] scale = Slice(33550, 0, 2, out int sw), tie = Slice(33922, 0, 6, out int tw);
                    double dx = BitConverter.ToDouble(scale, 0), dy = BitConverter.ToDouble(scale, 8);
                    Check(sw == 8 && tw == 8 && dx > 0 && dy > 0);
                    double left = (west - BitConverter.ToDouble(tie, 24)) / dx + BitConverter.ToDouble(tie, 0) - .5;
                    double top = (BitConverter.ToDouble(tie, 32) - north) / dy + BitConverter.ToDouble(tie, 8) - .5;
                    if (_tags.TryGetValue(34735, out var keys))
                    {
                        long[] geo = Values(34735, 0, checked((int)keys.count));
                        for (int i = 4; i + 3 < geo.Length; i += 4)
                            if (geo[i] == 1025 && geo[i + 1] == 0 && geo[i + 3] == 2) { left += .5; top += .5; }
                    }
                    int x0 = Math.Max(0, (int)Math.Floor(left)), x1 = Math.Min(_width, (int)Math.Ceiling(left + Span / dx) + 1);
                    int y0 = Math.Max(0, (int)Math.Floor(top)), y1 = Math.Min(_height, (int)Math.Ceiling(top + Span / dy) + 1);
                    if (x1 <= x0 || y1 <= y0) return;
                    Check((long)(y1 - y0) * _width <= 96 << 20);
                    long[] offsets = Values(273, y0, y1 - y0), sizes = Values(279, y0, y1 - y0);
                    byte[][] rows = new byte[y1 - y0][];
                    for (int r = 0; r < rows.Length;)
                    {
                        long begin = offsets[r], end = checked(begin + sizes[r]);
                        Check(begin >= 0 && sizes[r] > 0 && sizes[r] <= 4 << 20);
                        int stop = r + 1;
                        while (stop < rows.Length && offsets[stop] >= end && offsets[stop] - end <= 65536 &&
                            sizes[stop] > 0 && checked(offsets[stop] + sizes[stop]) - begin <= 4 << 20)
                        {
                            end = offsets[stop] + sizes[stop];
                            stop++;
                        }
                        byte[] chunk = _read(begin, (int)(end - begin));
                        for (; r < stop; r++)
                        {
                            var strip = new byte[(int)sizes[r]];
                            Buffer.BlockCopy(chunk, (int)(offsets[r] - begin), strip, 0, strip.Length);
                            byte[] row = Block(strip, _width);
                            if (_predictor == 2)
                                for (int i = 1; i < x1; i++) row[i] = unchecked((byte)(row[i] + row[i - 1]));
                            rows[r] = new byte[x1 - x0];
                            Buffer.BlockCopy(row, x0, rows[r], 0, x1 - x0);
                        }
                    }
                    float Pixel(int x, int y)
                    {
                        if (x < x0 || x >= x1 || y < y0 || y >= y1) return 0;
                        byte b = rows[y - y0][x - x0];
                        return b == 255 ? 0 : b;
                    }
                    Func<int, int, float> sample = Pixel;
                    for (int y = 0; y < N; y++)
                    for (int x = 0; x < N; x++)
                        result[y * N + x] += Bilinear(sample, left + x * Span / (N - 1) / dx,
                            top + (N - 1 - y) * Span / (N - 1) / dy);
                }
            }

            private void Canopy()
            {
                // Include the neighbouring z9 image when interpolation straddles a quadkey boundary.
                for (int y = Math.Max(0, (_tile.Y - 1) >> 7); y <= Math.Min(511, (_tile.Y + 1) >> 7); y++)
                for (int x = (_tile.X - 1) >> 7; x <= (_tile.X + 1) >> 7; x++)
                {
                    string key = "";
                    for (int i = 8; i >= 0; i--) key += ((x >> i) & 1) + 2 * ((y >> i) & 1);
                    string url = "https://dataforgood-fb-data.s3.amazonaws.com/forests/v1/alsgedi_global_v6_float/chm/" + key + ".tif";
                    double shift = x < 0 ? World : x >= 512 ? -World : 0;
                    try { new Tiff((offset, length) => Get(url, offset, length)).Canopy(_west + shift, _north, _chm); }
                    catch (WebException ex) when ((ex.Response as HttpWebResponse)?.StatusCode == HttpStatusCode.NotFound)
                    {
                        ex.Response.Dispose();
                    }
                }
            }

            private sealed class MiniJson
            {
                private readonly string _text;
                private int _i;
                internal MiniJson(byte[] bytes) { _text = Encoding.UTF8.GetString(bytes); }
                private char Next()
                {
                    while (char.IsWhiteSpace(_text[_i])) _i++;
                    return _text[_i++];
                }

                private string Quoted()
                {
                    var s = new StringBuilder();
                    for (char c; (c = _text[_i++]) != '"';)
                    {
                        if (c == '\\')
                        {
                            c = _text[_i++];
                            if (c == 'u')
                            {
                                c = (char)Convert.ToInt32(_text.Substring(_i, 4), 16);
                                _i += 4;
                            }
                            else
                            {
                                int k = "\"\\/bfnrt".IndexOf(c);
                                Check(k >= 0);
                                c = "\"\\/\b\f\n\r\t"[k];
                            }
                        }
                        s.Append(c);
                    }
                    return s.ToString();
                }

                internal object Read(int depth = 0)
                {
                    Check(depth < 32);
                    char c = Next();
                    if (c == '"') return Quoted();
                    if (c == '{')
                    {
                        var map = new JsonObject();
                        c = Next();
                        if (c == '}') return map;
                        while (true)
                        {
                            Check(c == '"');
                            string key = Quoted();
                            Check(Next() == ':');
                            map[key] = Read(depth + 1);
                            c = Next();
                            if (c == '}') return map;
                            Check(c == ',');
                            c = Next();
                        }
                    }
                    if (c == '[')
                    {
                        var list = new List<object>();
                        if (Next() == ']') return list;
                        _i--;
                        do { list.Add(Read(depth + 1)); } while ((c = Next()) == ',');
                        Check(c == ']');
                        return list;
                    }
                    int start = _i - 1;
                    while (_i < _text.Length && ",]} \t\r\n".IndexOf(_text[_i]) < 0) _i++;
                    return _text.Substring(start, _i - start);
                }
            }

            private List<object> Osm()
            {
                double margin = Span * 25 / _size;
                double Longitude(double x) => Math.IEEERemainder(x * 360 / World, 360);
                string bbox = FormattableString.Invariant($"({Latitude(_north-Span-margin)},{Longitude(_west-margin)},{Latitude(_north+margin)},{Longitude(_west+Span+margin)})");
                string query = "[out:json][timeout:15];(";
                foreach (string filter in new[] { "way[highway]", "way[building]", "way[\"building:part\"]",
                    "way[railway]", "way[bridge]", "way[waterway]", "way[natural~\"^(water|grassland)$\"]",
                    "way[landuse~\"^(reservoir|grass|meadow)$\"]", "way[leisure~\"^(pitch|park|garden)$\"]",
                    "node[natural=tree]", "node[highway~\"^(crossing|traffic_signals)$\"]" })
                {
                    query += filter + bbox + ";";
                    if (filter.StartsWith("way[", StringComparison.Ordinal))
                        query += "relation[type=multipolygon]" + filter.Substring(3) + bbox + ";";
                }
                query += ");out geom;";
                foreach (string host in new[] { "overpass-api.de", "overpass.kumi.systems" })
                {
                    try
                    {
                        var json = new MiniJson(Get("https://" + host + "/api/interpreter?data=" + Uri.EscapeDataString(query), timeout: 18000));
                        var root = (JsonObject)json.Read();
                        if (!root.ContainsKey("remark") && root["elements"] is List<object> elements) return elements;
                    }
                    catch (Exception) { _token.ThrowIfCancellationRequested(); }
                }
                return null;
            }

            private readonly struct Point
            {
                internal readonly double X, Y;
                internal Point(double x, double y) { X = x; Y = y; }
                internal Point To(Point b, double t) => new Point(X + (b.X - X) * t, Y + (b.Y - Y) * t);
                internal double Distance(Point b) => Math.Sqrt((X - b.X) * (X - b.X) + (Y - b.Y) * (Y - b.Y));
                internal void Write(BinaryWriter w) { w.Write((float)X); w.Write((float)Y); }
            }

            private readonly byte[] _mask = new byte[N * N * 4], _arena = new byte[N * N * 4], _extra = new byte[N * N * 4];
            private readonly bool[] _edge = new bool[N * N], _park = new bool[N * N], _blocked = new bool[N * N];
            private readonly List<(List<Point> path, float height, float bottom, ushort seed)> _buildings =
                new List<(List<Point>, float, float, ushort)>();
            private readonly List<(List<Point> path, byte kind, byte lanes, byte flags, byte surface, float width, float sidewalk)> _roads =
                new List<(List<Point>, byte, byte, byte, byte, float, float)>();
            private readonly List<(Point p, byte kind)> _crossings = new List<(Point, byte)>();
            private readonly Dictionary<int, JsonObject> _nodes = new Dictionary<int, JsonObject>();
            private readonly List<int> _trees = new List<int>(), _shrubs = new List<int>(), _anchors = new List<int>();
            private static readonly string[] Highways = "other motorway trunk primary secondary tertiary unclassified residential service living_street pedestrian footway path cycleway track steps bridleway".Split(' ');
            private static readonly string[] Surfaces = "unknown asphalt concrete paving_stones gravel dirt grass".Split(' ');
            private static readonly string[] Leaves = "unknown broadleaved needleleaved mixed palm".Split(' ');
            private static byte Code(string[] names, string name) => (byte)Math.Max(0, Array.IndexOf(names, name));
            private static string Tag(JsonObject tags, string key) => tags.TryGetValue(key, out object value) ? value as string : null;
            private static double Number(string text, double fallback = 0) =>
                double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double n) &&
                n > -100000 && n < 100000 ? n : fallback;
            private static byte Byte(double value) => (byte)Math.Max(0, Math.Min(255, Math.Round(value)));
            private double Step => _size / (N - 1.0);
            private double Grid(double coordinate) => (coordinate + _size / 2) / Step;
            private int Index(double coordinate) => Math.Max(0, Math.Min(N - 1, (int)Math.Round(Grid(coordinate))));
            private double Local(int i) => i * Step - _size / 2;
            private Point Project(JsonObject node)
            {
                double lat = Number(Tag(node, "lat"), double.NaN), lon = Number(Tag(node, "lon"), double.NaN);
                Check(Math.Abs(lat) < 90 && Math.Abs(lon) <= 180);
                double mx = (_lon + Math.IEEERemainder(lon - _lon, 360)) * World / 360, my = Math.Log(Math.Tan((90 + lat) * Math.PI / 360)) * World / (2 * Math.PI);
                return new Point(((mx - _west) / Span - .5) * _size, ((my - _north) / Span + .5) * _size);
            }

            private double Edge(Point p, int edge) => _size / 2 + (edge == 0 ? p.X : edge == 1 ? -p.X : edge == 2 ? p.Y : -p.Y);

            private List<Point> ClipRing(List<Point> path)
            {
                for (int edge = 0; edge < 4 && path.Count > 0; edge++)
                {
                    var clipped = new List<Point>();
                    Point a = path[path.Count - 1];
                    foreach (Point b in path)
                    {
                        double da = Edge(a, edge), db = Edge(b, edge);
                        if ((da < 0) != (db < 0)) clipped.Add(a.To(b, da / (da - db)));
                        if (db >= 0) clipped.Add(b);
                        a = b;
                    }
                    path = clipped;
                }
                return path;
            }

            private bool ClipLine(ref Point a, ref Point b)
            {
                for (int edge = 0; edge < 4; edge++)
                {
                    double da = Edge(a, edge), db = Edge(b, edge);
                    if (da < 0 && db < 0) return false;
                    if (da < 0) a = a.To(b, da / (da - db));
                    else if (db < 0) b = a.To(b, da / (da - db));
                }
                return a.Distance(b) > .01;
            }

            private void Building(List<Point> path, float height, ushort seed)
            {
                var ring = ClipRing(path);
                if (ring.Count < 3 || ring.Count > 65535) return;
                double area = 0;
                float bottom = float.MaxValue;
                Point a = ring[ring.Count - 1];
                foreach (var b in ring)
                {
                    area += a.X * b.Y - b.X * a.Y;
                    int x = (int)Math.Round((b.X / _size + .5) * (D - 1));
                    int y = (int)Math.Round((b.Y / _size + .5) * (D - 1));
                    bottom = Math.Min(bottom, _dem[y * D + x]);
                    a = b;
                }
                if (Math.Abs(area) < .1) return;
                if (area < 0) ring.Reverse();
                _buildings.Add((ring, height, bottom - 1.5f, seed));
            }

            // Fill outer rings and holes together. Only real OSM edges can seed both distance transforms.
            private void Polygon(List<List<Point>> rings, int outer, bool building, bool water, bool pitch, float height, ushort seed)
            {
                var rows = new List<double>[N];
                for (int k = 0; k < rings.Count; k++)
                {
                    var ring = rings[k];
                    if (building && k < outer) Building(ring, height, seed);
                    Point a = ring[ring.Count - 1];
                    foreach (var b in ring)
                    {
                        int first = Index(Math.Min(a.Y, b.Y)), last = Index(Math.Max(a.Y, b.Y));
                        for (int j = first; j <= last; j++)
                        {
                            double y = Local(j);
                            double gx = Grid(a.Y == b.Y ? a.X : a.To(b, (y - a.Y) / (b.Y - a.Y)).X);
                            if (y >= Math.Min(a.Y, b.Y) && y < Math.Max(a.Y, b.Y))
                                (rows[j] ??= new List<double>()).Add(gx);
                            if (!building || a.Distance(b) == 0) continue;
                            int left = Index(Math.Min(a.X, b.X)), right = Index(Math.Max(a.X, b.X));
                            if (a.Y != b.Y)
                            {
                                double pad = .00001 * a.Distance(b) / Math.Abs(a.Y - b.Y) / Step;
                                left = Math.Max(left, (int)Math.Ceiling(gx - pad));
                                right = Math.Min(right, (int)Math.Floor(gx + pad));
                            }
                            for (int x = left; x <= right; x++)
                                if (SegmentDistance(new Point(Local(x), y), a, b) <= .00001) _edge[j * N + x] = true;
                        }
                        a = b;
                    }
                }
                for (int y = 0; y < N; y++)
                {
                    var row = rows[y];
                    if (row == null) continue;
                    row.Sort();
                    for (int k = 1; k < row.Count; k += 2)
                    for (int x = Math.Max(0, (int)Math.Ceiling(row[k - 1])); x < N && x < row[k]; x++)
                    {
                        int i = y * N + x;
                        if (building)
                        {
                            _extra[4 * i + 1] = Math.Max(_extra[4 * i + 1], Byte(height * 255 / 128));
                            _extra[4 * i + 2] = 255;
                        }
                        else if (water) _arena[4 * i] = 255;
                        else if (pitch) _blocked[i] = true;
                        else _park[i] = true;
                    }
                }
            }

            private static double SegmentDistance(Point p, Point a, Point b)
            {
                double dx = b.X - a.X, dy = b.Y - a.Y;
                double t = ((p.X - a.X) * dx + (p.Y - a.Y) * dy) / (dx * dx + dy * dy);
                return p.Distance(a.To(b, Math.Max(0, Math.Min(1, t))));
            }

            private void Way(List<Point> points, JsonObject tags)
            {
                string road = Tag(tags, "highway");
                bool water = Tag(tags, "waterway") != null || Tag(tags, "natural") == "water" || Tag(tags, "landuse") == "reservoir";
                bool bridge = Tag(tags, "bridge") != null && Tag(tags, "bridge") != "no";
                if (road == null && !water && !bridge && Tag(tags, "railway") == null) return;
                byte kind = Code(Highways, road), surface = Code(Surfaces, Tag(tags, "surface"));
                bool trail = kind >= 10;
                float width = (float)Number(Tag(tags, "width"));
                if (width < .01f || width > 100) width = kind == 1 || kind == 2 ? 14 : kind == 3 || kind == 4 ? 11 : trail ? 4 : 7;
                bool major = kind >= 1 && kind <= 5 || kind == 7 && width >= 8;
                byte lanes = (byte)Math.Min(16, (int)Byte(Number(Tag(tags, "lanes"), kind == 1 ? 3 : trail ? 0 : kind >= 8 ? 1 : 2)));
                float sidewalk = Tag(tags, "sidewalk") == "no" ? 0 : (float)Math.Max(0, Math.Min(10,
                    Number(Tag(tags, "sidewalk:width"), !trail && kind >= 3 && (surface >= 1 && surface <= 3 || Tag(tags, "surface") == "paved") ? 2.5 : 0)));
                string one = Tag(tags, "oneway");
                byte flags = (byte)((one == "yes" || one == "1" || one == "true" || one == "-1" ? 1 : 0) |
                    (bridge ? 2 : 0) | (major ? 4 : 0) | (sidewalk > 0 ? 8 : 0) | (Tag(tags, "area") == "yes" ? 16 : 0));
                List<Point> run = null;
                for (int k = 1; k < points.Count; k++)
                {
                    Point a = points[k - 1], b = points[k];
                    if (a.Distance(b) < .01) continue;
                    double reach = width / 2 + (trail ? 0 : 1.8);
                    int x0 = Index(Math.Min(a.X, b.X) - reach), x1 = Index(Math.Max(a.X, b.X) + reach);
                    int y0 = Index(Math.Min(a.Y, b.Y) - reach), y1 = Index(Math.Max(a.Y, b.Y) + reach);
                    for (int y = y0; y <= y1; y++)
                    for (int x = x0; x <= x1; x++)
                    {
                        double d = SegmentDistance(new Point(Local(x), Local(y)), a, b);
                        if (d > reach) continue;
                        int i = y * N + x;
                        _blocked[i] = true;
                        byte code = (byte)(water ? 255 : road == null ? 0 : trail ? 128 : d <= width / 2 ? 216 : 176);
                        _arena[4 * i] = Math.Max(code, _arena[4 * i]);
                        if (major) _arena[4 * i + 2] = Math.Max(_arena[4 * i + 2], Byte(255 * (1 - d / 2)));
                    }
                    if (road == null || !ClipLine(ref a, ref b)) continue;
                    if (run == null || run.Count >= 65535 || run[run.Count - 1].Distance(a) > .01)
                    {
                        run = new List<Point> { a };
                        _roads.Add((run, kind, lanes, flags, surface, width, sidewalk));
                    }
                    run.Add(b);
                }
            }

            private List<Point> Geometry(JsonObject way)
            {
                var path = new List<Point>();
                if (way.TryGetValue("geometry", out var geometry) && geometry is List<object> nodes)
                    foreach (var node in nodes)
                    {
                        if (!(node is JsonObject point)) return new List<Point>();
                        path.Add(Project(point));
                    }
                return path;
            }

            private static void Stitch(List<List<Point>> parts, List<List<Point>> rings)
            {
                while (parts.Count > 0)
                {
                    var ring = parts[parts.Count - 1];
                    parts.RemoveAt(parts.Count - 1);
                    while (ring[0].Distance(ring[ring.Count - 1]) > .001)
                    {
                        var end = ring[ring.Count - 1];
                        int next = parts.FindIndex(p => end.Distance(p[0]) <= .001 || end.Distance(p[p.Count - 1]) <= .001);
                        if (next < 0) break;
                        var segment = parts[next];
                        parts.RemoveAt(next);
                        if (end.Distance(segment[0]) > .001) segment.Reverse();
                        ring.RemoveAt(ring.Count - 1);
                        ring.AddRange(segment);
                    }
                    if (ring.Count < 4 || ring[0].Distance(ring[ring.Count - 1]) > .001) continue;
                    ring.RemoveAt(ring.Count - 1);
                    rings.Add(ring);
                }
            }

            private void Features(List<object> elements)
            {
                var members = new HashSet<string>();
                // Relations come first so repeated outer ways cannot fill a courtyard or island.
                for (int pass = 0; pass < 2; pass++)
                foreach (object item in elements)
                {
                    _token.ThrowIfCancellationRequested();
                    if (!(item is JsonObject e) || !e.TryGetValue("tags", out var value) || !(value is JsonObject tags)) continue;
                    bool relation = Tag(e, "type") == "relation";
                    if (relation != (pass == 0) || Number(Tag(tags, "layer")) < 0 && Tag(tags, "tunnel") == "yes") continue;
                    if (Tag(e, "type") == "node")
                    {
                        Point p = Project(e);
                        if (Math.Max(Math.Abs(p.X), Math.Abs(p.Y)) > _size / 2) continue;
                        if (Tag(tags, "natural") == "tree")
                        {
                            int i = Index(p.Y) * N + Index(p.X);
                            _nodes[i] = tags;
                            _chm[i] = Math.Max(_chm[i], (float)Math.Min(80, Number(Tag(tags, "height"), 8)));
                        }
                        else _crossings.Add((p, (byte)(Tag(tags, "highway") == "crossing" ? 1 : 2)));
                        continue;
                    }
                    bool building = Tag(tags, "building") != null && Tag(tags, "building") != "no" ||
                        Tag(tags, "building:part") != null && Tag(tags, "building:part") != "no";
                    bool water = Tag(tags, "natural") == "water" || Tag(tags, "landuse") == "reservoir" || Tag(tags, "waterway") == "riverbank";
                    bool area = building || water || Tag(tags, "leisure") != null || Tag(tags, "landuse") != null || Tag(tags, "natural") == "grassland";
                    var rings = new List<List<Point>>();
                    int outer;
                    if (relation)
                    {
                        if (!area || !e.TryGetValue("members", out var list) || !(list is List<object> parts)) continue;
                        var outlines = new List<List<Point>>();
                        var holes = new List<List<Point>>();
                        foreach (var part in parts)
                        {
                            if (!(part is JsonObject way) || Tag(way, "type") != "way") continue;
                            var line = Geometry(way);
                            if (line.Count >= 2) (Tag(way, "role") == "inner" ? holes : outlines).Add(line);
                        }
                        Stitch(outlines, rings);
                        outer = rings.Count;
                        if (outer == 0) continue;
                        Stitch(holes, rings);
                        foreach (var part in parts)
                            if (part is JsonObject way && Tag(way, "role") != "inner") members.Add(Tag(way, "ref"));
                    }
                    else
                    {
                        var path = Geometry(e);
                        if (path.Count < 2) continue;
                        if (!area || path.Count < 4 || path[0].Distance(path[path.Count - 1]) > .001)
                        {
                            Way(path, tags);
                            continue;
                        }
                        if (members.Contains(Tag(e, "id"))) continue;
                        path.RemoveAt(path.Count - 1);
                        rings.Add(path);
                        outer = 1;
                    }
                    long.TryParse(Tag(e, "id"), out long id);
                    float h = (float)Number(Tag(tags, "height"), Number(Tag(tags, "building:levels"), 2) * 3 + 1);
                    Polygon(rings, outer, building, water, Tag(tags, "leisure") == "pitch", Math.Max(1, Math.Min(1000, h)), unchecked((ushort)id));
                }
            }

            // Felzenszwalb-Huttenlocher lower envelope of squared-distance parabolas, first rows then columns.
            private int[] DistanceSquared(bool inside)
            {
                var d = new int[N * N];
                for (int i = 0; i < d.Length; i++) d[i] = _edge[i] || (_extra[4 * i + 2] != 0) == inside ? 0 : 10000000;
                var f = new int[N];
                var v = new int[N];
                var z = new double[N + 1];
                for (int axis = 0; axis < 2; axis++)
                for (int line = 0; line < N; line++)
                {
                    int start = axis == 0 ? line * N : line, stride = axis == 0 ? 1 : N;
                    for (int q = 0; q < N; q++) f[q] = d[start + stride * q];
                    int k = 0;
                    v[0] = 0; z[0] = double.NegativeInfinity; z[1] = double.PositiveInfinity;
                    for (int q = 1; q < N; q++)
                    {
                        double s;
                        while (true)
                        {
                            int p = v[k];
                            s = (f[q] + q * q - f[p] - p * p) / (2.0 * (q - p));
                            if (s > z[k]) break;
                            k--;
                        }
                        v[++k] = q; z[k] = s; z[k + 1] = double.PositiveInfinity;
                    }
                    k = 0;
                    for (int q = 0; q < N; q++)
                    {
                        while (z[k + 1] < q) k++;
                        int delta = q - v[k];
                        d[start + stride * q] = f[v[k]] + delta * delta;
                    }
                }
                return d;
            }

            private void Layers()
            {
                bool Footprint(int i) => _extra[4 * i + 2] != 0;
                for (int i = 0; i < _edge.Length; i++)
                    if (_edge[i] && Footprint(i) && (i % N == 0 || Footprint(i - 1)) &&
                        (i % N == N - 1 || Footprint(i + 1)) && (i < N || Footprint(i - N)) &&
                        (i >= N * (N - 1) || Footprint(i + N))) _edge[i] = false;
                int[] inside = DistanceSquared(true), outside = DistanceSquared(false);
                double step = Step;
                int reach = (int)(2 / step);
                var disk = new List<(int x, int y)>();
                for (int y = -reach; y <= reach; y++)
                for (int x = -reach; x <= reach; x++)
                    if ((x * x + y * y) * step * step <= 4) disk.Add((x, y));
                var plants = new List<int>();
                for (int i = 0; i < N * N; i++)
                {
                    if (i % N == 0) _token.ThrowIfCancellationRequested();
                    int j = 4 * i, x = i % N, y = i / N;
                    double distance = (Math.Sqrt(inside[i]) - Math.Sqrt(outside[i])) * step;
                    float h = _chm[i], peak = h;
                    foreach (var offset in disk)
                        if ((uint)(x + offset.x) < N && (uint)(y + offset.y) < N)
                            peak = Math.Max(peak, _chm[i + offset.x + N * offset.y]);
                    if (_arena[j] < 176 && distance >= 0 && distance <= 1.8) _arena[j] = 176;
                    if (_arena[j] == 0 && h >= 2.5) _arena[j] = 64;
                    _arena[j + 1] = Byte((distance + 8) * 255 / 16);
                    if (_arena[j] != 216) _arena[j + 2] = 0;
                    _arena[j + 3] = Byte(h * 255 / 32);
                    _extra[j] = Byte(peak * 255 / 32);
                    _extra[j + 3] = _park[i] ? (byte)255 : (byte)0;
                    _mask[j + 3] = 255;
                    if (_blocked[i] || distance <= 0 || _arena[j] >= 128) _mask[j + 1] = 128;
                    else
                    {
                        if (peak >= 1.5) _mask[j] = 255;
                        if (h >= 1.5 && h < 5) _mask[j + 1] = 255;
                        if (_park[i] && h < 2) _mask[j + 2] = 255;
                        if (h >= 1.5 && h <= 200) plants.Add(i);
                    }
                }
                plants.Sort((a, b) =>
                {
                    int cmp = _nodes.ContainsKey(b).CompareTo(_nodes.ContainsKey(a));
                    if (cmp == 0) cmp = _chm[b].CompareTo(_chm[a]);
                    return cmp == 0 ? a.CompareTo(b) : cmp;
                });
                var occupied = new bool[N * N];
                foreach (int i in plants)
                {
                    if (occupied[i]) continue;
                    bool tree = _chm[i] >= 5;
                    (tree ? _trees : _shrubs).Add(i);
                    double radius = Radius(i) / step;
                    int r = (int)radius;
                    for (int y = Math.Max(0, i / N - r); y <= Math.Min(N - 1, i / N + r); y++)
                    for (int x = Math.Max(0, i % N - r); x <= Math.Min(N - 1, i % N + r); x++)
                    {
                        int dx = x - i % N, dy = y - i / N;
                        if (dx * dx + dy * dy <= radius * radius) occupied[y * N + x] = true;
                    }
                }
                Anchors();
            }

            private void Anchors()
            {
                // Rank actual DEM vertices and alternate road and park cells across the tile.
                var cells = new List<(double slope, int clearance, double center, int index)>[162];
                int strict = 0, fallback = D * D / 2;
                double best = double.MaxValue;
                for (int y = 1; y < D - 1; y++)
                for (int x = 1; x < D - 1; x++)
                {
                    int i = y * D + x;
                    double dx = _dem[i + 1] - _dem[i - 1], dy = _dem[i + D] - _dem[i - D];
                    double slope = Math.Sqrt(dx * dx + dy * dy) * (D - 1) / (2 * _size);
                    double mx = x * (N - 1) / 128.0, my = y * (N - 1) / 128.0;
                    int nearest = (int)Math.Round(my) * N + (int)Math.Round(mx);
                    double rank = (_mask[4 * nearest + 1] == 128 ? 1000 : 0) + _chm[nearest] + slope +
                        (Math.Abs(x - 64) + Math.Abs(y - 64)) * .00001;
                    if (rank < best) { best = rank; fallback = i; }
                    if (slope >= .08) continue;
                    int clearance = 255;
                    for (int row = (int)my; row <= Math.Ceiling(my); row++)
                    for (int col = (int)mx; col <= Math.Ceiling(mx); col++)
                    {
                        int j = row * N + col;
                        if (_chm[j] > .2 || !(_arena[4 * j] == 216 ||
                            _park[j] && _arena[4 * j] < 128 && _mask[4 * j + 1] != 128)) clearance = 0;
                        clearance = Math.Min(clearance, (int)_arena[4 * j + 1]);
                    }
                    if (clearance < 160) continue;
                    if (clearance >= 192) strict++;
                    double u = 9 * x / 128.0, v = 9 * y / 128.0;
                    int cell = 2 * ((int)v * 9 + (int)u) + (_arena[4 * nearest] == 216 ? 0 : 1);
                    double du = u % 1 - .5, dv = v % 1 - .5;
                    (cells[cell] ??= new List<(double, int, double, int)>()).Add((slope, -clearance, du * du + dv * dv, i));
                }
                var order = new List<List<(double slope, int clearance, double center, int index)>>();
                for (int type = 0; type < 2; type++)
                {
                    int pos = type;
                    for (int i = type; i < cells.Length; i += 2)
                    {
                        var options = cells[i];
                        if (options == null) continue;
                        if (strict >= 5) options.RemoveAll(option => option.clearance > -192);
                        if (options.Count == 0) continue;
                        options.Sort();
                        order.Insert(Math.Min(pos, order.Count), options);
                        pos += 2;
                    }
                }
                for (int round = 0; order.Count > 0 && _anchors.Count < 80; round++)
                {
                    foreach (var cell in order)
                    {
                        _anchors.Add(cell[round].index);
                        if (_anchors.Count == 80) return;
                    }
                    order.RemoveAll(cell => cell.Count == round + 1);
                }
                if (_anchors.Count == 0) _anchors.Add(fallback);
            }

            private float Radius(int i) => _chm[i] >= 5 ? Math.Max(2.8f, Math.Min(10, _chm[i] * .32f)) :
                Math.Max(1.8f, _chm[i] * .5f);

            private void Roads(BinaryWriter w)
            {
                w.Write(0x33534452); w.Write(_roads.Count); w.Write(_crossings.Count);
                foreach (var road in _roads)
                {
                    w.Write(road.kind); w.Write(road.lanes); w.Write(road.flags); w.Write(road.surface);
                    w.Write((ushort)road.path.Count); w.Write(road.width); w.Write(road.sidewalk);
                    foreach (var p in road.path) p.Write(w);
                }
                foreach (var crossing in _crossings)
                {
                    double best = double.MaxValue;
                    var dir = new Point(1, 0);
                    foreach (var road in _roads)
                    {
                        if (road.kind >= 10) continue;
                        for (int i = 1; i < road.path.Count; i++)
                        {
                            Point a = road.path[i - 1], b = road.path[i];
                            double distance = SegmentDistance(crossing.p, a, b);
                            if (distance >= best) continue;
                            best = distance;
                            double length = a.Distance(b);
                            dir = new Point((b.X - a.X) / length, (b.Y - a.Y) / length);
                        }
                    }
                    crossing.p.Write(w); dir.Write(w); w.Write(crossing.kind); w.Write((byte)0); w.Write((ushort)0);
                }
            }

            private void Biology(BinaryWriter w)
            {
                byte biome = (byte)(_lat >= 36 && _lat <= 39 && _lon >= -124 && _lon <= -121 ? 0 : 1);
                var buckets = new Dictionary<(int, int), List<int>>();
                foreach (int i in _nodes.Keys)
                {
                    var key = ((int)Math.Floor(Local(i % N) / 8), (int)Math.Floor(Local(i / N) / 8));
                    if (!buckets.TryGetValue(key, out var bucket)) buckets[key] = bucket = new List<int>();
                    bucket.Add(i);
                }
                var names = new SortedSet<string>(StringComparer.Ordinal);
                var metadata = new List<(byte leaf, string name)>();
                foreach (var group in new[] { _trees, _shrubs })
                foreach (int i in group)
                {
                    byte leaf = 0;
                    string name = "";
                    double x = Local(i % N), y = Local(i / N), radius = Math.Max(6, 1.5 * Radius(i)), best = radius;
                    for (int row = (int)Math.Floor((y - radius) / 8); row <= Math.Floor((y + radius) / 8); row++)
                    for (int col = (int)Math.Floor((x - radius) / 8); col <= Math.Floor((x + radius) / 8); col++)
                    {
                        if (!buckets.TryGetValue((col, row), out var bucket)) continue;
                        foreach (int j in bucket)
                        {
                            double dx = Local(j % N) - x, dy = Local(j / N) - y;
                            double distance = Math.Sqrt(dx * dx + dy * dy);
                            if (distance > best) continue;
                            var tags = _nodes[j];
                            string candidate = (Tag(tags, "species") ?? Tag(tags, "genus") ?? Tag(tags, "species:en") ?? "").Trim();
                            if (candidate.Length > 120) candidate = candidate.Substring(0, 120);
                            while (Encoding.UTF8.GetByteCount(candidate) > 120)
                                candidate = candidate.Substring(0, candidate.Length - 1);
                            if (distance == best && name.Length > 0 && string.CompareOrdinal(candidate, name) > 0) continue;
                            best = distance;
                            name = candidate;
                            leaf = Code(Leaves, Tag(tags, "leaf_type"));
                        }
                    }
                    if (name.Length > 0 && names.Count < 65534) names.Add(name);
                    metadata.Add((leaf, name));
                }
                w.Write(0x334f4942); w.Write(biome); w.Write((byte)0); w.Write((ushort)names.Count);
                w.Write(_trees.Count); w.Write(_shrubs.Count);
                var species = new Dictionary<string, ushort>();
                foreach (string name in names)
                {
                    species.Add(name, (ushort)species.Count);
                    byte[] bytes = Encoding.UTF8.GetBytes(name);
                    w.Write((ushort)bytes.Length); w.Write(bytes);
                }
                foreach (var meta in metadata)
                {
                    w.Write(biome); w.Write(meta.leaf);
                    w.Write(species.TryGetValue(meta.name, out ushort index) ? index : ushort.MaxValue);
                }
            }

            private byte[] Encode()
            {
                float low = float.MaxValue, high = float.MinValue;
                foreach (float value in _dem) { low = Math.Min(low, value); high = Math.Max(high, value); }
                using var raw = new MemoryStream();
                using var w = new BinaryWriter(raw);
                w.Write(_mask);
                double scale = high == low ? 0 : 65535.0 / (high - low);
                foreach (float value in _dem) w.Write((ushort)Math.Round((value - low) * scale));
                foreach (int i in _anchors)
                {
                    w.Write(i % D / 128f); w.Write(i / D / 128f); w.Write(_dem[i]);
                }
                foreach (var group in new[] { _trees, _shrubs })
                foreach (int i in group)
                {
                    w.Write(i % N / (N - 1f)); w.Write(i / N / (N - 1f)); w.Write(_chm[i]); w.Write(Radius(i));
                    w.Write(unchecked((uint)((_tile.GetHashCode() ^ i) * 16777619)));
                }
                w.Write(0x334e5241); w.Write(_buildings.Count); w.Write(14); w.Write(8f); w.Write(_arena);
                foreach (var b in _buildings)
                {
                    w.Write(b.height); w.Write(b.bottom); w.Write(b.seed); w.Write((ushort)b.path.Count);
                    foreach (Point p in b.path) p.Write(w);
                }
                w.Write(_extra);
                Roads(w);
                Biology(w);
                Check(raw.Length <= 64 << 20 && _trees.Count + _shrubs.Count <= 100000);
                using var pack = new MemoryStream();
                pack.Position = 64;
                using (var zip = new DeflateStream(pack, CompressionLevel.Optimal, true))
                    raw.WriteTo(zip);
                pack.Position = 0;
                using var header = new BinaryWriter(pack);
                header.Write(0x4b505247); header.Write(3); header.Write(_lat); header.Write(_lon); header.Write(_size);
                header.Write(N); header.Write(D); header.Write(low); header.Write(high);
                header.Write(_anchors.Count); header.Write(_trees.Count); header.Write(_shrubs.Count);
                header.Write((int)raw.Length); header.Write((int)pack.Length - 64);
                Check(pack.Position == 64);
                return pack.ToArray();
            }

            internal byte[] Build(bool preferUsgs, out bool cacheable)
            {
                _dem = Elevation(preferUsgs);
                cacheable = true;
                try { Canopy(); }
                catch (Exception)
                {
                    _token.ThrowIfCancellationRequested();
                    Array.Clear(_chm, 0, _chm.Length);
                    cacheable = false;
                }
                var elements = Osm();
                if (elements == null || elements.Count == 0) cacheable = false;
                else
                {
                    try { Features(elements); }
                    catch (InvalidDataException) { cacheable = false; }
                }
                Layers();
                _token.ThrowIfCancellationRequested();
                return Encode();
            }
        }
    }
}
