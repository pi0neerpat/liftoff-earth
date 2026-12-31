using System.Collections.Generic;
using UnityEngine;

namespace LiftoffPassthru
{
    internal sealed class RemoteDroneManager : MonoBehaviour
    {
        public static RemoteDroneManager Instance { get; private set; }
        private const double StaleTimeoutSec = 3.0;
        private readonly List<RemoteDroneVisual> _activeVisuals = new List<RemoteDroneVisual>();
        private readonly Dictionary<byte, RemoteDroneVisual> _byId = new Dictionary<byte, RemoteDroneVisual>();
        private readonly HashSet<byte> _seen = new HashSet<byte>();
        private readonly float[] _rpmBuffer = new float[4];
        public IReadOnlyList<RemoteDroneVisual> ActiveVisuals => _activeVisuals;

        private void Awake() => Instance = this;

        private void Update()
        {
            var session = MultiplayerSession.Instance;
            if (!session || !session.IsConnected || session.Role == MultiplayerRole.Offline)
            {
                Clear();
                return;
            }

            double now = Wire.Now();
            _seen.Clear();
            var peers = session.Peers;
            for (int i = 0; i < peers.Count; i++)
            {
                var peer = peers[i];
                if (peer == null || peer.IsLocal || peer.PeerId == session.LocalPeerId || !_seen.Add(peer.PeerId)) continue;
                if (!_byId.TryGetValue(peer.PeerId, out var visual))
                {
                    var drone = new GameObject("Remote drone " + peer.PeerId);
                    drone.transform.SetParent(transform, false);
                    visual = drone.AddComponent<RemoteDroneVisual>();
                    visual.Initialize(peer.PeerId, peer.SlotIndex, peer.Callsign);
                    _byId.Add(peer.PeerId, visual);
                    _activeVisuals.Add(visual);
                }
                visual.SetMeta(peer.Callsign, peer.PingMs, peer.StateFlags, peer.SlotIndex);
                bool stale = !peer.HasPose || now - peer.LastPoseLocalTime > StaleTimeoutSec ||
                    (peer.StateFlags & MpProtocol.Spectating) != 0 || (peer.StateFlags & MpProtocol.Linked) == 0;
                if (stale)
                {
                    visual.SetStale(true);
                    continue;
                }
                peer.SamplePose(now, out Vector3 pos, out Quaternion rot, out _, _rpmBuffer, out bool jumped);
                bool recovered = visual.IsStale;
                visual.SetStale(false);
                visual.ApplyPose(pos, rot, _rpmBuffer, jumped || recovered);
            }

            for (int i = _activeVisuals.Count - 1; i >= 0; i--)
            {
                var visual = _activeVisuals[i];
                if (_seen.Contains(visual.PeerId)) continue;
                _byId.Remove(visual.PeerId);
                _activeVisuals.RemoveAt(i);
                Destroy(visual.gameObject);
            }
        }

        private void Clear()
        {
            foreach (var visual in _activeVisuals)
                if (visual) Destroy(visual.gameObject);
            _activeVisuals.Clear();
            _byId.Clear();
        }

        private void OnDestroy()
        {
            if (Instance == this) Instance = null;
            Clear();
        }
    }
}
