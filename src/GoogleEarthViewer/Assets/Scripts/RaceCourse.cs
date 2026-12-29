using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using UnityEngine;

namespace LiftoffPassthru
{
    [Serializable]
    public sealed class RaceGateData
    {
        public Vector3 position;
        public float yaw, pitch;
        public float width = 8f, height = 6f;
        public bool isStartFinish;
        public bool isStart, isFinish;
        public bool isPortal;

        internal Quaternion Rotation => Quaternion.Euler(pitch, yaw, 0f);
    }

    [Serializable]
    public sealed class RaceCourseData
    {
        public string id, name, lastEditedUtc;
        public long lastEditedTicks;
        public bool isLap = true, hasExplicitMode;
        public double lat, lon;
        public bool isMoon;
        public float bestLapSeconds;
        public List<RaceGateData> gates = new List<RaceGateData>();
    }

    [Serializable]
    public sealed class RacePlaceFile
    {
        public int version = 2;
        public double lat, lon;
        public bool isMoon;
        public string activeRaceId;
        public List<RaceCourseData> races = new List<RaceCourseData>();
    }

    public static class RaceCourseStore
    {
        private static string CoursePath(double lat, double lon, bool isMoon = false)
        {
            return Path.Combine(Path.GetDirectoryName(ViewerKey.ConfigPath), "courses",
                (isMoon ? "moon_" : "") + lat.ToString("F4", CultureInfo.InvariantCulture) + "_" +
                lon.ToString("F4", CultureInfo.InvariantCulture) + ".json");
        }

        public static RaceCourseData Load(double lat, double lon)
        {
            var place = LoadPlace(lat, lon);
            return place?.races.Find(race => race.id == place.activeRaceId);
        }

        public static RacePlaceFile LoadPlace(double lat, double lon, bool isMoon = false)
        {
            try
            {
                string path = CoursePath(lat, lon, isMoon);
                if (!File.Exists(path)) return null;
                string json = File.ReadAllText(path);
                var place = DecodePlace(json, lat, lon, isMoon, File.GetLastWriteTimeUtc(path), out bool legacy);
                if (legacy && !UiTourRunner.SuppressDiskWrites) SavePlace(place);
                return place;
            }
            catch (Exception e)
            {
                Debug.LogWarning("Could not load race course: " + e.Message);
                return null;
            }
        }

        internal static RacePlaceFile DecodePlace(string json, double lat, double lon, bool isMoon,
            DateTime fileTime, out bool migrated)
        {
            var place = JsonUtility.FromJson<RacePlaceFile>(json) ?? new RacePlaceFile();
            migrated = (place.races == null || place.races.Count == 0) &&
                (json.Contains("\"gates\"") || json.Contains("\"name\""));
            if (migrated)
            {
                var old = JsonUtility.FromJson<RaceCourseData>(json) ?? new RaceCourseData();
                old.lastEditedUtc = fileTime.ToString("O", CultureInfo.InvariantCulture);
                place.races = new List<RaceCourseData> { old };
                place.activeRaceId = old.id;
            }
            place.lat = lat;
            place.lon = lon;
            place.isMoon = isMoon;
            NormalizePlace(place, fileTime);
            return place;
        }

        private static void NormalizePlace(RacePlaceFile place, DateTime fileTime)
        {
            place.version = 2;
            place.races = place.races ?? new List<RaceCourseData>();
            place.races.RemoveAll(race => race == null);
            var ids = new HashSet<string>();
            for (int i = 0; i < place.races.Count; i++)
            {
                var race = place.races[i];
                if (string.IsNullOrEmpty(race.id) || !ids.Add(race.id))
                {
                    string seed = string.Format(CultureInfo.InvariantCulture, "{0}:{1:F4}:{2:F4}:{3}",
                        place.isMoon, place.lat, place.lon, i);
                    using (var hash = System.Security.Cryptography.MD5.Create())
                        race.id = new Guid(hash.ComputeHash(System.Text.Encoding.UTF8.GetBytes(seed))).ToString("N");
                    if (!ids.Add(race.id))
                    {
                        race.id = Guid.NewGuid().ToString("N");
                        ids.Add(race.id);
                    }
                }
                NormalizeRace(race, place.lat, place.lon, place.isMoon, fileTime);
            }
            Sort(place);
            if (!ids.Contains(place.activeRaceId))
                place.activeRaceId = place.races.Count == 0 ? null : place.races[0].id;
        }

