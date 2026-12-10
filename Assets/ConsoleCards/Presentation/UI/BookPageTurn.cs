using System;
using UnityEngine;
using UnityEngine.UI;

namespace ConsoleCards.Presentation.UI
{
    /// <summary>An unscaled, spine-hinged paper turn shared by the two reading views.</summary>
    public sealed class BookPageTurn : MaskableGraphic
    {
        [SerializeField] private Texture paper;
        [SerializeField] private Rect paperUv = new Rect(0.535f, 0.105f, 0.39f, 0.79f);
        [SerializeField, Min(0.1f)] private float duration = 0.38f;

        private Action reveal;
        private float progress = 1f;
        private float direction;
        private Texture printedPage;

        public bool IsTurning => progress < 1f;
        public override Texture mainTexture => printedPage != null ? printedPage : paper != null ? paper : base.mainTexture;

        protected override void Awake()
        {
            base.Awake();
            useLegacyMeshGeneration = false;
        }

        public void Play(bool forward, Action showSpread, Texture illustration = null)
        {
            if (!isActiveAndEnabled)
            {
                showSpread();
                return;
            }

            direction = forward ? 1f : -1f;
            reveal = showSpread;
            progress = 0f;
            printedPage = illustration;
            SetAllDirty();
        }

        private void Update()
        {
            if (!IsTurning) return;
            progress = Mathf.Min(1f, progress + Time.unscaledDeltaTime / duration);
            if (progress >= 0.5f && reveal != null)
            {
                printedPage = null;
                SetMaterialDirty();
                Action showSpread = reveal;
                reveal = null;
                showSpread();
            }
            SetVerticesDirty();
        }

        protected override void OnDisable()
        {
            progress = 1f;
            reveal = null;
            printedPage = null;
            base.OnDisable();
        }

        protected override void OnPopulateMesh(VertexHelper mesh)
        {
            mesh.Clear();
            if (!IsTurning) return;

            const int segments = 24;
            Rect page = GetPixelAdjustedRect();
            float halfWidth = page.width * 0.5f;
            float angle = Mathf.PI * Mathf.SmoothStep(0f, 1f, progress);
            float bend = Mathf.Sin(angle);
            Rect uv = printedPage != null ? new Rect(0f, 0f, 1f, 1f) : paperUv;
            float alpha = Mathf.Min(Mathf.Clamp01(progress * 13f), Mathf.Clamp01((1f - progress) * 13f));
            for (int i = 0; i <= segments; i++)
            {
                float fraction = (float)i / segments;
                float curl = angle + 0.95f * bend * fraction * fraction;
                float x = page.center.x + direction * halfWidth * fraction * Mathf.Cos(curl);
                float lift = page.height * Mathf.Sin(curl) * fraction;
                float u = Mathf.Lerp(uv.xMin, uv.xMax, direction > 0 ? fraction : 1f - fraction);
                float shade = 0.88f + 0.12f * Mathf.Cos(curl * 2f);
                var tint = new Color(color.r * shade, color.g * shade, color.b * shade, color.a * alpha);
                mesh.AddVert(new Vector3(x, page.yMin + lift * 0.12f), tint, new Vector2(u, uv.yMin));
                mesh.AddVert(new Vector3(x, page.yMax + lift * 0.155f), tint, new Vector2(u, uv.yMax));

                if (i == 0) continue;
                int vertex = i * 2;
                mesh.AddTriangle(vertex - 2, vertex - 1, vertex + 1);
                mesh.AddTriangle(vertex - 2, vertex + 1, vertex);
            }
        }
    }
}
