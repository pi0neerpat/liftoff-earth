using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace LiftoffPassthru
{
    /// <summary>
    /// Finds the flying drone without touching Liftoff's obfuscated names. The physics body is the non-kinematic
    /// Rigidbody above the <see cref="Propeller"/> components (a readable type); the obfuscated drone object, which
    /// <see cref="DroneSpawnPoint.SetFrameToAdjustedHeight"/> needs, is found through that method's parameter type.
    /// </summary>
    internal static class DroneAccess
    {
        private static readonly MethodInfo SpawnMethod = typeof(DroneSpawnPoint).GetMethod("SetFrameToAdjustedHeight");

        private static readonly HashSet<string> MenuScenes = new HashSet<string> {
            "MainMenu", "LevelSelectMenu", "DroneSelector", "DroneEditor", "DroneHUDEditor", "ReplaySelectMenu",
            "MultiplayerMenu", "MultiplayerLeaderboards", "MultiplayerRegistration", "TutorialSelectMenu",
            "TournamentsLobby", "GettingStarted", "SplashScreen", "ButtonSetup", "RewiredInputSetup", "DroneSharingBackground" };

        public static bool InMenu()
        {
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                var s = SceneManager.GetSceneAt(i);
                if (s.isLoaded && MenuScenes.Contains(s.name)) return true;
            }
            return false;
        }

        /// <summary>Spawn points of the current flight (none in menus).</summary>
        public static DroneSpawnPoint[] FlightSpawns() => InMenu() ? new DroneSpawnPoint[0] : Object.FindObjectsOfType<DroneSpawnPoint>();

        /// <summary>The flying drone's rigidbody, or null (menus have a drone model without a body).</summary>
        public static Rigidbody FindBody()
        {
            if (InMenu()) return null;
            foreach (var f in Object.FindObjectsOfType<FramePart>())
            {
                var rb = f.GetComponentInParent<Rigidbody>();
                if (rb && !rb.isKinematic) return rb;
            }
            foreach (var p in Object.FindObjectsOfType<Propeller>())
            {
                var rb = p.GetComponentInParent<Rigidbody>();
                if (rb && !rb.isKinematic) return rb;
            }
            return null;
        }

        public static int PropellerCount(Rigidbody body) => body ? body.GetComponentsInChildren<PropellerPart>(true).Length : 0;

        /// <summary>
        /// The obfuscated drone object. It may not be a UnityEngine.Object, so look for a live script holding a reference
        /// to it (expensive: only call on demand).
        /// </summary>
        public static object FindDroneObject()
        {
            if (SpawnMethod == null) return null;
            var dt = SpawnMethod.GetParameters()[0].ParameterType;
            if (typeof(Object).IsAssignableFrom(dt)) return Object.FindObjectsOfType(dt).FirstOrDefault();
            foreach (var mb in Object.FindObjectsOfType<MonoBehaviour>())
                for (var t = mb.GetType(); t != null && t != typeof(MonoBehaviour); t = t.BaseType)
                    foreach (var f in t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                        if (dt.IsAssignableFrom(f.FieldType) && f.GetValue(mb) is object v) return v;
            return null;
        }

        /// <summary>Puts the drone on a spawn point the way Liftoff does (height offset for the frame, velocities zeroed).</summary>
        public static bool Respawn(DroneSpawnPoint sp)
        {
            var drone = FindDroneObject();
            if (drone == null || !sp) return false;
            SpawnMethod.Invoke(sp, new[] { drone });
            return true;
        }

        public static void TurtleFlip(Rigidbody body)
        {
            float yaw = body.rotation.eulerAngles.y;
            body.position += Vector3.up * 1.25f;
            body.rotation = Quaternion.Euler(0f, yaw, 0f);
            body.velocity = Vector3.zero;
            body.angularVelocity = Vector3.zero;
            body.WakeUp();
        }

        /// <summary>
        /// The camera the pilot looks through: Camera.main (even when it renders into a texture for Liftoff's lens
        /// effects), else the deepest enabled perspective camera that draws the Default layer.
        /// </summary>
        public static Camera ActiveCamera(System.Func<Camera, int> realMask)
        {
            var main = Camera.main;
            if (main && main.isActiveAndEnabled && !main.orthographic) return main;
            Camera best = null;
            foreach (var c in Camera.allCameras)
                if (!c.orthographic && (realMask(c) & 1) != 0 && (!best || c.depth > best.depth)) best = c;
            return best;
        }
    }
}