        public static bool SavePlace(RacePlaceFile place)
        {
            if (place == null) return false;
            string temp = null;
            try
            {
                NormalizePlace(place, DateTime.UtcNow);
                if (UiTourRunner.SuppressDiskWrites) return true;
                string path = CoursePath(place.lat, place.lon, place.isMoon);
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                File.WriteAllText(temp, JsonUtility.ToJson(place, true));
                if (File.Exists(path)) File.Replace(temp, path, null);
                else File.Move(temp, path);
                return true;
            }
            catch (Exception e)
            {
                Debug.LogWarning("Could not save race courses: " + e.Message);
                if (temp != null)
                {
                    try { File.Delete(temp); }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
                return false;
            }
        }

        internal static void Touch(RaceCourseData race)
        {
            var now = DateTime.UtcNow;
            race.lastEditedUtc = now.ToString("O", CultureInfo.InvariantCulture);
            race.lastEditedTicks = now.Ticks;
        }

        internal static void SetRaceLapMode(RaceCourseData race, bool isLap)
        {
            race.isLap = isLap;
            race.hasExplicitMode = true;
            NormalizeMode(race);
        }

        private static void NormalizeRace(RaceCourseData race, double lat, double lon, bool isMoon, DateTime fileTime)
        {
            if (race == null) return;
            if (string.IsNullOrEmpty(race.id)) race.id = Guid.NewGuid().ToString("N");
            if (string.IsNullOrWhiteSpace(race.name)) race.name = "Race";
            race.lat = lat;
            race.lon = lon;
            race.isMoon = isMoon;
            if (!Finite(race.bestLapSeconds)) race.bestLapSeconds = 0f;
            race.gates = race.gates ?? new List<RaceGateData>();
            race.gates.RemoveAll(gate => gate == null || !Finite(gate.position.x) ||
                !Finite(gate.position.y) || !Finite(gate.position.z) || !Finite(gate.yaw) ||
                !Finite(gate.pitch) || !Finite(gate.width) || !Finite(gate.height) || gate.width <= 0f || gate.height <= 0f);
            NormalizeRoles(race.gates);
            if (!race.hasExplicitMode)
            {
                race.isLap = race.gates.FindIndex(gate => gate.isStart) == race.gates.FindIndex(gate => gate.isFinish);
                race.hasExplicitMode = true;
            }
            NormalizeMode(race);
            if (!DateTime.TryParse(race.lastEditedUtc, CultureInfo.InvariantCulture,
                    DateTimeStyles.RoundtripKind, out var edited))
                edited = race.lastEditedTicks > 0 && race.lastEditedTicks <= DateTime.MaxValue.Ticks
                    ? new DateTime(race.lastEditedTicks, DateTimeKind.Utc) : fileTime;
            edited = edited.ToUniversalTime();
            race.lastEditedUtc = edited.ToString("O", CultureInfo.InvariantCulture);
            race.lastEditedTicks = edited.Ticks;
        }

        internal static void NormalizeMode(RaceCourseData race)
        {
            int start = race.gates.FindIndex(gate => gate.isStart);
            if (start < 0) return;
            int finish = race.gates.FindIndex(gate => gate.isFinish);
            if (race.isLap) finish = start;
            else if (race.gates.Count >= 2 && finish == start) finish = start == race.gates.Count - 1 ? 0 : race.gates.Count - 1;
            if (!race.isLap && finish >= 0) race.gates[finish].isPortal = false;
            for (int i = 0; i < race.gates.Count; i++)
            {
                race.gates[i].isStart = i == start;
                race.gates[i].isFinish = i == finish;
                race.gates[i].isStartFinish = i == start && i == finish;
            }
        }

        internal static void Sort(RacePlaceFile place) => place.races.Sort((a, b) => b.lastEditedTicks.CompareTo(a.lastEditedTicks));

        internal static void NormalizeRoles(List<RaceGateData> gates)
        {
            if (gates.Count == 0) return;
            int start = gates.FindIndex(gate => gate.isStart);
            int finish = gates.FindIndex(gate => gate.isFinish);
            if (start < 0 && finish < 0)
                start = Mathf.Max(0, gates.FindIndex(gate => gate.isStartFinish));
            if (start < 0) start = finish;
            if (finish < 0) finish = start;
            for (int i = 0; i < gates.Count; i++)
            {
                gates[i].isStart = i == start;
                gates[i].isFinish = i == finish;
                gates[i].isStartFinish = i == start && i == finish;
            }
        }

        public static bool Save(RaceCourseData course)
        {
            if (course == null) return false;
            var place = LoadPlace(course.lat, course.lon, course.isMoon) ?? new RacePlaceFile
            { lat = course.lat, lon = course.lon, isMoon = course.isMoon };
            if (string.IsNullOrEmpty(course.id)) course.id = place.activeRaceId ?? Guid.NewGuid().ToString("N");
            int index = place.races.FindIndex(race => race.id == course.id);
            if (index < 0) place.races.Add(course);
            else place.races[index] = course;
            place.activeRaceId = course.id;
            Touch(course);
            return SavePlace(place);
        }

        public static bool Delete(double lat, double lon)
        {
            if (UiTourRunner.SuppressDiskWrites) return true;
            try
            {
                File.Delete(CoursePath(lat, lon));
                return true;
            }
            catch (Exception e)
            {
                Debug.LogWarning("Could not delete race course: " + e.Message);
                return false;
            }
        }

        public static bool Exists(double lat, double lon)
        {
            try { return File.Exists(CoursePath(lat, lon)); }
            catch (Exception) { return false; }
        }

        private static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
    }
}
