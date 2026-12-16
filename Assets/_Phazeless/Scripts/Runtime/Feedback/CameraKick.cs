using UnityEngine;

namespace Phazeless.Feedback
{
    /// <summary>
    /// A short push of the picture, and only of the picture: the camera stands elsewhere while it
    /// draws and is back before anybody asks where it is. The mouse's aim is a ray from this
    /// camera, so a camera that really moved would turn a blow aside.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class CameraKick : MonoBehaviour
    {
        /// <summary>Metres it goes at the most, however many blows land together (at strength 1).</summary>
        public const float Furthest = 0.12f;
        /// <summary>Seconds until it is over.</summary>
        public const float Seconds = 0.22f;

        Vector3 _push;
        double _since = double.NegativeInfinity;
        Vector3 _home;
        bool _away;

        public int Kicks { get; private set; }

        /// <summary>Where the picture is taken from just now, relative to the camera.</summary>
        public Vector3 Offset
        {
            get
            {
                float t = (float)(Time.timeAsDouble - _since) / Seconds;
                if (!(t >= 0f) || t >= 1f) return Vector3.zero;
                return _push * ((1f - t) * (1f - t) * Mathf.Cos(1.5f * Mathf.PI * t)); // out, past home, home
            }
        }

        /// <summary>A kick this way; <paramref name="strength"/> 0 .. 1, <paramref name="scale"/> the player's setting.</summary>
        public void Kick(Vector3 way, float strength, float scale)
        {
            if (scale <= 0f || strength <= 0f) return;
            if (way.sqrMagnitude < 1e-6f) way = Vector3.down;
            _push = Vector3.ClampMagnitude(Offset + way.normalized * (Furthest * scale * Mathf.Clamp01(strength)), Furthest * scale);
            _since = Time.timeAsDouble;
            Kicks++;
        }

        void OnPreCull()
        {
            var offset = Offset;
            if (offset == Vector3.zero) return;
            _home = transform.position;
            _away = true;
            transform.position = _home + offset;
        }

        void OnPostRender() => GoHome();
        void OnDisable() => GoHome();
        void Update() => GoHome(); // a frame that was culled but not drawn

        void GoHome()
        {
            if (!_away) return;
            _away = false;
            transform.position = _home;
        }
    }
}
