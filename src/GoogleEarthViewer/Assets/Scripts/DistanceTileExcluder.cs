using CesiumForUnity;
using UnityEngine;

namespace LiftoffPassthru
{
    /// <summary>
    /// Dynamic distance-first loader: restricts Cesium tile traversal and physics-mesh baking to expanding
    /// horizontal rings around the current focus point so nearby street-level tiles finish before distant areas.
    /// </summary>
    internal sealed class DistanceTileExcluder : CesiumTileExcluder
    {
        private static readonly float[] StageRadii = { 220f, 650f, 1600f, 3500f };
        private static readonly float[] StageMaxSeconds = { 12f, 5f, 6f };
        private static readonly Bounds OriginBounds = new Bounds(Vector3.zero,
            new Vector3(MapBoundary.HalfExtent * 2f, 40000f, MapBoundary.HalfExtent * 2f));

        private int _stage;
        private bool _keepOrigin;
        private Bounds _allowedBounds;
        private float _focusX, _focusY, _focusZ;
        private float _stageStartedAt;
        private int _stageFrame;
        private bool _stageSawIncomplete;

        internal bool Active => !IsFullRange;
        internal bool IsFullRange => _stage >= StageRadii.Length - 1;
        internal float SteadyRadius { get; set; } = StageRadii[StageRadii.Length - 1];
        internal float CurrentRadius => IsFullRange ? SteadyRadius : StageRadii[_stage];
        internal int Stage => _stage;
        internal static int StageCount => StageRadii.Length;

        internal void ResetForPlaceLoad(float focusX = 0f, float focusZ = 0f, float focusY = 0f)
        {
            _stage = 0;
            _stageStartedAt = Time.unscaledTime;
            _stageFrame = Time.frameCount;
            _stageSawIncomplete = false;
            SetFocus(focusX, focusZ, focusY);
        }

        internal void SetFocus(float focusX, float focusZ, float focusY = 0f)
        {
            _focusX = focusX;
            _focusY = focusY;
            _focusZ = focusZ;
            float r = CurrentRadius;
            _keepOrigin = IsFullRange && Mathf.Abs(focusX) <= MapBoundary.HalfExtent &&
                          Mathf.Abs(focusZ) <= MapBoundary.HalfExtent;
            if (!float.IsInfinity(r))
                _allowedBounds = new Bounds(new Vector3(focusX, _focusY, focusZ), new Vector3(r * 2f, 40000f, r * 2f));
        }

        /// <summary>Advances rings as each distance band finishes. Returns true only on the frame full range unlocks.</summary>
        internal bool Tick(float loadProgress, bool hasLocalGround)
        {
            if (!Active) return false;
            bool traversed = Time.frameCount > _stageFrame + 1;
            if (traversed && loadProgress < 95f) _stageSawIncomplete = true;
            float elapsed = Time.unscaledTime - _stageStartedAt;
            bool advance = _stage == 0
                ? (hasLocalGround && loadProgress >= 95f && _stageSawIncomplete) ||
                  (hasLocalGround && Time.frameCount > _stageFrame + 2 && loadProgress >= 99.99f && elapsed >= 0.4f) ||
                  elapsed >= StageMaxSeconds[0]
                : (Time.frameCount > _stageFrame + 2 && loadProgress >= 92f && (_stageSawIncomplete || elapsed >= 0.4f)) ||
                  elapsed >= StageMaxSeconds[_stage];
            if (!advance) return false;

            _stage++;
            _stageStartedAt = Time.unscaledTime;
            _stageFrame = Time.frameCount;
            _stageSawIncomplete = false;
            SetFocus(_focusX, _focusZ, _focusY);
            return IsFullRange;
        }

        public override bool ShouldExclude(Cesium3DTile tile)
        {
            if (ViewerBoot.IsQuitting) return true;
            if (float.IsInfinity(CurrentRadius)) return false;
            Bounds b = tile.bounds;
            if (b.size == Vector3.zero) return false;
            return !b.Intersects(_allowedBounds) && (!_keepOrigin || !b.Intersects(OriginBounds));
        }
    }
}
