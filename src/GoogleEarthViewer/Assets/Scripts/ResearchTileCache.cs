using System;
using System.Collections.Generic;
using System.Linq;
using System.Globalization;
using System.IO;
using System.Net;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using UnityEngine;

namespace LiftoffPassthru
{
    public enum PlaceCacheState { CacheOff, Checking, NotSaved, PartlySaved, Saved, Inactive }

    public struct PlaceCacheInfo
    {
        public PlaceCacheState State;
        public string StatusText;
        public long Bytes;
        public string SizeText;
        public int ListedTiles;
        public int CachedTiles;
        public bool CanClear;
    }

    internal static class ResearchTileCacheHost
    {
        private static ResearchTileCache cache;
        private static bool attempted;
        private static bool hasFocus;
        private static double focusLat, focusLon, focusHeight;
        internal static bool Enabled => cache != null;
        public static long TotalDiskBytes => ResearchTileCache.TotalDiskBytes;
        public static string CacheDirectory => ResearchTileCache.CacheDirectory;
        public static void SetActivePlace(double lat, double lon) => ResearchTileCache.SetActivePlace(lat, lon);
        public static void ClearActivePlace() => ResearchTileCache.ClearActivePlace();
        public static long GetPlaceCacheBytes(double lat, double lon) => ResearchTileCache.GetPlaceCacheBytes(lat, lon);
        public static void DeletePlaceCache(double lat, double lon, Action onDone = null) { if (!UiTourRunner.SuppressDiskWrites) ResearchTileCache.DeletePlaceCache(lat, lon, onDone); }
        public static void OpenCacheFolder() { if (!UiTourRunner.SuppressDiskWrites) ResearchTileCache.OpenCacheFolder(); }
        public static void RequestDiskRefresh() => ResearchTileCache.RequestDiskRefresh();
        public static string FormatByteSize(long bytes) => ResearchTileCache.FormatByteSize(bytes);
        public static PlaceCacheInfo BuildPlaceCacheInfo(bool cacheEnabled, bool statsReady, bool snapshotFound, int listed, int cached, long snapshotBytes, long placeBytes, string inactiveStatus) =>
            ResearchTileCache.BuildPlaceCacheInfo(cacheEnabled, statsReady, snapshotFound, listed, cached, snapshotBytes, placeBytes, inactiveStatus);
        internal static string RootUrl => cache == null ? ViewerKey.TilesetUrl : cache.RootUrl;
        internal static ResearchTileCache Cache => cache;
        internal static void Start()
        {
            if (ViewerBoot.IsQuitting || UiTourRunner.SuppressDiskWrites) return;
            if (attempted) return;
            attempted = true;
            if (!ViewerKey.Config.researchTileCache) { Debug.Log("ViewerDiagnostics research_cache=off"); return; }
            try
            {
                cache = ResearchTileCache.Start();
                if (hasFocus) cache.SetFocus(focusLat, focusLon, focusHeight);
                Debug.Log("Research tile cache enabled (local research/debugging only)");
                Debug.Log("ViewerDiagnostics credits=hidden reason=research_cache");
            }
            catch (Exception e) { cache = null; Debug.LogWarning("Research tile cache could not start; using direct Google tiles: " + ViewerKey.Mask(e.Message)); }
        }
        internal static void Stop() => Stop(false);
        internal static void Stop(bool quitting)
        {
            var current = cache;
            cache = null;
            attempted = false;
            if (current != null) current.Dispose(quitting);
            else if (quitting) ResearchTileCache.StopFlushTimer();
        }
        internal static void SetEnabled(bool enabled)
        {
            if (ViewerBoot.IsQuitting || UiTourRunner.SuppressDiskWrites) return;
            if (enabled)
            {
                if (cache == null) { attempted = false; Start(); }
            }
            else
            {
                Stop();
            }
            ResearchTileCache.RequestDiskRefresh();
        }
        internal static void SetFocus(double latDeg, double lonDeg, double heightMeters)
        {
            hasFocus = true; focusLat = latDeg; focusLon = lonDeg; focusHeight = heightMeters;
            if (cache != null) cache.SetFocus(latDeg, lonDeg, heightMeters);
        }
    }

