using UnityEngine;

namespace LiftoffPassthru
{
    internal sealed class RemoteDroneVisual : MonoBehaviour
    {
        public byte PeerId { get; private set; }
        public byte SlotIndex { get; private set; }
        public string Callsign { get; private set; }
        public ushort PingMs { get; private set; }
        public byte StateFlags { get; private set; }
        public bool IsStale { get; private set; }
        public Vector3 WorldPosition => transform.position;

        private GameObject _frame;
        private DroneTrail _trail;
        private Material _carbon, _metal, _accent, _disc;
        private readonly Transform[] _props = new Transform[4];

        public void Initialize(byte peerId, byte slotIndex, string callsign)
        {
            PeerId = peerId;
            Callsign = callsign;
            _frame = new GameObject("X-quad");
            _frame.transform.SetParent(transform, false);
            var tail = new GameObject("Remote trail");
            tail.transform.SetParent(transform, false);
            tail.transform.localPosition = new Vector3(0f, .01f, -.1f);
            _trail = tail.AddComponent<DroneTrail>();

            _carbon = MakeMaterial("Standard", new Color(.07f, .08f, .1f));
            _metal = MakeMaterial("Standard", new Color(.32f, .36f, .4f));
            _accent = MakeMaterial("Unlit/Color", Color.white);
            _disc = MakeMaterial("Sprites/Default", new Color(.72f, .81f, .9f, .28f));
            Tint(slotIndex);
            BuildFrame();
            SetStale(true);
        }

        private static Material MakeMaterial(string preferred, Color color)
        {
            var shader = Shader.Find(preferred);
            if (!shader) shader = Shader.Find("Unlit/Color");
            if (!shader) shader = Shader.Find("Standard");
            if (!shader) shader = Shader.Find("Sprites/Default");
            return shader ? new Material(shader) { color = color, hideFlags = HideFlags.HideAndDontSave } : null;
        }

        private Transform Part(string label, PrimitiveType shape, Vector3 position, Vector3 size, Material material)
        {
            var part = GameObject.CreatePrimitive(shape);
            var col = part.GetComponent<Collider>();
            if (col)
            {
                col.enabled = false;
                Destroy(col);
            }
            part.name = label;
            part.transform.SetParent(_frame.transform, false);
            part.transform.localPosition = position;
            part.transform.localScale = size;
            if (material) part.GetComponent<Renderer>().sharedMaterial = material;
            return part.transform;
        }

        private void BuildFrame()
        {
            const PrimitiveType box = PrimitiveType.Cube, cylinder = PrimitiveType.Cylinder;
            Part("Chassis", box, Vector3.zero, new Vector3(.043f, .024f, .114f), _carbon);
            Part("Top plate", box, Vector3.up * .014f, new Vector3(.045f, .004f, .1f), _metal);
            Part("Battery", box, Vector3.up * .031f, new Vector3(.036f, .03f, .078f), _carbon);
            Part("Camera", box, new Vector3(0, .009f, .059f), Vector3.one * .025f, _metal);
            Part("Lens", cylinder, new Vector3(0, .009f, .073f), new Vector3(.018f, .004f, .018f), _carbon)
                .localRotation = Quaternion.Euler(90f, 0, 0);
            Part("Beacon", PrimitiveType.Sphere, new Vector3(0, .023f, -.053f), Vector3.one * .021f, _accent);
            for (int side = -1; side <= 1; side += 2)
                Part("LED", box, new Vector3(side * .022f, 0, 0), new Vector3(.002f, .007f, .085f), _accent);

            // Approximate 220 mm wheelbase, clockwise around the frame from front left.
            for (int i = 0; i < 4; i++)
            {
                var axis = Quaternion.Euler(0, i * 90f - 45f, 0);
                var end = axis * Vector3.forward * .11f;
                Part("Arm", box, end * .5f, new Vector3(.014f, .006f, .11f), _carbon).localRotation = axis;
                Part("Motor", cylinder, end + Vector3.up * .01f, new Vector3(.027f, .01f, .027f), _metal);
                var prop = Part("Prop", cylinder, end + Vector3.up * .023f, new Vector3(.127f, .001f, .127f), _disc);
                var blade = Part("Blade", box, Vector3.zero, new Vector3(.008f, .002f, .12f), _carbon);
                blade.SetParent(prop, true);
                blade.localPosition = Vector3.zero;
                _props[i] = prop;
            }
        }

        private void Tint(byte slotIndex)
        {
            SlotIndex = slotIndex;
            if (_accent) _accent.color = DroneTrail.ColorForPlayer(slotIndex);
            _trail.SetPlayerIndex(slotIndex);
        }

        public void SetMeta(string callsign, ushort pingMs, byte stateFlags, byte slotIndex)
        {
            Callsign = callsign;
            PingMs = pingMs;
            StateFlags = stateFlags;
            if (slotIndex != SlotIndex) Tint(slotIndex);
        }

        private static bool Finite(float n) => !float.IsNaN(n) && !float.IsInfinity(n);

        public void ApplyPose(Vector3 pos, Quaternion rot, float[] rpm, bool jumped)
        {
            if (!Finite(pos.x) || !Finite(pos.y) || !Finite(pos.z))
            {
                SetStale(true);
                return;
            }
            float norm = Quaternion.Dot(rot, rot);
            transform.SetPositionAndRotation(pos, Finite(norm) && norm > 1e-12f ? rot.normalized : Quaternion.identity);
            if (jumped) _trail.ClearTrail();
            UpdateTrail();
            for (int i = 0; i < _props.Length; i++)
            {
                if (rpm == null || i >= rpm.Length || !Finite(rpm[i])) continue;
                float speed = Mathf.Min(Mathf.Abs(rpm[i]), ViewerSettings.PropRpmCap);
                _props[i].Rotate(Vector3.up, speed * 6f * Time.deltaTime * (i % 2 == 0 ? 1f : -1f));
            }
        }

        public void SetStale(bool stale)
        {
            if (IsStale == stale) return;
            IsStale = stale;
            _frame.SetActive(!stale);
            _trail.ClearTrail();
            UpdateTrail();
        }

        private void UpdateTrail()
        {
            _trail.Renderer.enabled = !IsStale;
            _trail.Renderer.emitting = !IsStale;
        }

        private void OnDestroy()
        {
            if (_carbon) Destroy(_carbon);
            if (_metal) Destroy(_metal);
            if (_accent) Destroy(_accent);
            if (_disc) Destroy(_disc);
        }
    }
}
