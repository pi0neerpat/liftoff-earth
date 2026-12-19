using System;
using System.Collections;
using System.Globalization;
using System.IO;
using UnityEngine;

namespace LiftoffPassthru
{
    /// <summary>
    /// F10 runs a one-key check of the whole chain with real Liftoff (in a free flight, hands off the sticks): launch spot
    /// on the tiles, ground gate, drone resting on tile colliders, pose rate, goggles camera, a control run with the
    /// colliders withheld (the drone must fall, proving the resting check can fail), and recovery. Results go to
    /// autotest/results.log next to the Assets folder, screenshots to autotest/shots.
    /// </summary>
    internal sealed class SelfTest : MonoBehaviour
    {
        private string _dir, _log;
        private int _pass, _fail;
        internal static bool Running;
        private bool _running;

        private void Awake()
        {
            _dir = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "autotest"));
            _log = Path.Combine(_dir, "results.log");
        }

        private void Update()
        {
            if (!_running && Input.GetKeyDown(KeyCode.F10)) StartCoroutine(Run());
        }

        private void Log(string line)
        {
            Debug.Log("TEST " + ViewerKey.Mask(line));
            try { Directory.CreateDirectory(_dir); File.AppendAllText(_log, $"[{DateTime.Now:HH:mm:ss.fff}] {ViewerKey.Mask(line)}{Environment.NewLine}"); } catch { }
        }

        /// <summary>Map link parsing: pure string work, so it runs before anything needs Liftoff.</summary>
        private void MapLinkCases()
        {
            void Case(string what, string url, PlaceController.MapLink want, double wantLat = double.NaN, double wantLon = double.NaN)
            {
                var got = PlaceController.ParseMapLink(url, out double la, out double lo, out string detail);
                bool ok = got == want && (double.IsNaN(wantLat) || (Math.Abs(la - wantLat) < 1e-6 && Math.Abs(lo - wantLon) < 1e-6));
                Expect("map link: " + what, ok, $"{got} {la:0.####},{lo:0.####} {detail}");
            }
            var C = PlaceController.MapLink.Coordinates;
            Case("pin wins over the view centre", "https://www.google.com/maps/place/Eiffel+Tower/@48.85,2.29,17z/data=!4m6!3m5!1s0x0:0x0!8m2!3d48.8584!4d2.2945!16s", C, 48.8584, 2.2945);
            Case("query wins over the view centre", "https://www.google.com/maps/search/35.6895,+139.6917/@35.0,139.0,12z?query=35.6895%2C139.6917", C, 35.6895, 139.6917);
            Case("percent-encoded pin", "https://www.google.com/maps/place/x/data=%213d-33.8568%214d151.2153", C, -33.8568, 151.2153);
            Case("view centre only", "https://www.google.co.uk/maps/@51.5007,-0.1246,15z", C, 51.5007, -0.1246);
            Case("no scheme", "google.com/maps/@40.6892,-74.0445,16z", C, 40.6892, -74.0445);
            Case("place name, no coordinates, is geocoded", "https://www.google.com/maps/place/Big+Ben/@51.5,-0.12,15z", PlaceController.MapLink.Text);
            Case("latitude out of range", "https://www.google.com/maps/@91,0,12z", PlaceController.MapLink.Invalid);
            Case("NaN", "https://www.google.com/maps/search/?api=1&query=NaN,0", PlaceController.MapLink.Invalid);
            Case("infinity", "https://www.google.com/maps/search/?api=1&query=Infinity,0", PlaceController.MapLink.Invalid);
            Case("exponent overflow", "https://www.google.com/maps/@1e400,0,12z", PlaceController.MapLink.Invalid);
            Case("http is refused", "http://www.google.com/maps/@48.85,2.29,12z", PlaceController.MapLink.Unsupported);
            Case("unrelated host with a pin", "https://evil.example/maps/data=!3d48.8!4d2.2", PlaceController.MapLink.Unsupported);
            Case("look-alike host", "https://google.com.evil.example/maps/@48.85,2.29,12z", PlaceController.MapLink.Unsupported);
            Case("malformed URL", "https://www.google.com:99999/maps/@48.85,2.29", PlaceController.MapLink.Unsupported);
            Case("short link is not followed", "https://maps.app.goo.gl/abc123", PlaceController.MapLink.ShortLink);
            Case("Google link with nothing to read", "https://www.google.com/maps", PlaceController.MapLink.NoCoordinates);
            Case("plain text is not a link", "10 Downing Street", PlaceController.MapLink.None);
            Expect("typed NaN pair is rejected locally", PlaceController.ParsePair("nan, 3", out _, out _) < 0, "-1 wanted");
            Expect("typed 95, 10 is rejected locally", PlaceController.ParsePair("95, 10", out _, out _) < 0, "-1 wanted");
            Expect("typed address is not coordinates", PlaceController.ParsePair("221B Baker Street", out _, out _) == 0, "0 wanted");
        }

        private void Expect(string what, bool ok, string actual)
        {
            if (ok) _pass++; else _fail++;
            Log($"{(ok ? "PASS" : "FAIL")} expect {what} (actual {actual})");
        }

        private static string V(Vector3 v) => string.Format(CultureInfo.InvariantCulture, "({0:0.00},{1:0.00},{2:0.00})", v.x, v.y, v.z);

        private IEnumerator Shot(string name)
        {
            yield return new WaitForEndOfFrame();
            string dir = Path.Combine(_dir, "shots");
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, $"{DateTime.Now:HHmmss}_{name}.png");
            ScreenCapture.CaptureScreenshot(path);
            yield return new WaitForSeconds(0.5f);
            Log($"OK shot {name} -> {path}");
        }

        private static bool Pos(Link link, out Vector3 p) { p = default; return link.Latest != null && link.SamplePose(out p, out _); }

        private IEnumerator Run()
        {
            _running = Running = true; _pass = _fail = 0;
            var link = Link.Instance;
            var ws = FindObjectOfType<WorldStream>();
            var cam = FlightCamera.Instance;
            Log($"=== viewer self-test, Unity {Application.unityVersion} ===");
            Expect("Google Maps pin URL uses !3d/!4d coordinates", PlaceController.TryParseMapUrl("https://www.google.com/maps/place/test/data=!3d48.8584!4d2.2945", out var pinLat, out var pinLon) && Math.Abs(pinLat - 48.8584) < 1e-6 && Math.Abs(pinLon - 2.2945) < 1e-6, $"{pinLat:0.####}, {pinLon:0.####}");
            Expect("Google Maps camera @ coordinates parse", PlaceController.TryParseMapUrl("https://www.google.com/maps/@-33.8688,151.2093,12z", out var camLat, out var camLon) && Math.Abs(camLat + 33.8688) < 1e-6 && Math.Abs(camLon - 151.2093) < 1e-6, $"{camLat:0.####}, {camLon:0.####}");
            Expect("Google Maps coordinate query parses", PlaceController.TryParseMapUrl("https://www.google.com/maps/search/?api=1&query=35.6895%2C139.6917", out var qLat, out var qLon) && Math.Abs(qLat - 35.6895) < 1e-6 && Math.Abs(qLon - 139.6917) < 1e-6, $"{qLat:0.####}, {qLon:0.####}");
            Expect("invalid Google Maps latitude is rejected", !PlaceController.TryParseMapUrl("https://www.google.com/maps/@91,0,12z", out _, out _), "rejected");
            MapLinkCases();
            if (!link || !ws || !cam || WorldTiles.Instance == null || WorldTiles.Instance.Tileset == null)
            {
                Log("FAIL needs the Google tile world (key set, tiles loaded) and Liftoff in a free flight");
                _running = Running = false; yield break;
            }
            Expect("Liftoff answers", link.LiftoffAlive, link.LiftoffStatus);
            if (!link.LiftoffAlive) { _running = Running = false; yield break; }
            Expect("Liftoff is in a flight", link.LiftoffState != Wire.StateMenu, link.LiftoffStatus);
            if (link.LiftoffState == Wire.StateMenu) { _running = Running = false; yield break; }

            // Ground under the map origin, then link at a found launch spot.
            float t0 = Time.unscaledTime;
            while (Time.unscaledTime - t0 < 30f && !WorldTiles.GroundAt(0f, 0f, out _)) yield return null;
            Expect("tile ground under the map origin within 30 s", WorldTiles.GroundAt(0f, 0f, out _), $"{Time.unscaledTime - t0:0.0} s");
            yield return PlaceController.Instance.Settle();
            bool spot = PlaceController.FindLaunchSpot(out var pad);
            Expect("a launch spot on open ground", spot, spot ? V(pad) : "none");
            if (!spot) { _running = Running = false; yield break; }

            if (link.LinkRequested) { link.DoUnlink("self-test"); yield return new WaitForSeconds(1f); }
            link.DoLink(pad, 0f);
            t0 = Time.unscaledTime;
            while (Time.unscaledTime - t0 < 40f && !link.Spawned) yield return null;
            Expect("drone released onto the pad within 40 s", link.Spawned, $"{Time.unscaledTime - t0:0.0} s, ground: {ws.GroundWhy}");
            if (!link.Spawned) { _running = Running = false; yield break; }
            yield return new WaitForSeconds(3f);

            // Resting on the tile ground: height above the pad and speed over 2 s.
            int poses0 = link.PoseCount; float t1 = Time.unscaledTime; float maxSpeed = 0f;
            while (Time.unscaledTime - t1 < 2f) { if (link.Latest != null) maxSpeed = Mathf.Max(maxSpeed, link.Latest.Vel.magnitude); yield return null; }
            float rate = (link.PoseCount - poses0) / (Time.unscaledTime - t1);
            Expect("pose rate near Liftoff's 100 Hz", rate > 60f, $"{rate:0} /s");
            // The launch hold: a little above the pad, frozen until throttle is applied.
            Pos(link, out var held);
            float heldAbove = held.y - pad.y;
            Expect("drone waits 1.2 to 1.8 m above the pad and does not fall until throttle", heldAbove > 1.2f && heldAbove < 1.8f && maxSpeed < 0.3f, $"{heldAbove:0.00} m above the pad, |v| max {maxSpeed:0.00} m/s, Liftoff: {link.LiftoffStatus}");
            Expect("ground reported ready while held", ws.GroundReady, ws.GroundWhy);
            yield return Shot("held");

            // The test cannot move the throttle stick: ask Liftoff to release the hold, then the drone settles on the ground.
            link.SendSettings(("ForceLaunch", DateTime.Now.Ticks.ToString(CultureInfo.InvariantCulture)));
            yield return new WaitForSeconds(4f);
            maxSpeed = 0f; t1 = Time.unscaledTime;
            while (Time.unscaledTime - t1 < 1.5f) { if (link.Latest != null) maxSpeed = Mathf.Max(maxSpeed, link.Latest.Vel.magnitude); yield return null; }
            Pos(link, out var rest);
            float above = rest.y - pad.y;
            Expect("after release the drone rests on the tile ground (-0.3 to 0.6 m from the pad, still)", above > -0.3f && above < 0.6f && maxSpeed < 0.3f, $"{above:0.00} m above the pad, |v| max {maxSpeed:0.00} m/s");
            yield return Shot("resting");

            // Goggles: the viewer camera sits on Liftoff's camera pose.
            bool on = cam.SetGoggles(true);
            Expect("goggles on", on, on ? "on" : "refused");
            yield return new WaitForSeconds(1f);
            var main = Camera.main;
            if (main && link.Latest != null && Pos(link, out var dp))
            {
                var s = link.Latest;
                link.SamplePose(out _, out var rot);
                float err = Vector3.Distance(main.transform.position, dp + rot * s.CamPos);
                Expect("goggles camera sits on Liftoff's camera (within 0.3 m)", err < 0.3f, $"{err:0.000} m");
            }
            yield return Shot("goggles");
            cam.SetGoggles(false);

            // Control: withhold the colliders; Liftoff drops them and the drone must fall.
            WorldStream.Withhold = true;
            yield return new WaitForSeconds(4f);
            Pos(link, out var fell);
            Expect("control: with the tile colliders withheld the drone falls (proves the resting check can fail)", rest.y - fell.y > 1f, $"fell {rest.y - fell.y:0.0} m");
            WorldStream.Withhold = false;

            // Recovery: colliders back, drone back on the pad.
            link.Send(Wire.Reset);
            t0 = Time.unscaledTime;
            bool back = false;
            while (Time.unscaledTime - t0 < 20f)
            {
                yield return new WaitForSeconds(0.5f);
                if (Pos(link, out var q) && Vector3.Distance(q, pad + Vector3.up * 1.5f) < 0.7f && link.Latest.Vel.magnitude < 0.5f) { back = true; break; }
            }
            Pos(link, out var after);
            Expect("recovery: drone back above the pad, held, after the colliders return and a reset", back, $"{V(after)} vs 1.5 m above pad {V(pad)}");
            yield return Shot("recovered");

            Log($"=== {_pass} passed, {_fail} failed ===");
            _running = Running = false;
        }
    }
}