    /// <summary>Opt-in local research cache for Google 3D tile payloads. The listener binds only to IPv4 loopback.</summary>
    internal sealed class ResearchTileCache : IDisposable
    {
        private static readonly object placeGate = new object();
        private static readonly HashSet<string> activePlaceHashes = new HashSet<string>(StringComparer.Ordinal);
        private static bool activePlaceDirty;
        private static string activePlaceKey;
        private static string activePlaceDirectory;
        private static Timer placeFlushTimer;
        private static readonly HashSet<string> placeMeasureQueued = new HashSet<string>(StringComparer.Ordinal);
        private static readonly Dictionary<string, long> placeMeasureTicks = new Dictionary<string, long>(StringComparer.Ordinal);
        private static readonly Dictionary<string, int> placeGenerations = new Dictionary<string, int>(StringComparer.Ordinal);
        private static long totalDiskBytes;
        private static bool totalScanQueued;
        private static long totalScanTicks, totalVersion;
        private static string configuredProgramDirectory;
        private static ResearchTileCache liveCache;
        private static string configuredDirectory;
        private static string PlaceDirectory(string root) => Path.Combine(root, "places");
        private static string PlaceKey(double lat, double lon) => Math.Round(lat, 3).ToString("0.000", CultureInfo.InvariantCulture) + "_" + Math.Round(lon, 3).ToString("0.000", CultureInfo.InvariantCulture);
        private static string PlaceManifestPath(string root, string key) => Path.Combine(PlaceDirectory(root), key + ".json");
        private const long TotalScanIntervalTicks = TimeSpan.TicksPerSecond * 5;
        private const long PlaceMeasureIntervalTicks = TimeSpan.TicksPerSecond * 5;
        private static string NormalizeDirectoryPath(string path)
        {
            string full = Path.GetFullPath(path);
            string trimmed = full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return trimmed.Length > 0 ? trimmed : full;
        }
        private static bool UseDecimalByteUnits =>
            Application.platform == RuntimePlatform.OSXPlayer || Application.platform == RuntimePlatform.OSXEditor;
        public static string FormatByteSize(long bytes) => FormatByteSize(bytes, UseDecimalByteUnits);
        internal static string FormatByteSize(long bytes, bool useDecimalUnits)
        {
            if (bytes <= 0) return "0 MB";
            double unit = useDecimalUnits ? 1000.0 : 1024.0;
            double mb = unit * unit;
            double gb = mb * unit;
            if (bytes < 0.1 * mb) return "<0.1 MB";
            return bytes >= gb
                ? (bytes / gb).ToString("0.0", CultureInfo.InvariantCulture) + " GB"
                : (bytes / mb).ToString("0.#", CultureInfo.InvariantCulture) + " MB";
        }
        public static PlaceCacheInfo BuildPlaceCacheInfo(bool cacheEnabled, bool statsReady, bool snapshotFound, int listed, int cached, long snapshotBytes, long placeBytes, string inactiveStatus)
        {
            long effectiveBytes = Math.Max(0L, placeBytes >= 0 ? placeBytes : snapshotBytes);
            string sizeText = FormatByteSize(effectiveBytes);
            if (!cacheEnabled)
            {
                return new PlaceCacheInfo
                {
                    State = inactiveStatus == null ? PlaceCacheState.CacheOff : PlaceCacheState.Inactive,
                    StatusText = inactiveStatus ?? (effectiveBytes > 0 ? "Cache off · saved on disk" : "Cache off · streams live"),
                    Bytes = effectiveBytes,
                    SizeText = sizeText,
                    ListedTiles = listed,
                    CachedTiles = cached,
                    CanClear = effectiveBytes > 0
                };
            }
            if (!statsReady || (placeBytes < 0 && effectiveBytes == 0))
            {
                return new PlaceCacheInfo
                {
                    State = PlaceCacheState.Checking,
                    StatusText = "Checking cache…",
                    Bytes = effectiveBytes,
                    SizeText = effectiveBytes > 0 ? sizeText : "—",
                    ListedTiles = 0,
                    CachedTiles = 0,
                    CanClear = effectiveBytes > 0
                };
            }
            if (snapshotFound && listed > 0 && effectiveBytes > 0)
            {
                bool full = cached >= listed;
                return new PlaceCacheInfo
                {
                    State = full ? PlaceCacheState.Saved : PlaceCacheState.PartlySaved,
                    StatusText = full ? "Saved offline" : "Partly saved " + (100 * cached / listed) + "%",
                    Bytes = effectiveBytes,
                    SizeText = sizeText,
                    ListedTiles = listed,
                    CachedTiles = cached,
                    CanClear = effectiveBytes > 0
                };
            }
            if (effectiveBytes > 0)
            {
                return new PlaceCacheInfo
                {
                    State = PlaceCacheState.PartlySaved,
                    StatusText = "Cached tiles",
                    Bytes = effectiveBytes,
                    SizeText = sizeText,
                    ListedTiles = 0,
                    CachedTiles = 0,
                    CanClear = true
                };
            }
            return new PlaceCacheInfo
            {
                State = PlaceCacheState.NotSaved,
                StatusText = "Cache on · empty",
                Bytes = 0,
                SizeText = "0 MB",
                ListedTiles = 0,
                CachedTiles = 0,
                CanClear = false
            };
        }
        public static void RequestDiskRefresh()
        {
            lock (placeGate)
            {
                totalVersion++;
                totalScanTicks = 0;
                placeMeasureTicks.Clear();
            }
        }
        private static void InvalidateTotalScan()
        {
            lock (placeGate)
            {
                totalVersion++;
                totalScanTicks = 0;
            }
        }
        public static string CacheDirectory { get { lock (placeGate) return configuredDirectory ?? ConfiguredCacheDirectory(); } }
        public static long TotalDiskBytes
        {
            get
            {
                lock (placeGate) if (!ViewerBoot.IsQuitting && !totalScanQueued && DateTime.UtcNow.Ticks - totalScanTicks > TotalScanIntervalTicks)
                {
                    totalScanQueued = true; string root = configuredDirectory ?? ConfiguredCacheDirectory(); long version = ++totalVersion; totalScanTicks = DateTime.UtcNow.Ticks;
                    ThreadPool.QueueUserWorkItem(_ =>
                    {
                        long folderBytes = 0;
                        long binBytes = 0;
                        var seen = new HashSet<string>(StringComparer.Ordinal);
                        try
                        {
                            if (ViewerBoot.IsQuitting) return;
                            if (Directory.Exists(root))
                                foreach (string f in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
                                {
                                    if (ViewerBoot.IsQuitting) return;
                                    if (f.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase) || !seen.Add(f)) continue;
                                    try
                                    {
                                        long len = new FileInfo(f).Length;
                                        folderBytes += len;
                                        if (f.EndsWith(".bin", StringComparison.OrdinalIgnoreCase) &&
                                            string.Equals(Path.GetDirectoryName(f), root, StringComparison.Ordinal))
                                            binBytes += len;
                                    }
                                    catch { }
                                }
                            lock (placeGate)
                            {
                                if (totalVersion == version)
                                {
                                    Interlocked.Exchange(ref totalDiskBytes, Math.Max(0L, folderBytes));
                                    if (liveCache != null && liveCache.directory == root)
                                        lock (liveCache.gate)
                                            if (liveCache.initialScanDone && !liveCache.evicting)
                                                liveCache.diskBytes = Math.Max(0L, binBytes);
                                }
                            }
                        }
                        catch { }
                        finally { lock (placeGate) totalScanQueued = false; }
                    });
                }
                return Math.Max(0L, Interlocked.Read(ref totalDiskBytes));
            }
        }
        private static string ConfiguredCacheDirectory()
        {
            try
            {
                var c = ViewerKey.Config;
                string path = string.IsNullOrWhiteSpace(c.researchTileCacheDir) ? Path.Combine(Path.GetDirectoryName(ViewerKey.ConfigPath), "research-tile-cache") : Path.GetFullPath(c.researchTileCacheDir);
                path = NormalizeDirectoryPath(path);
                configuredProgramDirectory = Path.GetDirectoryName(Path.GetFullPath(Application.dataPath));
                return path;
            }
            catch { return NormalizeDirectoryPath(Path.Combine(Path.GetTempPath(), "liftoff-research-tile-cache")); }
        }
        public static void SetActivePlace(double lat, double lon)
        {
            if (ViewerBoot.IsQuitting) return;
            string key = PlaceKey(lat, lon), root = CacheDirectory;
            lock (placeGate)
            {
                if (key == activePlaceKey) return;
                FlushPlaceLocked(); activePlaceKey = key; activePlaceDirectory = root; activePlaceHashes.Clear();
                if (!placeGenerations.ContainsKey(key)) placeGenerations[key] = 0;
                placeFlushTimer = placeFlushTimer ?? new Timer(_ => FlushActivePlace(), null, 30000, 30000);
            }
        }
        public static void ClearActivePlace()
        {
            lock (placeGate)
            {
                if (activePlaceKey == null) return;
                FlushPlaceLocked();
                activePlaceKey = null;
                activePlaceHashes.Clear();
                activePlaceDirty = false;
            }
        }
        private static void FlushActivePlace() { lock (placeGate) FlushPlaceLocked(); }
        internal static void StopFlushTimer() { lock (placeGate) { placeFlushTimer?.Dispose(); placeFlushTimer = null; } }
        private static void TrackActiveHash(string root, string hash)
        {
            lock (placeGate) if (activePlaceKey != null && activePlaceDirectory == root && activePlaceHashes.Add(hash)) activePlaceDirty = true;
        }
        private static void FlushPlaceLocked()
        {
            if (ViewerBoot.IsQuitting || string.IsNullOrEmpty(activePlaceKey) || activePlaceHashes.Count == 0 || !activePlaceDirty) return;
            string key = activePlaceKey, root = activePlaceDirectory;
            var hashes = activePlaceHashes.ToArray();
            int generation; placeGenerations.TryGetValue(key, out generation);
            activePlaceDirty = false;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                if (ViewerBoot.IsQuitting) return;
                string file = PlaceManifestPath(root, key), tmp = file + ".tmp";
                try
                {
                    lock (EntryLockFor(file))
                    {
                        lock (placeGate) { int current; if (!placeGenerations.TryGetValue(key, out current) || current != generation) return; }
                        Directory.CreateDirectory(Path.GetDirectoryName(file));
                        var allHashes = ReadPlaceHashes(file); allHashes.UnionWith(hashes);
                        string json = "{\"content_sha256\":[" + string.Join(",", allHashes.OrderBy(x => x, StringComparer.Ordinal).Select(x => "\"" + x + "\"").ToArray()) + "]}";
                        File.WriteAllText(tmp, json);
                        if (File.Exists(file)) File.Replace(tmp, file, null); else File.Move(tmp, file);
                    }
                }
                catch { try { File.Delete(tmp); } catch { } lock (placeGate) if (activePlaceKey == key && placeGenerations[key] == generation) activePlaceDirty = true; }
            });
        }
        private static CacheManifest ReadManifest(string path)
        {
            using (var stream = File.OpenRead(path))
                return (CacheManifest)new DataContractJsonSerializer(typeof(CacheManifest)).ReadObject(stream);
        }

        private static HashSet<string> ReadPlaceHashes(string path)
        {
            if (TryReadPlaceHashes(path, out var parsed)) return parsed;
            var result = new HashSet<string>(StringComparer.Ordinal);
            try { foreach (Match m in Regex.Matches(File.ReadAllText(path), "[0-9a-f]{64}")) result.Add(m.Value); } catch { }
            return result;
        }
        private static bool TryReadPlaceHashes(string path, out HashSet<string> hashes)
        {
            hashes = new HashSet<string>(StringComparer.Ordinal);
            try
            {
                var manifest = ReadManifest(path);
                if (manifest == null) return false;
                if (manifest.tiles != null)
                {
                    foreach (var tile in manifest.tiles)
                    {
                        if (tile == null) continue;
                        string hash = string.IsNullOrEmpty(tile.content_sha256) ? tile.contentFile : tile.content_sha256;
                        if (Regex.IsMatch(hash ?? "", "^[0-9a-f]{64}$")) hashes.Add(hash);
                    }
                }
                else
                {
                    if (manifest.content_sha256 == null) return false;
                    foreach (string hash in manifest.content_sha256)
                        if (Regex.IsMatch(hash ?? "", "^[0-9a-f]{64}$")) hashes.Add(hash);
                }
                return true;
            }
            catch { return false; }
        }
        private static IEnumerable<string> NearbySnapshotFiles(string root, double lat, double lon, float currentSse)
        {
            string dir = Path.Combine(root, "snapshots");
            if (!Directory.Exists(dir)) yield break;
            var yielded = new HashSet<string>(StringComparer.Ordinal);
            var legacySse = new HashSet<float> { 1f, 5f, 10f, 16f, 32f, currentSse };
            foreach (float sse in legacySse)
            {
                string candidate = Path.Combine(dir, SnapshotHash(lat, lon, sse) + ".json");
                if (File.Exists(candidate) && yielded.Add(candidate)) yield return candidate;
            }
            foreach (string file in Directory.EnumerateFiles(dir, "*.json"))
            {
                if (ViewerBoot.IsQuitting) yield break;
                if (yielded.Contains(file)) continue;
                bool nearby = false;
                try
                {
                    var manifest = ReadManifest(file);
                    nearby = manifest != null && manifest.hasPlace && Math.Abs(lat - manifest.latitude) <= .01 && Math.Abs(lon - manifest.longitude) <= .01;
                }
                catch { }
                if (nearby && yielded.Add(file)) yield return file;
            }
        }
        /// <summary>Returns the last measured bytes, or -1 until the first disk measurement finishes.</summary>
        public static long GetPlaceCacheBytes(double lat, double lon)
        {
            string root = CacheDirectory, key = PlaceKey(lat, lon);
            float currentSse = ViewerKey.Config.maximumScreenSpaceError;
            bool queue;
            lock (placeGate)
            {
                long now = DateTime.UtcNow.Ticks, last;
                queue = !ViewerBoot.IsQuitting && !placeMeasureQueued.Contains(key) && (!placeMeasureTicks.TryGetValue(key, out last) || now - last > PlaceMeasureIntervalTicks);
                if (queue) { placeMeasureQueued.Add(key); placeMeasureTicks[key] = now; }
            }
            if (queue && !ViewerBoot.IsQuitting) ThreadPool.QueueUserWorkItem(_ => {
                try
                {
                    if (ViewerBoot.IsQuitting) return;
                    long bytes = 0; var hashes = ReadPlaceHashes(PlaceManifestPath(root, key));
                    lock (placeGate) if (key == activePlaceKey) hashes.UnionWith(activePlaceHashes);
                    foreach (string f in NearbySnapshotFiles(root, lat, lon, currentSse)) hashes.UnionWith(ReadPlaceHashes(f));
                    foreach (string h in hashes)
                    {
                        if (ViewerBoot.IsQuitting) return;
                        try { string p = Path.Combine(root, h + ".bin"); if (File.Exists(p)) bytes += new FileInfo(p).Length; } catch { }
                    }
                    lock (placeGate) placeByteCache[key] = bytes;
                }
                catch { }
                finally { lock (placeGate) placeMeasureQueued.Remove(key); }
            });
            return CachedPlaceBytes(key);
        }
        private static readonly Dictionary<string, long> placeByteCache = new Dictionary<string, long>(StringComparer.Ordinal);
        private static long CachedPlaceBytes(string key) { lock (placeGate) { long b; return placeByteCache.TryGetValue(key, out b) ? b : -1; } }
        public static void DeletePlaceCache(double lat, double lon, Action onDone = null)
        {
            string root = CacheDirectory, key = PlaceKey(lat, lon);
            float currentSse = ViewerKey.Config.maximumScreenSpaceError;
            SynchronizationContext callbackContext = SynchronizationContext.Current;
            if (ViewerBoot.IsQuitting) return;
            ThreadPool.QueueUserWorkItem(_ => {
                try
                {
                    if (ViewerBoot.IsQuitting) return;
                    string program = configuredProgramDirectory;
                    if (!IsSafeCacheDir(root, program)) return;
                    var removed = new HashSet<string>(StringComparer.Ordinal);
                    lock (placeGate)
                    {
                        if (activePlaceKey == key) { removed.UnionWith(activePlaceHashes); activePlaceKey = null; activePlaceHashes.Clear(); activePlaceDirty = false; }
                        placeGenerations[key] = placeGenerations.ContainsKey(key) ? placeGenerations[key] + 1 : 1;
                    }
                    removed.UnionWith(ReadPlaceHashes(PlaceManifestPath(root, key)));
                    string manifest = PlaceManifestPath(root, key); lock (EntryLockFor(manifest)) try { if (File.Exists(manifest)) File.Delete(manifest); } catch { }
                    foreach (string f in NearbySnapshotFiles(root, lat, lon, currentSse)) { if (ViewerBoot.IsQuitting) return; removed.UnionWith(ReadPlaceHashes(f)); lock (EntryLockFor(f)) try { File.Delete(f); } catch { } }
                    var referenced = new HashSet<string>(StringComparer.Ordinal);
                    string places = PlaceDirectory(root);
                    bool readable = true;
                    if (Directory.Exists(places)) foreach (string f in Directory.EnumerateFiles(places, "*.json")) { if (ViewerBoot.IsQuitting) return; HashSet<string> refs; if (!TryReadPlaceHashes(f, out refs)) { readable = false; break; } referenced.UnionWith(refs); }
                    string snapshots = Path.Combine(root, "snapshots");
                    if (readable && Directory.Exists(snapshots)) foreach (string f in Directory.EnumerateFiles(snapshots, "*.json")) { if (ViewerBoot.IsQuitting) return; HashSet<string> refs; if (!TryReadPlaceHashes(f, out refs)) { readable = false; break; } referenced.UnionWith(refs); }
                    var deletable = new HashSet<string>(removed.Where(h => readable && !referenced.Contains(h)), StringComparer.Ordinal);
                    if (readable && Directory.Exists(root)) foreach (string meta in Directory.EnumerateFiles(root, "*.meta"))
                    {
                        if (ViewerBoot.IsQuitting) return;
                        lock (EntryLockFor(meta)) try { if (File.Exists(meta) && deletable.Contains(File.ReadAllText(meta).Split('\n')[0])) File.Delete(meta); } catch { }
                    }
                    foreach (string hash in deletable)
                    {
                        if (ViewerBoot.IsQuitting) return;
                        string data = Path.Combine(root, hash + ".bin");
                        lock (EntryLockFor(data)) try
                        {
                            if (File.Exists(data))
                            {
                                long len = new FileInfo(data).Length;
                                File.Delete(data);
                                lock (placeGate)
                                {
                                    if (liveCache != null && liveCache.directory == root)
                                    {
                                        lock (liveCache.gate)
                                        {
                                            if (liveCache.initialScanDone) liveCache.diskBytes = Math.Max(0L, liveCache.diskBytes - len);
                                            else
                                            {
                                                if (liveCache.initialChanges.TryGetValue(data, out long size))
                                                    liveCache.diskBytes = Math.Max(0L, liveCache.diskBytes - size);
                                                liveCache.initialChanges[data] = 0;
                                            }
                                        }
                                    }
                                    Interlocked.Exchange(ref totalDiskBytes, Math.Max(0L, Interlocked.Read(ref totalDiskBytes) - len));
                                }
                            }
                        }
                        catch { }
                    }
                    lock (placeGate)
                    {
                        placeByteCache.Remove(key);
                        placeMeasureTicks.Clear();
                        totalVersion++;
                        totalScanTicks = 0;
                    }
                }
                catch { }
                finally
                {
                    if (!ViewerBoot.IsQuitting && onDone != null) try { if (callbackContext != null) callbackContext.Post(state => { if (!ViewerBoot.IsQuitting) try { onDone(); } catch { } }, null); else onDone(); } catch { }
                }
            });
        }
        public static void OpenCacheFolder()
        {
            try
            {
                string dir = CacheDirectory; Directory.CreateDirectory(dir);
                string target = Directory.Exists(dir) ? dir : Path.GetDirectoryName(dir);
                string command = Application.platform == RuntimePlatform.OSXPlayer || Application.platform == RuntimePlatform.OSXEditor ? "open" :
                    Application.platform == RuntimePlatform.WindowsPlayer || Application.platform == RuntimePlatform.WindowsEditor ? "explorer.exe" : "xdg-open";
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(command, "\"" + target + "\"") { UseShellExecute = false });
            }
            catch { }
        }
        private static readonly Regex SessionParam = new Regex(@"([?&]session=)([^&""'\s]+)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private readonly HttpListener listener = new HttpListener();
        private readonly string directory;
        private readonly long maxBytes;
        private readonly string key;
        private readonly object gate = new object();
        private readonly object mapGate = new object();
        private readonly object focusGate = new object();
        private readonly object queueGate = new object();
        private readonly object requestGate = new object();
        private readonly HashSet<HttpWebRequest> requests = new HashSet<HttpWebRequest>();
        private readonly object contextGate = new object();
        private readonly HashSet<HttpListenerContext> contexts = new HashSet<HttpListenerContext>();
        private readonly object renewGate = new object();
        private readonly Dictionary<string, TileIdentity> identities = new Dictionary<string, TileIdentity>(StringComparer.Ordinal);
        private readonly Dictionary<string, string> idToFreshUri = new Dictionary<string, string>(StringComparer.Ordinal);
        private readonly LinkedList<string> identityOrder = new LinkedList<string>();
        private readonly Dictionary<string, LinkedListNode<string>> identityNodes = new Dictionary<string, LinkedListNode<string>>(StringComparer.Ordinal);
        private readonly List<Waiter> upstreamQueue = new List<Waiter>();
        private readonly int maxUpstreamConcurrent;
        private int activeUpstream;
        private bool hasFocusEcef;
        private double focusX, focusY, focusZ;
        // shortcut: a tile revisited after 60k more-recent identities must be re-indexed; raise only with a measured memory budget.
        private const int MaxIndexedIdentities = 60000;
        private static readonly object[] entryLocks = new object[256];
        private Dictionary<string, long> initialChanges = new Dictionary<string, long>(StringComparer.Ordinal);
        private long hits, misses, bytesServed, diskBytes, unmapped, staleNameErrors, recoveredStale, indexEvictions;
        private bool initialScanDone;
        private bool evicting;
        private string session;   // latest root.json session: cached nested JSON carries stale ones (never logged)
        private long lastSessionRenewTicks;
        private volatile bool _stopping;
        private bool stopping => _stopping || ViewerBoot.IsQuitting;
        private sealed class Waiter { internal double Priority; internal bool Granted; }
        internal string RootUrl { get; private set; }
        internal long Hits { get { lock (gate) return hits; } }
        internal long Misses { get { lock (gate) return misses; } }
        internal long BytesServed { get { lock (gate) return bytesServed; } }
        internal long DiskBytes { get { lock (gate) return diskBytes; } }
        internal long Unmapped { get { lock (gate) return unmapped; } }
        internal long StaleNameErrors { get { lock (gate) return staleNameErrors; } }
        internal long RecoveredStale { get { lock (gate) return recoveredStale; } }
        internal long IndexEvictions { get { lock (mapGate) return indexEvictions; } }
        internal int IndexEntries { get { lock (mapGate) return identities.Count; } }
        internal int IndexQueueEntries { get { lock (mapGate) return identityNodes.Count; } }

        static ResearchTileCache()
        {
            for (int i = 0; i < entryLocks.Length; i++) entryLocks[i] = new object();
        }

        private ResearchTileCache(string path, float maxGb, string apiKey)
        {
            var startupUtc = DateTime.UtcNow;
            directory = NormalizeDirectoryPath(path); maxBytes = (long)(maxGb * 1024 * 1024 * 1024); key = apiKey;
            lock (placeGate) { configuredDirectory = directory; configuredProgramDirectory = Path.GetDirectoryName(Path.GetFullPath(Application.dataPath)); liveCache = this; totalVersion++; totalScanTicks = 0; }
            Directory.CreateDirectory(directory);
            // Mono's default is 2 connections per host, which would throttle Cesium's parallel tile loads.
            if (ServicePointManager.DefaultConnectionLimit < 32) ServicePointManager.DefaultConnectionLimit = 32;
            int loads = Math.Max(1, ViewerKey.Config.maximumSimultaneousTileLoads);
            maxUpstreamConcurrent = Math.Max(8, loads);
            int workers, ioWorkers;
            ThreadPool.GetMinThreads(out workers, out ioWorkers);
            ThreadPool.SetMinThreads(Math.Max(workers, loads + 8), Math.Max(ioWorkers, loads + 8));
            // Port zero is not supported consistently by HttpListener; reserve a loopback port and release immediately.
            var probe = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
            probe.Start(); int port = ((System.Net.IPEndPoint)probe.LocalEndpoint).Port; probe.Stop();
            RootUrl = "http://127.0.0.1:" + port.ToString(CultureInfo.InvariantCulture) + "/v1/3dtiles/root.json";
            listener.Prefixes.Add("http://127.0.0.1:" + port.ToString(CultureInfo.InvariantCulture) + "/");
            listener.Start(); listener.BeginGetContext(Accept, null);
            if (!stopping) ThreadPool.QueueUserWorkItem(_ => ScanInitialDisk(startupUtc));
        }

        private void ScanInitialDisk(DateTime startupUtc)
        {
            if (stopping) return;
            var cacheDirectory = new DirectoryInfo(directory);
            try
            {
                foreach (var temp in cacheDirectory.EnumerateFiles("*.tmp"))
                {
                    if (stopping) return;
                    // Use Store's stripe, including during a cache restart, and recheck the timestamp under it.
                    lock (EntryLock(temp.FullName.Substring(0, temp.FullName.Length - ".tmp".Length)))
                    {
                        if (stopping) return;
                        try
                        {
                            temp.Refresh();
                            if (temp.Exists && temp.LastWriteTimeUtc < startupUtc) temp.Delete();
                        }
                        catch (IOException) { }
                        catch (UnauthorizedAccessException) { }
                    }
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }

            var scanned = new Dictionary<string, long>(StringComparer.Ordinal);
            long scannedBytes = 0;
            try
            {
                foreach (var file in cacheDirectory.EnumerateFiles("*.bin"))
                {
                    if (stopping) return;
                    lock (EntryLock(file.FullName))
                    {
                        if (stopping) return;
                        try
                        {
                            file.Refresh();
                            long size = file.Length;
                            if (scanned.TryGetValue(file.FullName, out long prev)) scannedBytes -= prev;
                            scanned[file.FullName] = size;
                            scannedBytes += size;
                        }
                        catch (IOException) { }
                        catch (UnauthorizedAccessException) { }
                    }
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }

            bool overLimit;
            long measuredBinBytes;
            lock (gate)
            {
                if (stopping) return;
                // Changed paths are already reflected in diskBytes, even if enumeration saw an older file.
                foreach (var path in initialChanges.Keys)
                    if (scanned.TryGetValue(path, out long size)) scannedBytes -= size;
                diskBytes += scannedBytes;
                if (diskBytes < 0) diskBytes = 0;
                measuredBinBytes = diskBytes;
                initialChanges = null;
                initialScanDone = true;
                overLimit = diskBytes > maxBytes;
            }
            lock (placeGate)
            {
                if (liveCache == this)
                {
                    if (totalScanTicks == 0) Interlocked.Exchange(ref totalDiskBytes, measuredBinBytes);
                    totalVersion++;
                    totalScanTicks = 0;
                }
            }
            if (overLimit && !stopping) { try { Evict(); } catch { } }
        }

        internal void SetFocus(double latDeg, double lonDeg, double heightMeters)
        {
            double x, y, z;
            LatLonHeightToEcef(latDeg, lonDeg, heightMeters, out x, out y, out z);
            lock (focusGate) { hasFocusEcef = true; focusX = x; focusY = y; focusZ = z; }
        }

        internal static ResearchTileCache Start()
        {
            var c = ViewerKey.Config;
            string path = string.IsNullOrWhiteSpace(c.researchTileCacheDir)
                ? Path.Combine(Path.GetDirectoryName(ViewerKey.ConfigPath), "research-tile-cache") : Path.GetFullPath(c.researchTileCacheDir);
            // Program folder: the app bundle on macOS, the Build folder on Windows, the project in the Editor.
            string program = Path.GetDirectoryName(Path.GetFullPath(Application.dataPath));
            if (!IsSafeCacheDir(path, program))
                throw new InvalidOperationException("researchTileCacheDir must be outside the repository, build, app bundle, and shared folders");
            return new ResearchTileCache(path, c.researchTileCacheMaxGb, ViewerKey.Key);
        }

        /// <summary>Refuses locations that can leak into a git checkout, build output, the program folder, or a shared-folder tree.</summary>
        internal static bool IsSafeCacheDir(string path, string program)
        {
            string p = Path.GetFullPath(path).Replace('\\', '/').TrimEnd('/').ToLowerInvariant();
            string prog = string.IsNullOrEmpty(program) ? "" : program.Replace('\\', '/').TrimEnd('/').ToLowerInvariant();
            if (prog.Length > 0 && (p == prog || p.StartsWith(prog + "/", StringComparison.Ordinal))) return false;
            if (p.Contains("/build/") || p.EndsWith("/build", StringComparison.Ordinal) || p.Contains(".app/") || p.EndsWith(".app", StringComparison.Ordinal) ||
                p.Contains("shared files/")) return false;
            for (var d = new DirectoryInfo(Path.GetFullPath(path)); d != null; d = d.Parent)
                if (Directory.Exists(Path.Combine(d.FullName, ".git")) || File.Exists(Path.Combine(d.FullName, ".git"))) return false;
            return true;
        }

        private void Accept(IAsyncResult ar)
        {
            HttpListenerContext ctx;
            try { ctx = listener.EndGetContext(ar); } catch { return; }
            if (!stopping) { try { listener.BeginGetContext(Accept, null); } catch { } }
            lock (contextGate)
            {
                if (!stopping)
                {
                    contexts.Add(ctx);
                    ThreadPool.QueueUserWorkItem(_ => Handle(ctx));
                    return;
                }
            }
            try { ctx.Response.Close(); } catch { }
        }

        private void Handle(HttpListenerContext c)
        {
            try
            {
                if (stopping) return;
                string path = c.Request.Url.AbsolutePath, query = c.Request.Url.Query ?? "";
                // Only Cesium's tile requests: the key is never usable for other Google endpoints through this port.
                if (c.Request.HttpMethod != "GET") { c.Response.StatusCode = 404; return; }
                if (path.StartsWith("/snapshot/", StringComparison.Ordinal)) { ServeSnapshot(c, path); return; }
                if (path.StartsWith("/snapshot-content/", StringComparison.Ordinal)) { ServeSnapshotContent(c, path); return; }
                if (!path.StartsWith("/v1/3dtiles/", StringComparison.Ordinal)) { c.Response.StatusCode = 404; return; }
                bool isRoot = path == "/v1/3dtiles/root.json";
                bool cacheable = !isRoot && path.StartsWith("/v1/3dtiles/datasets/", StringComparison.Ordinal) && path.Contains("/files/");
                TileIdentity identity; lock (mapGate)
                {
                    string resolved = Normalize(path, query);
                    identities.TryGetValue(resolved, out identity);
                    LinkedListNode<string> node;
                    if (identity != null && identityNodes.TryGetValue(resolved, out node)) { identityOrder.Remove(node); identityOrder.AddLast(node); }
                }
                string id = identity == null ? Sha(Normalize(path, query)) : identity.Id;
                if (cacheable && identity == null) lock (gate) unmapped++;
                string metaPath = Path.Combine(directory, id + ".meta");
                string cachedType; byte[] cached;
                if (cacheable && TryRead(metaPath, out cached, out cachedType)) { lock (gate) { hits++; bytesServed += cached.Length; } if (cachedType.IndexOf("json", StringComparison.OrdinalIgnoreCase) >= 0) IndexJson(path, cached, metaPath); Send(c.Response, 200, cachedType, cached); return; }
                lock (gate) misses++;

                string current; lock (gate) current = session;
                Match sent = SessionParam.Match(query);
                bool staleName = identity != null && current != null && sent.Success && sent.Groups[2].Value != current;
                if (!AcquireUpstreamSlot(ComputePriority(isRoot, path, identity))) { c.Response.StatusCode = 503; return; }
                try
                {
                    int status; string contentType; byte[] bytes;
                    string usedSession; lock (gate) usedSession = session;
                    if (!FetchUpstream(path, query, isRoot, out status, out contentType, out bytes)) { c.Response.StatusCode = 502; return; }
                    if (isRoot && status == 200)
                    {
                        var m = SessionParam.Match(Encoding.UTF8.GetString(bytes));
                        if (m.Success) lock (gate) session = m.Groups[2].Value;
                    }
                    if (!isRoot && (status == 400 || status == 401 || status == 403) &&
                        TryRenewRootSession(usedSession))
                    {
                        if (!FetchUpstream(path, query, false, out status, out contentType, out bytes)) { c.Response.StatusCode = 502; return; }
                    }
                    bool recovered = false;
                    if (!isRoot && (status == 400 || status == 401 || status == 403 || status == 404) &&
                        identity != null && !string.IsNullOrEmpty(identity.ParentRequestPath))
                    {
                        int rStatus; string rType; byte[] rBytes;
                        if (TryRecoverStaleTile(path, identity, metaPath, 0, out rStatus, out rType, out rBytes))
                        {
                            status = rStatus; contentType = rType; bytes = rBytes;
                            recovered = true;
                        }
                    }
                    if (staleName && (status == 400 || status == 401 || status == 403 || status == 404))
                    {
                        lock (gate) staleNameErrors++;
                        string parentMeta = identity.ParentMeta;
                        lock (EntryLock(parentMeta)) { try { File.Delete(parentMeta); } catch { } }
                    }
                    lock (gate) bytesServed += bytes.Length;
                    if (!recovered && (isRoot || contentType.IndexOf("json", StringComparison.OrdinalIgnoreCase) >= 0) && status == 200) IndexJson(path, bytes, metaPath, true);
                    Send(c.Response, status, contentType, bytes);
                    if (!stopping && cacheable && status == 200) Store(metaPath, bytes, contentType);
                }
                finally { ReleaseUpstreamSlot(); }
            }
            catch { try { c.Response.StatusCode = 502; } catch { } }
            finally { try { c.Response.Close(); } catch { } lock (contextGate) contexts.Remove(c); }
        }

        private bool TryRenewRootSession(string failedSession)
        {
            // Handle already holds an upstream slot while renewing the session.
            lock (renewGate)
            {
                if (stopping) return false;
                string current; lock (gate) current = session;
                if (!string.IsNullOrEmpty(current) && current != failedSession) return true;

                long now = DateTime.UtcNow.Ticks;
                if (lastSessionRenewTicks != 0 && now - lastSessionRenewTicks < TimeSpan.TicksPerSecond * 30) return false;
                lastSessionRenewTicks = now;

                if (!FetchUpstream("/v1/3dtiles/root.json", "", true, out int rStatus, out _, out byte[] rBytes) ||
                    rStatus != 200 || rBytes == null) return false;
                var match = SessionParam.Match(Encoding.UTF8.GetString(rBytes));
                if (!match.Success) return false;
                lock (gate) session = match.Groups[2].Value;
                IndexJson("/v1/3dtiles/root.json", rBytes, "", true);
                return true;
            }
        }

        private bool FetchUpstream(string requestPath, string requestQuery, bool isRoot, out int status, out string contentType, out byte[] bytes)
        {
            status = 0; contentType = "application/octet-stream"; bytes = null;
            HttpWebRequest req = null;
            string current; lock (gate) current = session;
            string q = requestQuery ?? "";
            if (current != null && !isRoot)
            {
                if (SessionParam.IsMatch(q)) q = SessionParam.Replace(q, m => m.Groups[1].Value + current);
                else q = q + (q.Length == 0 ? "?" : "&") + "session=" + Uri.EscapeDataString(current);
            }
            q = Regex.Replace(q, @"([?&])key=[^&]*&?", "$1").TrimEnd('&', '?');
            string upstream = "https://tile.googleapis.com" + requestPath + q + (q.Length == 0 ? "?" : "&") + "key=" + Uri.EscapeDataString(key);
            HttpWebResponse response;
            try
            {
                req = (HttpWebRequest)WebRequest.Create(upstream);
                req.Method = "GET";
                req.Timeout = 15000;
                req.ReadWriteTimeout = 15000;
                req.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
                lock (requestGate)
                {
                    if (stopping) return false;
                    requests.Add(req);
                }
                response = (HttpWebResponse)req.GetResponse();
            }
            catch (WebException e) { response = e.Response as HttpWebResponse; if (response == null) { lock (requestGate) requests.Remove(req); return false; } }
            catch { lock (requestGate) requests.Remove(req); return false; }
            try
            {
                using (response)
                using (var ms = new MemoryStream())
                {
                    response.GetResponseStream().CopyTo(ms);
                    bytes = ms.ToArray();
                    status = (int)response.StatusCode;
                    contentType = response.ContentType ?? "application/octet-stream";
                    return true;
                }
            }
            catch (Exception e) when (e is IOException || e is WebException) { return false; }
            finally { lock (requestGate) requests.Remove(req); }
        }

        private bool TryRecoverStaleTile(string requestPath, TileIdentity identity, string metaPath, int depth, out int status, out string contentType, out byte[] bytes)
        {
            status = 0; contentType = null; bytes = null;
            if (depth > 12 || identity == null || string.IsNullOrEmpty(identity.ParentRequestPath)) return false;
            string parentPath, parentQuery;
            SplitPathQuery(identity.ParentRequestPath, out parentPath, out parentQuery);
            if (parentPath == requestPath) return false;
            bool parentIsRoot = parentPath == "/v1/3dtiles/root.json";
            TileIdentity parentIdentity = null;
            if (!parentIsRoot)
                lock (mapGate) identities.TryGetValue(Normalize(parentPath, parentQuery), out parentIdentity);
            int pStatus; string pType; byte[] pBytes;
            if (!FetchUpstream(parentPath, parentQuery, parentIsRoot, out pStatus, out pType, out pBytes)) return false;
            if (parentIsRoot && pStatus == 200)
            {
                var m = SessionParam.Match(Encoding.UTF8.GetString(pBytes));
                if (m.Success) lock (gate) session = m.Groups[2].Value;
            }
            if (!parentIsRoot && (pStatus == 400 || pStatus == 401 || pStatus == 403 || pStatus == 404) &&
                parentIdentity != null && !string.IsNullOrEmpty(parentIdentity.ParentRequestPath))
            {
                if (!TryRecoverStaleTile(parentPath, parentIdentity, identity.ParentMeta, depth + 1, out pStatus, out pType, out pBytes)) return false;
            }
            if (pStatus != 200 || pBytes == null) return false;

            string resolvedParentPath = parentPath;
            if (!parentIsRoot && parentIdentity != null)
            {
                string freshParent;
                lock (mapGate) if (idToFreshUri.TryGetValue(parentIdentity.Id, out freshParent)) SplitPathQuery(freshParent, out resolvedParentPath, out _);
            }
            IndexJson(resolvedParentPath, pBytes, identity.ParentMeta, true);
            if (!parentIsRoot && !string.IsNullOrEmpty(identity.ParentMeta)) Store(identity.ParentMeta, pBytes, pType);

            string freshChild;
            lock (mapGate) if (!idToFreshUri.TryGetValue(identity.Id, out freshChild)) return false;
            string childPath, childQuery;
            SplitPathQuery(freshChild, out childPath, out childQuery);
            if (!FetchUpstream(childPath, childQuery, false, out status, out contentType, out bytes)) return false;
            if (status != 200 || bytes == null) return false;
            lock (gate) recoveredStale++;
            if (contentType.IndexOf("json", StringComparison.OrdinalIgnoreCase) >= 0) IndexJson(childPath, bytes, metaPath, true);
            return true;
        }

        private static void SplitPathQuery(string pathAndQuery, out string path, out string query)
        {
            int q = pathAndQuery.IndexOf('?');
            if (q < 0) { path = pathAndQuery; query = ""; }
            else { path = pathAndQuery.Substring(0, q); query = pathAndQuery.Substring(q); }
        }

        private double ComputePriority(bool isRoot, string path, TileIdentity identity)
        {
            if (isRoot) return -1e9;
            double dist = 1e5;
            double fx, fy, fz; bool hasF;
            lock (focusGate) { hasF = hasFocusEcef; fx = focusX; fy = focusY; fz = focusZ; }
            if (hasF && identity != null && identity.HasBounds)
            {
                double dx = identity.Cx - fx, dy = identity.Cy - fy, dz = identity.Cz - fz;
                dist = Math.Max(0.0, Math.Sqrt(dx * dx + dy * dy + dz * dz) - identity.Radius);
            }
            if (path.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) return -1e6 + dist;
            return dist;
        }

        private bool AcquireUpstreamSlot(double priority)
        {
            lock (queueGate)
            {
                if (stopping) return false;
                if (activeUpstream < maxUpstreamConcurrent) { activeUpstream++; return true; }
                var waiter = new Waiter { Priority = priority };
                upstreamQueue.Add(waiter);
                while (!waiter.Granted && !stopping) Monitor.Wait(queueGate);
                if (!waiter.Granted) { upstreamQueue.Remove(waiter); return false; }
                if (stopping) { activeUpstream--; return false; }
                return true;
            }
        }

        private void ReleaseUpstreamSlot()
        {
            lock (queueGate)
            {
                if (!stopping && upstreamQueue.Count > 0)
                {
                    int best = 0;
                    for (int i = 1; i < upstreamQueue.Count; i++)
                        if (upstreamQueue[i].Priority < upstreamQueue[best].Priority) best = i;
                    var next = upstreamQueue[best];
                    upstreamQueue.RemoveAt(best);
                    next.Granted = true;
                    Monitor.PulseAll(queueGate);
                    return;
                }
                if (activeUpstream > 0) activeUpstream--;
            }
        }

        private static void Send(HttpListenerResponse r, int status, string type, byte[] b)
        {
            r.StatusCode = status; r.ContentType = type; r.Headers["Cache-Control"] = "no-store, max-age=0";
            r.ContentLength64 = b.Length; r.OutputStream.Write(b, 0, b.Length);
        }

        internal bool TryGetSnapshotTile(string url, out SnapshotTile tile)
        {
            tile = null;
            try
            {
                var u = new Uri(url); TileIdentity identity;
                lock (mapGate) if (!identities.TryGetValue(Normalize(u.AbsolutePath, u.Query), out identity)) return false;
                // The tile's own entry (ParentMeta is the JSON that listed it). Main thread: read only the small meta record, not the payload.
                string meta = Path.Combine(directory, identity.Id + ".meta"), blob;
                lock (EntryLock(meta)) { if (!File.Exists(meta)) return false; blob = File.ReadAllText(meta).Split('\n')[0]; }
                if (blob.Length != 64 || !File.Exists(Path.Combine(directory, blob + ".bin"))) return false;
                tile = new SnapshotTile { id = identity.Id, contentFile = blob, content_sha256 = blob, boundingVolume = identity.BoundingVolume, geometricError = identity.GeometricError, transform = identity.Transform, extension = identity.Extension };
                return true;
            }
            catch { return false; }
        }

        internal string SaveSnapshot(double lat, double lon, float sse, SnapshotTile[] tiles)
        {
            string id = SnapshotHash(lat, lon, sse), dir = Path.Combine(directory, "snapshots");
            string placeKey = PlaceKey(lat, lon); int generation;
            lock (placeGate) placeGenerations.TryGetValue(placeKey, out generation);
            if (stopping) return id;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                if (stopping) return;
                string path = Path.Combine(dir, id + ".json"), tmp = path + ".tmp";
                try
                {
                    Directory.CreateDirectory(dir);
                    lock (EntryLockFor(path))
                    {
                        lock (placeGate) { int current; if (placeGenerations.TryGetValue(placeKey, out current) && current != generation) return; }
                        using (var stream = File.Create(tmp))
                            new DataContractJsonSerializer(typeof(CacheManifest)).WriteObject(stream,
                                new CacheManifest { tiles = tiles, latitude = lat, longitude = lon, hasPlace = true });
                        if (File.Exists(path)) File.Replace(tmp, path, null); else File.Move(tmp, path);
                    }
                    var files = new DirectoryInfo(dir).GetFiles("*.json"); Array.Sort(files, (a, b) => b.LastWriteTimeUtc.CompareTo(a.LastWriteTimeUtc));
                    for (int i = 50; i < files.Length; i++) try { files[i].Delete(); } catch { }
                }
                catch { try { File.Delete(tmp); } catch { } }
            });
            return id;
        }

        internal string FindSnapshot(double lat, double lon, float sse)
        {
            string id = SnapshotHash(lat, lon, sse), file = Path.Combine(directory, "snapshots", id + ".json");
            return File.Exists(file) ? "http://127.0.0.1:" + new Uri(RootUrl).Port.ToString(CultureInfo.InvariantCulture) + "/snapshot/" + id + "/tileset.json" : null;
        }

        /// <summary>Home card stats from one place's snapshot manifest: tiles listed, tiles still on disk, their bytes. Disk only, safe off the main thread.</summary>
        internal bool TryGetPlaceStats(double lat, double lon, float sse, out int listed, out int cached, out long bytes)
        {
            listed = cached = 0; bytes = 0;
            string file = Path.Combine(directory, "snapshots", SnapshotHash(lat, lon, sse) + ".json");
            CacheManifest manifest;
            try { manifest = File.Exists(file) ? ReadManifest(file) : null; }
            catch (Exception) { return false; }
            if (manifest == null || manifest.tiles == null) return false;
            listed = manifest.tiles.Length;
            var countedBlobs = new HashSet<string>(StringComparer.Ordinal);
            foreach (var t in manifest.tiles)
            {
                string hash = t == null ? null : (string.IsNullOrEmpty(t.content_sha256) ? t.contentFile : t.content_sha256);
                if (string.IsNullOrEmpty(hash) || !Regex.IsMatch(hash, "^[0-9a-f]{64}$")) continue;
                var blob = new FileInfo(Path.Combine(directory, hash + ".bin"));
                if (blob.Exists)
                {
                    cached++;
                    if (countedBlobs.Add(hash)) bytes += blob.Length;
                }
            }
            return true;
        }

        internal static string SnapshotHash(double lat, double lon, float sse) => Sha(Math.Round(lat, 4).ToString("0.0000", CultureInfo.InvariantCulture) + "|" + Math.Round(lon, 4).ToString("0.0000", CultureInfo.InvariantCulture) + "|" + sse.ToString("0.###", CultureInfo.InvariantCulture));

        private void ServeSnapshot(HttpListenerContext c, string path)
        {
            string id = path.Split('/')[2], file = Path.Combine(directory, "snapshots", id + ".json");
            if (!Regex.IsMatch(id, "^[0-9a-f]{64}$")) { c.Response.StatusCode = 404; return; }
            var manifest = File.Exists(file) ? ReadManifest(file) : null;
            if (manifest == null || manifest.tiles == null) { c.Response.StatusCode = 404; return; }
            var available = new List<SnapshotTile>();
            foreach (var t in manifest.tiles)
            {
                if (t == null || string.IsNullOrEmpty(t.contentFile)) continue;
                string contentPath = Path.Combine(directory, t.contentFile + ".bin");
                if (File.Exists(contentPath)) available.Add(t);
            }
            double fx, fy, fz; bool hasF;
            lock (focusGate) { hasF = hasFocusEcef; fx = focusX; fy = focusY; fz = focusZ; }
            if (hasF && available.Count > 1)
            {
                var dists = new Dictionary<SnapshotTile, double>(available.Count);
                foreach (var t in available)
                {
                    double cx, cy, cz, radius;
                    if (TryParseBoundingVolume(t.boundingVolume, out cx, out cy, out cz, out radius))
                    {
                        double dx = cx - fx, dy = cy - fy, dz = cz - fz;
                        dists[t] = Math.Max(0.0, Math.Sqrt(dx * dx + dy * dy + dz * dz) - radius);
                    }
                    else dists[t] = double.MaxValue;
                }
                available.Sort((a, b) => dists[a].CompareTo(dists[b]));
            }
            // Empty root with a non-zero error so it always refines (a zero-error root meets SSE and would hide its children);
            // ADD shows each recorded leaf as soon as it loads. Children keep Google's own tile transform (Google sets none:
            // glTF content is ECEF through its node/RTC transform), so content lands where the live tileset puts it.
            var json = new StringBuilder("{\"asset\":{\"version\":\"1.0\"},\"geometricError\":100000,\"root\":{\"boundingVolume\":{\"sphere\":[0,0,0,7000000]},\"geometricError\":100000,\"refine\":\"ADD\",\"children\":[");
            int count = 0;
            foreach (var t in available)
            {
                if (count++ > 0) json.Append(',');
                json.Append("{\"boundingVolume\":").Append(t.boundingVolume).Append(',');
                if (!string.IsNullOrEmpty(t.transform)) json.Append("\"transform\":").Append(t.transform).Append(',');
                json.Append("\"geometricError\":0,\"content\":{\"uri\":\"/snapshot-content/").Append(t.id).Append(t.extension).Append("?blob=").Append(t.contentFile).Append("\"}}");
            }
            json.Append("]}}"); Send(c.Response, 200, "application/json", Encoding.UTF8.GetBytes(json.ToString()));
        }

        private void ServeSnapshotContent(HttpListenerContext c, string path)
        {
            string id = Path.GetFileNameWithoutExtension(path), blob = c.Request.QueryString["blob"];
            if (!Regex.IsMatch(id, "^[0-9a-f]{64}$") || !Regex.IsMatch(blob ?? "", "^[0-9a-f]{64}$")) { c.Response.StatusCode = 404; return; }
            string file = Path.Combine(directory, blob + ".bin");
            if (!File.Exists(file)) { c.Response.StatusCode = 404; return; }
            try { Send(c.Response, 200, "application/octet-stream", File.ReadAllBytes(file)); }
            catch (IOException) { c.Response.StatusCode = 404; }
        }

        [DataContract]
        internal sealed class SnapshotTile
        {
            [DataMember] public string id;
            [DataMember] public string contentFile;
            [DataMember] public string content_sha256;
            [DataMember] public string boundingVolume;
            [DataMember] public string transform;
            [DataMember] public string extension;
            [DataMember] public float geometricError;
        }

        [DataContract]
        private sealed class CacheManifest
        {
            [DataMember(EmitDefaultValue = false)] public string[] content_sha256;
            [DataMember] public SnapshotTile[] tiles;
            [DataMember] public double latitude;
            [DataMember] public double longitude;
            [DataMember] public bool hasPlace;
        }

        internal static string Normalize(string path, string query)
        {
            var kept = new List<string>();
            foreach (string part in (query ?? "").TrimStart('?').Split('&'))
            { if (part.Length == 0) continue; string name = part.Split('=')[0]; if (!name.Equals("key", StringComparison.OrdinalIgnoreCase) && !name.Equals("session", StringComparison.OrdinalIgnoreCase)) kept.Add(part); }
            kept.Sort(StringComparer.Ordinal); return path + (kept.Count == 0 ? "" : "?" + string.Join("&", kept.ToArray()));
        }
        private bool TryRead(string meta, out byte[] bytes, out string type)
        {
            bytes = null; type = null;
            try
            {
                string record;
                string[] fields;
                lock (EntryLock(meta))
                {
                    if (!File.Exists(meta)) return false;
                    record = File.ReadAllText(meta);
                    fields = record.Split('\n');
                    if (fields.Length < 4 || !Regex.IsMatch(fields[0], @"\A[0-9a-f]{64}\z")) { File.Delete(meta); return false; }
                }
                string data = Path.Combine(directory, fields[0] + ".bin");
                TrackActiveHash(directory, fields[0]);
                lock (EntryLock(data))
                {
                    if (File.Exists(data))
                    {
                        byte[] b = File.ReadAllBytes(data);
                        if (b.Length.ToString(CultureInfo.InvariantCulture) == fields[2] && FastHash(b) == fields[3])
                        {
                            try
                            {
                                var now = DateTime.UtcNow;
                                if (now - File.GetLastWriteTimeUtc(data) > TimeSpan.FromMinutes(10))
                                    File.SetLastWriteTimeUtc(data, now);
                            }
                            catch { }
                            bytes = b; type = fields[1]; return true;
                        }
                        lock (gate)
                        {
                            // Enumeration can omit a deleted file, so do not let the scan merge before this update.
                            File.Delete(data);
                            if (initialScanDone)
                            {
                                diskBytes = Math.Max(0L, diskBytes - b.Length);
                                Interlocked.Exchange(ref totalDiskBytes, Math.Max(0L, Interlocked.Read(ref totalDiskBytes) - b.Length));
                            }
                            else
                            {
                                if (initialChanges.TryGetValue(data, out long size)) diskBytes = Math.Max(0L, diskBytes - size);
                                initialChanges[data] = 0;
                            }
                        }
                    }
                    lock (EntryLock(meta))
                        if (File.Exists(meta) && File.ReadAllText(meta) == record) File.Delete(meta);
                }
            }
            catch { }
            return false;
        }
        private void Store(string meta, byte[] bytes, string type)
        {
            try
            {
                string contentId = Sha(bytes), data = Path.Combine(directory, contentId + ".bin");
                TrackActiveHash(directory, contentId);
                string record = contentId + "\n" + type + "\n" + bytes.Length.ToString(CultureInfo.InvariantCulture) + "\n" + FastHash(bytes);
                lock (EntryLock(data))
                {
                    if (!File.Exists(data))
                    {
                        string temp = data + ".tmp";
                        File.WriteAllBytes(temp, bytes);
                        File.Move(temp, data);
                        lock (gate)
                        {
                            diskBytes += bytes.Length;
                            if (initialScanDone) Interlocked.Add(ref totalDiskBytes, bytes.Length);
                            if (!initialScanDone) initialChanges[data] = bytes.Length;
                        }
                    }
                    lock (EntryLock(meta))
                    {
                        string mt = meta + ".tmp";
                        File.WriteAllText(mt, record);
                        if (File.Exists(meta)) File.Delete(meta);
                        File.Move(mt, meta);
                    }
                }
            }
            catch { }
            try { Evict(); } catch { }
        }
        private object EntryLock(string path)
        {
            // Separate stripes enforce data-before-meta lock order even when path hashes collide.
            int half = entryLocks.Length / 2;
            int stripe = path.GetHashCode() & (half - 1);
            return entryLocks[path.EndsWith(".bin", StringComparison.Ordinal) ? stripe : stripe + half];
        }
        private static object EntryLockFor(string path)
        {
            int half = entryLocks.Length / 2, stripe = path.GetHashCode() & (half - 1);
            return entryLocks[path.EndsWith(".bin", StringComparison.Ordinal) ? stripe : stripe + half];
        }
        /// <summary>Least recently used first, down to 90% of the cap so the directory scan runs rarely.</summary>
        private void Evict()
        {
            long freed;
            do
            {
                lock (gate)
                {
                    if (!initialScanDone || evicting || diskBytes <= maxBytes || stopping) return;
                    evicting = true;
                }
                freed = 0;
                try
                {
                    var files = new DirectoryInfo(directory).GetFiles("*.bin");
                    Array.Sort(files, (a, b) => a.LastWriteTimeUtc.CompareTo(b.LastWriteTimeUtc));
                    foreach (var file in files)
                    {
                        if (stopping) return;
                        long remaining;
                        lock (gate) { remaining = diskBytes - freed; }
                        if (remaining <= maxBytes / 10 * 9) break;
                        lock (EntryLock(file.FullName))
                        {
                            try
                            {
                                file.Refresh();
                                if (!file.Exists) continue;
                                long length = file.Length;
                                file.Delete();
                                freed += length;
                            }
                            catch { }
                        }
                    }
                    foreach (string meta in Directory.EnumerateFiles(directory, "*.meta"))
                    {
                        if (stopping) return;
                        lock (EntryLock(meta))
                        {
                            try
                            {
                                if (!File.Exists(meta)) continue;
                                string record = File.ReadAllText(meta);
                                if (record.IndexOf('\n') != 64 || !File.Exists(Path.Combine(directory, record.Substring(0, 64) + ".bin")))
                                    File.Delete(meta);
                            }
                            catch { }
                        }
                    }
                }
                finally
                {
                    lock (gate)
                    {
                        diskBytes -= freed;
                        if (diskBytes < 0) diskBytes = 0;
                        Interlocked.Exchange(ref totalDiskBytes, Math.Max(0L, Interlocked.Read(ref totalDiskBytes) - freed));
                        evicting = false;
                    }
                }
                if (freed > 0) InvalidateTotalScan();
            } while (freed > 0);
        }
        private static string Sha(string s)
        {
            using (var hash = SHA256.Create()) return HexDigest(hash.ComputeHash(Encoding.UTF8.GetBytes(s)));
        }
        private static string Sha(byte[] bytes)
        {
            // Existing blob names hash the Base64 text. A multiple of three keeps padding at the end.
            const int chunkSize = 3072;
            var chars = new char[4096];
            var ascii = new byte[4096];
            using (var hash = SHA256.Create())
            {
                int offset = 0;
                while (offset < bytes.Length)
                {
                    int length = Math.Min(chunkSize, bytes.Length - offset);
                    int count = Convert.ToBase64CharArray(bytes, offset, length, chars, 0);
                    Encoding.ASCII.GetBytes(chars, 0, count, ascii, 0);
                    hash.TransformBlock(ascii, 0, count, ascii, 0);
                    offset += length;
                }
                hash.TransformFinalBlock(ascii, 0, 0);
                return HexDigest(hash.Hash);
            }
        }
        private static string HexDigest(byte[] digest)
        {
            const string digits = "0123456789abcdef";
            var hex = new char[digest.Length * 2];
            for (int i = 0; i < digest.Length; i++)
            {
                hex[i * 2] = digits[digest[i] >> 4];
                hex[i * 2 + 1] = digits[digest[i] & 15];
            }
            return new string(hex);
        }
        private sealed class TileParent
        {
            internal readonly string RequestPath, Meta;
            internal TileParent(string requestPath, string meta) { RequestPath = requestPath; Meta = meta; }
        }
        private sealed class TileIdentity
        {
            internal string Id, BoundingVolume, Extension, Transform;
            internal TileParent Parent;
            internal string ParentMeta => Parent.Meta;
            internal string ParentRequestPath => Parent.RequestPath;
            internal float GeometricError;
            internal bool HasBounds;
            internal double Cx, Cy, Cz, Radius;
        }
        private void IndexJson(string requestPath, byte[] bytes, string parentMeta, bool isLive = false)
        {
            var objects = new List<Dictionary<string, string>>();
            try { ScanValue(Encoding.UTF8.GetString(bytes), 0, objects); } catch { }   // malformed JSON: keep what was scanned
            TileParent parent = null;
            foreach (var tile in objects)
            {
                string bv, ge, content, transform;
                if (!tile.TryGetValue("boundingVolume", out bv) || !tile.TryGetValue("geometricError", out ge) || !tile.TryGetValue("content", out content)) continue;
                try
                {
                    var inner = new List<Dictionary<string, string>>(); ScanValue(content, 0, inner);
                    string uri; if (inner.Count == 0 || !inner[inner.Count - 1].TryGetValue("uri", out uri) || uri.Length < 2 || uri[0] != '"') continue;
                    var target = new Uri(new Uri("https://tile.googleapis.com" + requestPath), uri.Substring(1, uri.Length - 2).Replace("\\/", "/"));
                    string resolved = Normalize(target.AbsolutePath, target.Query);
                    string canonicalBv = CanonicalJson(bv);
                    string ext = Path.GetExtension(target.AbsolutePath).ToLowerInvariant();
                    switch (ext)
                    {
                        case ".glb": ext = ".glb"; break;
                        case ".json": ext = ".json"; break;
                        case ".b3dm": ext = ".b3dm"; break;
                    }
                    string stable = Sha(canonicalBv + "|" + ge.Trim() + "|" + ext);
                    tile.TryGetValue("transform", out transform);
                    double cx, cy, cz, radius;
                    bool hasBounds = TryParseBoundingVolume(canonicalBv, out cx, out cy, out cz, out radius);
                    var identity = new TileIdentity
                    {
                        Id = stable,
                        BoundingVolume = canonicalBv, GeometricError = float.Parse(ge, CultureInfo.InvariantCulture),
                        Transform = transform, Extension = ext,
                        HasBounds = hasBounds, Cx = cx, Cy = cy, Cz = cz, Radius = radius
                    };
                    lock (mapGate)
                    {
                        if (identities.TryGetValue(resolved, out var previous))
                        {
                            if (parent == null && previous.ParentMeta == parentMeta && previous.ParentRequestPath == requestPath)
                                parent = previous.Parent;
                            if (previous.Id == stable)
                            {
                                identity.Id = previous.Id;
                                if (previous.BoundingVolume == canonicalBv) identity.BoundingVolume = previous.BoundingVolume;
                                if (previous.Transform == transform) identity.Transform = previous.Transform;
                                if (previous.Extension == ext) identity.Extension = previous.Extension;
                            }
                            else ForgetFreshUri(previous.Id, resolved);
                        }
                        if (parent == null) parent = new TileParent(requestPath, parentMeta);
                        identity.Parent = parent;
                        LinkedListNode<string> node;
                        if (identityNodes.TryGetValue(resolved, out node)) identityOrder.Remove(node);
                        else identityNodes[resolved] = identityOrder.AddLast(resolved);
                        if (node != null) { identityOrder.AddLast(node); resolved = node.Value; }
                        identities[resolved] = identity;
                        if (isLive) idToFreshUri[identity.Id] = resolved;
                        while (identities.Count > MaxIndexedIdentities)
                        {
                            string oldest = identityOrder.First.Value;
                            identityOrder.RemoveFirst(); identityNodes.Remove(oldest);
                            TileIdentity evicted;
                            identities.TryGetValue(oldest, out evicted);
                            if (identities.Remove(oldest)) indexEvictions++;
                            if (evicted != null) ForgetFreshUri(evicted.Id, oldest);
                        }
                    }
                }
                catch { }
            }
        }
        private void ForgetFreshUri(string id, string resolved)
        {
            if (idToFreshUri.TryGetValue(id, out var fresh) && fresh == resolved) idToFreshUri.Remove(id);
        }
        internal static bool TryParseBoundingVolume(string canonicalJson, out double cx, out double cy, out double cz, out double radius)
        {
            cx = cy = cz = radius = 0.0;
            if (string.IsNullOrEmpty(canonicalJson)) return false;
            int idx;
            double[] v;
            if ((idx = canonicalJson.IndexOf("\"box\":[", StringComparison.Ordinal)) >= 0)
            {
                if (!TryParseNumbers(canonicalJson, idx + 7, 12, out v)) return false;
                cx = v[0]; cy = v[1]; cz = v[2];
                double ax = v[3] * v[3] + v[4] * v[4] + v[5] * v[5];
                double bx = v[6] * v[6] + v[7] * v[7] + v[8] * v[8];
                double gx = v[9] * v[9] + v[10] * v[10] + v[11] * v[11];
                radius = Math.Sqrt(ax + bx + gx);
                return true;
            }
            if ((idx = canonicalJson.IndexOf("\"sphere\":[", StringComparison.Ordinal)) >= 0)
            {
                if (!TryParseNumbers(canonicalJson, idx + 10, 4, out v)) return false;
                cx = v[0]; cy = v[1]; cz = v[2]; radius = Math.Max(0.0, v[3]);
                return true;
            }
            if ((idx = canonicalJson.IndexOf("\"region\":[", StringComparison.Ordinal)) >= 0)
            {
                if (!TryParseNumbers(canonicalJson, idx + 10, 6, out v)) return false;
                double midLat = (v[1] + v[3]) * 0.5, midLon = (v[0] + v[2]) * 0.5, midH = (v[4] + v[5]) * 0.5;
                LatLonRadHeightToEcef(midLat, midLon, midH, out cx, out cy, out cz);
                double ex, ey, ez;
                LatLonRadHeightToEcef(v[3], v[2], v[5], out ex, out ey, out ez);
                double dx = ex - cx, dy = ey - cy, dz = ez - cz;
                radius = Math.Sqrt(dx * dx + dy * dy + dz * dz);
                return true;
            }
            return false;
        }
        private static bool TryParseNumbers(string s, int start, int count, out double[] values)
        {
            values = new double[count];
            int end = s.IndexOf(']', start);
            if (end < 0) return false;
            string[] parts = s.Substring(start, end - start).Split(',');
            if (parts.Length < count) return false;
            for (int i = 0; i < count; i++)
                if (!double.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out values[i])) return false;
            return true;
        }
        internal static void LatLonHeightToEcef(double latDeg, double lonDeg, double h, out double x, out double y, out double z)
        {
            LatLonRadHeightToEcef(latDeg * Math.PI / 180.0, lonDeg * Math.PI / 180.0, h, out x, out y, out z);
        }
        private static void LatLonRadHeightToEcef(double latRad, double lonRad, double h, out double x, out double y, out double z)
        {
            const double a = 6378137.0, e2 = 0.00669437999014;
            double sinLat = Math.Sin(latRad), cosLat = Math.Cos(latRad), sinLon = Math.Sin(lonRad), cosLon = Math.Cos(lonRad);
            double n = a / Math.Sqrt(1.0 - e2 * sinLat * sinLat);
            x = (n + h) * cosLat * cosLon;
            y = (n + h) * cosLat * sinLon;
            z = (n * (1.0 - e2) + h) * sinLat;
        }
        /// <summary>Records every object's direct members as raw JSON text, so tile key order and nesting do not matter. Returns the index after the value.</summary>
        private static int ScanValue(string s, int i, List<Dictionary<string, string>> objects)
        {
            i = SkipWs(s, i);
            if (s[i] == '"') return SkipString(s, i);
            if (s[i] == '[')
            {
                i = SkipWs(s, i + 1); if (s[i] == ']') return i + 1;
                while (true) { i = SkipWs(s, ScanValue(s, i, objects)); if (s[i++] == ']') return i; }
            }
            if (s[i] == '{')
            {
                var members = new Dictionary<string, string>(StringComparer.Ordinal);
                i = SkipWs(s, i + 1); if (s[i] == '}') { objects.Add(members); return i + 1; }
                while (true)
                {
                    int k = i = SkipWs(s, i); i = SkipString(s, i); string name = s.Substring(k + 1, i - k - 2);
                    i = SkipWs(s, SkipWs(s, i) + 1);   // past ':'
                    int v = i; i = ScanValue(s, i, objects); members[name] = s.Substring(v, i - v);
                    i = SkipWs(s, i); if (s[i++] == '}') { objects.Add(members); return i; }
                }
            }
            while (i < s.Length && ",]}".IndexOf(s[i]) < 0 && !char.IsWhiteSpace(s[i])) i++;
            return i;
        }
        private static int SkipWs(string s, int i) { while (char.IsWhiteSpace(s[i])) i++; return i; }
        private static int SkipString(string s, int i) { for (i++; s[i] != '"'; i++) if (s[i] == '\\') i++; return i + 1; }
        private static string CanonicalJson(string json)
        {
            var result = new StringBuilder(); bool quoted = false, escaped = false;
            foreach (char ch in json) { if (quoted) { result.Append(ch); if (escaped) escaped = false; else if (ch == '\\') escaped = true; else if (ch == '"') quoted = false; } else if (ch == '"') { quoted = true; result.Append(ch); } else if (!char.IsWhiteSpace(ch)) result.Append(ch); }
            return result.ToString();
        }
        private static string FastHash(byte[] bytes)
        {
            unchecked { uint h = 2166136261; int step = Math.Max(1, bytes.Length / 4096); for (int i = 0; i < bytes.Length; i += step) h = (h ^ bytes[i]) * 16777619; return h.ToString("x8", CultureInfo.InvariantCulture); }
        }
        public void Dispose() => Dispose(false);
        internal void Dispose(bool quitting)
        {
            lock (gate)
            {
                if (_stopping) return;
                _stopping = true;
            }
            if (quitting) StopFlushTimer();
            lock (queueGate) { Monitor.PulseAll(queueGate); }
            HttpWebRequest[] activeRequests;
            lock (requestGate) { activeRequests = requests.ToArray(); requests.Clear(); }
            foreach (var request in activeRequests) try { request.Abort(); } catch { }
            HttpListenerContext[] activeContexts;
            lock (contextGate) { activeContexts = contexts.ToArray(); contexts.Clear(); }
            try
            {
                if (quitting) listener.Abort();
                else listener.Close();
            }
            catch { }
            foreach (var context in activeContexts) try { context.Response.Close(); } catch { }
            lock (placeGate)
            {
                if (activePlaceDirectory == directory && !quitting) FlushPlaceLocked();
                if (liveCache == this) { liveCache = null; totalVersion++; totalScanTicks = 0; }
            }
        }
    }
}
