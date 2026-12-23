using System;
using System.Collections.Generic;
using ConsoleCards.Presentation.Interaction;
using UnityEngine;

namespace ConsoleCards.Presentation.TableSurface
{
    /// <summary>
    /// A table built from a <see cref="TableSpec"/> at runtime (doc 30, B2; T1): the top (playing area, sides and
    /// underside) with its surface collider, and the edge. It stands where the classic table's playing area is and
    /// uses the classic table's frame, so Game Templates, the Empty Table and saved positions land in the same
    /// places. Rebuilt only when the spec changes, never per frame; the meshes are made once and reused (B5).
    /// T2: the edge can be a lip, a rounded or wooden rail, spikes (merged into one mesh) or neon (a glowing strip);
    /// lips and rails get simple box colliders along the outline so pieces bump them. Spikes are decoration only.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class GeneratedTable : MonoBehaviour
    {
        // Points about this far apart (world units) on the drawn outline and on the simpler collider outline (B5).
        private const float VisualSpacing = 0.25f;
        private const float ColliderSpacing = 1f;
        private const int ColliderPointCap = 128;

        private readonly TableOutline outline = new TableOutline();
        private readonly TableOutline colliderOutline = new TableOutline(ColliderPointCap);
        private readonly TableMeshBuilder builder = new TableMeshBuilder();
        private readonly Material[] topMaterials = new Material[2];

        // The sides, underside and edge: one plain copy of the classic body material, made once, without its
        // picture. The classic model's texture is laid out for that model only, so it would look scrambled here.
        private static readonly Color BodyColour = new Color(0.106f, 0.106f, 0.114f, 1f); // #1B1B1D (doc 30, C1)
        private Material bodyMaterial;
        private Material woodMaterial;
        private Material neonMaterial;
        private static readonly Color WoodColour = new Color(0.40f, 0.25f, 0.13f, 1f);
        private static readonly Color NeonColour = new Color(0.184f, 0.647f, 0.541f, 1f); // #2FA58A teal (doc 30, C1)
        private const float NeonGlow = 3f;

        private GameObject glow;
        private MeshRenderer glowRenderer;
        private Mesh glowMesh;
        private GameObject spikes;
        private MeshRenderer spikesRenderer;
        private Mesh spikesMesh;

        // Owner, 2026-12-24: the top picture's border, drawn along the outline (BuildTrim) so round, oval and hexagon
        // tables get it too; the picture itself is the plain field. Widths are the table art's (8000 px wide on the
        // classic playing area): orange edge 0-25 px, red band 25-85, cyan neon line 157-186.
        private static readonly float[] TrimPixels = { 0f, 25f, 25f, 85f, 157f, 186f };
        private const float TrimArtWidth = 8000f;
        private static readonly Color TrimOrange = new Color(0.988f, 0.486f, 0.137f, 1f); // #FC7C23
        private static readonly Color TrimRed = new Color(0.882f, 0.192f, 0f, 1f); // #E13100
        private static readonly Color TrimCyan = new Color(0.333f, 0.953f, 0.863f, 1f); // #55F3DC
        private const float TrimGlow = 1.6f;
        private readonly float[] trimInsets = new float[6];
        private readonly Material[] trimMaterials = new Material[3];
        private GameObject trim;
        private MeshRenderer trimRenderer;
        private Mesh trimMesh;
        private float trimLift;
        private Transform edgeColliderRoot;
        private readonly List<BoxCollider> edgeBoxes = new List<BoxCollider>(128);
        private int edgeLayer;

        // The shape change (T3): the old outline, the in-between one, and what the last build used.
        private const int MorphPoints = 128;
        private readonly TableOutline morphFrom = new TableOutline();
        private readonly TableOutline morphShape = new TableOutline(MorphPoints);
        private readonly TableOutline previewOutline = new TableOutline(256);
        private bool morphing;
        private float morphElapsed;
        private float morphSeconds;
        private float builtThickness;
        private Vector2 builtTextureSize;
        private float builtEdgeHeight;
        private float builtEdgeWidth;
        private bool builtGlow;
        private bool builtSpikes;

        private GameObject top;
        private GameObject edge;
        private MeshFilter topFilter;
        private MeshRenderer topRenderer;
        private MeshCollider topCollider;
        private PhysicalTabletopSurface surface;
        private MeshFilter edgeFilter;
        private MeshRenderer edgeRenderer;
        private Mesh topMesh;
        private Mesh colliderMesh;
        private Mesh edgeMesh;

        /// <summary>The spec this table was last built from (a copy), or null before the first build.</summary>
        public TableSpec Spec { get; private set; }

        /// <summary>The plain body material (the theme's black) the sides and underside use; null before a build.</summary>
        public Material Body => bodyMaterial;

        /// <summary>
        /// Makes an empty, inactive table under <paramref name="parent"/>. It stays inactive (and is not a placement
        /// surface) until <see cref="TryBuild"/> succeeds.
        /// </summary>
        public static GeneratedTable Create(Transform parent, int topLayer, int edgeLayer)
        {
            GameObject root = new GameObject("Generated Table");
            root.SetActive(false);
            root.transform.SetParent(parent, false);
            GeneratedTable table = root.AddComponent<GeneratedTable>();
            table.top = new GameObject("Top");
            table.top.layer = topLayer;
            table.top.transform.SetParent(root.transform, false);
            table.topFilter = table.top.AddComponent<MeshFilter>();
            table.topRenderer = table.top.AddComponent<MeshRenderer>();
            table.topCollider = table.top.AddComponent<MeshCollider>();
            table.surface = table.top.AddComponent<PhysicalTabletopSurface>();
            // Off until its collider has a mesh: a surface that turns on without one reports a setup error.
            table.surface.enabled = false;
            table.edge = new GameObject("Edge");
            table.edge.layer = edgeLayer;
            table.edge.transform.SetParent(root.transform, false);
            table.edgeFilter = table.edge.AddComponent<MeshFilter>();
            table.edgeRenderer = table.edge.AddComponent<MeshRenderer>();
            table.topMesh = new Mesh { name = "Generated Table Top" };
            table.colliderMesh = new Mesh { name = "Generated Table Collider" };
            table.edgeMesh = new Mesh { name = "Generated Table Edge" };
            table.topFilter.sharedMesh = table.topMesh;
            table.edgeFilter.sharedMesh = table.edgeMesh;
            table.edgeLayer = edgeLayer;
            table.glow = Child(root.transform, "Edge Glow", edgeLayer, out MeshFilter glowFilter, out table.glowRenderer);
            table.glowMesh = new Mesh { name = "Generated Table Edge Glow" };
            glowFilter.sharedMesh = table.glowMesh;
            table.spikes = Child(root.transform, "Edge Spikes", edgeLayer, out MeshFilter spikesFilter, out table.spikesRenderer);
            table.spikesMesh = new Mesh { name = "Generated Table Spikes" };
            spikesFilter.sharedMesh = table.spikesMesh;
            table.trim = Child(root.transform, "Top Trim", topLayer, out MeshFilter trimFilter, out table.trimRenderer);
            table.trimMesh = new Mesh { name = "Generated Table Trim" };
            trimFilter.sharedMesh = table.trimMesh;
            table.trimRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            GameObject colliders = new GameObject("Edge Colliders");
            colliders.layer = edgeLayer;
            colliders.transform.SetParent(root.transform, false);
            table.edgeColliderRoot = colliders.transform;
            return table;
        }

        /// <summary>
        /// Builds (or rebuilds) the table for <paramref name="spec"/> at <paramref name="frame"/> and turns it on.
        /// On a broken spec nothing changes, the last good table stays, and <paramref name="error"/> says why.
        /// </summary>
        public bool TryBuild(TableSpec spec, in TableFrame frame, Material playingArea, Material body, out string error)
        {
            error = null;
            if (spec == null || spec.shape == TableShape.Classic)
            {
                error = "the Classic table is the scene's own table";
                return false;
            }

            TableSpec clean = spec.Copy();
            clean.Clamp();
            float unit = frame.WorldPerTableUnit;
            if (!outline.Build(clean, unit, VisualSpacing) || !colliderOutline.Build(clean, unit, ColliderSpacing))
            {
                // Put the outlines back to the last good table so Contains keeps answering for it.
                if (Spec != null)
                {
                    outline.Build(Spec, unit, VisualSpacing);
                    colliderOutline.Build(Spec, unit, ColliderSpacing);
                }

                error = "that shape and size do not make a usable table";
                return false;
            }

            transform.SetPositionAndRotation(frame.Centre, frame.Rotation);
            transform.localScale = Vector3.one;
            // LOOK-3 (owner, 2026-10-31: the new table top with its cyan inner line): the top picture covers the whole
            // table once, so its border follows the table's edge; the rim and the neon strip keep the classic repeat.
            Vector2 textureSize = new Vector2(Mathf.Max(0.01f, clean.width), Mathf.Max(0.01f, clean.depth)) * unit;
            float edgeRepeat = frame.ClassicSize.x * unit;
            float thickness = clean.thickness * unit;

            builder.BuildTop(outline, thickness, textureSize, topMesh, true);
            builder.BuildTop(colliderOutline, thickness, textureSize, colliderMesh, false);
            Material sides = BodyMaterial(body != null ? body : playingArea);
            topMaterials[0] = playingArea;
            topMaterials[1] = sides;
            topRenderer.sharedMaterials = topMaterials;
            float pixel = frame.ClassicSize.x * unit / TrimArtWidth;
            for (int i = 0; i < trimInsets.Length; i++) trimInsets[i] = TrimPixels[i] * pixel;
            trimLift = 0.004f * unit;
            builder.BuildTrim(outline, trimInsets, trimLift, trimMesh);
            trimRenderer.sharedMaterials = TrimMaterials(sides);
            trim.SetActive(true);

            float edgeHeight = clean.edgeHeight * unit;
            float edgeWidth = (clean.edge == TableEdge.WoodenRail ? 1.6f : 1f) * clean.edgeWidth * unit;
            bool hasEdge = builder.BuildEdge(outline, clean.edge, edgeHeight, edgeWidth, thickness, edgeRepeat, edgeMesh);
            if (hasEdge) edgeRenderer.sharedMaterial = clean.edge == TableEdge.WoodenRail ? WoodMaterial(sides) : EdgeMaterial(body, sides);
            edge.SetActive(hasEdge);

            bool hasGlow = clean.edge == TableEdge.Neon;
            if (hasGlow)
            {
                builder.BuildNeonStrip(outline, edgeHeight, edgeWidth, edgeRepeat, glowMesh);
                glowRenderer.sharedMaterial = NeonMaterial(sides);
            }

            glow.SetActive(hasGlow);
            bool hasSpikes = clean.edge == TableEdge.Spikes;
            if (hasSpikes)
            {
                builder.BuildSpikes(outline, edgeHeight, edgeWidth, spikesMesh);
                spikesRenderer.sharedMaterial = sides;
            }

            spikes.SetActive(hasSpikes);
            BuildEdgeColliders(hasEdge, edgeHeight, edgeWidth, thickness);

            // The collider takes its mesh while active (reassigning makes physics take the new shape); only then is
            // the surface turned on, so it never starts without a mesh.
            if (!gameObject.activeSelf) gameObject.SetActive(true);
            topCollider.sharedMesh = null;
            topCollider.sharedMesh = colliderMesh;
            if (topCollider.sharedMesh == null)
            {
                surface.enabled = false;
                Hide();
                error = $"the table's collider could not be made ({colliderMesh.vertexCount} points)";
                return false;
            }

            surface.ConfigureTemplateOrigin(true, frame.Frame, frame.LocalUnitsPerTableUnit);
            if (!surface.enabled) surface.enabled = true;
            Spec = clean;
            morphing = false;
            builtThickness = thickness;
            builtTextureSize = textureSize;
            builtEdgeHeight = edgeHeight;
            builtEdgeWidth = edgeWidth;
            builtGlow = hasGlow;
            builtSpikes = hasSpikes;
            return true;
        }

        /// <summary>
        /// Shows the change from <paramref name="previous"/> (a shape, or a rectangle standing for a table model) to
        /// the table just built, over <paramref name="seconds"/>. Only the look moves: the collider, the surface and
        /// the edge colliders are already the new table's. One light rebuild per frame, no garbage (B5).
        /// </summary>
        public void MorphFrom(TableSpec previous, float worldPerUnit, float seconds)
        {
            if (Spec == null || previous == null || seconds <= 0f || !morphFrom.Build(previous, worldPerUnit, VisualSpacing))
            {
                return;
            }

            morphElapsed = 0f;
            morphSeconds = seconds;
            morphing = true;
            glow.SetActive(false);
            spikes.SetActive(false);
            DrawMorph(0f);
        }

        private void Update()
        {
            if (!morphing) return;
            morphElapsed += Time.unscaledDeltaTime;
            float t = Mathf.Clamp01(morphElapsed / morphSeconds);
            if (t < 1f)
            {
                DrawMorph(t * t * (3f - (2f * t)));
                return;
            }

            // The end: the finished table's own look, and its glow or spikes back on.
            morphing = false;
            builder.BuildTop(outline, builtThickness, builtTextureSize, topMesh, true);
            builder.BuildTrim(outline, trimInsets, trimLift, trimMesh);
            if (edge.activeSelf)
            {
                builder.BuildEdge(outline, Spec.edge, builtEdgeHeight, builtEdgeWidth, builtThickness, builtTextureSize.x, edgeMesh);
            }

            glow.SetActive(builtGlow);
            spikes.SetActive(builtSpikes);
        }

        private void DrawMorph(float t)
        {
            if (!morphShape.BuildBlend(morphFrom, outline, t, MorphPoints)) return;
            builder.BuildTop(morphShape, builtThickness, builtTextureSize, topMesh, true, true);
            builder.BuildTrim(morphShape, trimInsets, trimLift, trimMesh);
            if (edge.activeSelf)
            {
                builder.BuildEdge(morphShape, Spec.edge, builtEdgeHeight, builtEdgeWidth, builtThickness, builtTextureSize.x, edgeMesh);
            }
        }

        /// <summary>
        /// Shows how the table would look at <paramref name="spec"/> while a size handle is dragged (T3): the look
        /// only — the collider stays, so nothing on the table moves until the drag ends and the table is built.
        /// The glow and spikes come back with that build.
        /// </summary>
        public void Preview(TableSpec spec, float worldPerUnit)
        {
            if (Spec == null || spec == null) return;
            TableSpec clean = spec.Copy();
            clean.Clamp();
            if (!previewOutline.Build(clean, worldPerUnit, VisualSpacing)) return;
            morphing = false;
            builder.BuildTop(previewOutline, builtThickness, builtTextureSize, topMesh, true, true);
            builder.BuildTrim(previewOutline, trimInsets, trimLift, trimMesh);
            if (edge.activeSelf)
            {
                builder.BuildEdge(previewOutline, Spec.edge, builtEdgeHeight, builtEdgeWidth, builtThickness, builtTextureSize.x, edgeMesh);
            }

            glow.SetActive(false);
            spikes.SetActive(false);
        }

        /// <summary>Turns the table off: it stops drawing and stops being a placement surface.</summary>
        public void Hide()
        {
            morphing = false;
            if (gameObject.activeSelf) gameObject.SetActive(false);
        }

        /// <summary>How far the edge is from the table's centre in a flat direction of the table's own space.</summary>
        public float EdgeDistance(Vector2 localDirection) => Spec == null ? 0f : outline.DistanceToEdge(localDirection);

        /// <summary>True when the world point lies over the playing area (height ignored).</summary>
        public bool Contains(Vector3 world)
        {
            if (Spec == null) return false;
            Vector3 local = transform.InverseTransformPoint(world);
            return outline.Contains(new Vector2(local.x, local.z));
        }

        /// <summary>The world point itself when it is over the playing area, otherwise the nearest point on its edge.</summary>
        public Vector3 ClosestPoint(Vector3 world)
        {
            if (Spec == null) return world;
            Vector3 local = transform.InverseTransformPoint(world);
            Vector2 flat = outline.ClosestPoint(new Vector2(local.x, local.z));
            return transform.TransformPoint(new Vector3(flat.x, local.y, flat.y));
        }

        private void OnDestroy()
        {
            DestroyMesh(topMesh);
            DestroyMesh(colliderMesh);
            DestroyMesh(edgeMesh);
            DestroyMesh(glowMesh);
            DestroyMesh(spikesMesh);
            DestroyMesh(trimMesh);
            for (int i = 0; i < trimMaterials.Length; i++)
                if (trimMaterials[i] != null) Destroy(trimMaterials[i]);
            if (bodyMaterial != null) Destroy(bodyMaterial);
            if (woodMaterial != null) Destroy(woodMaterial);
            if (neonMaterial != null) Destroy(neonMaterial);
        }

        private static GameObject Child(Transform parent, string name, int layer, out MeshFilter filter, out MeshRenderer renderer)
        {
            GameObject child = new GameObject(name);
            child.layer = layer;
            child.transform.SetParent(parent, false);
            filter = child.AddComponent<MeshFilter>();
            renderer = child.AddComponent<MeshRenderer>();
            child.SetActive(false);
            return child;
        }

        // Simple boxes along the (simpler) collider outline, one per side, covering the edge from its top down to
        // the underside, so pieces bump the edge instead of sliding off (B5: boxes, not a detailed mesh). Made once
        // and reused; spare boxes are switched off.
        private void BuildEdgeColliders(bool hasEdge, float height, float width, float thickness)
        {
            int count = hasEdge ? colliderOutline.Count : 0;
            for (int i = 0; i < count; i++)
            {
                Vector2 a = colliderOutline.Points[i];
                Vector2 b = colliderOutline.Points[(i + 1) % colliderOutline.Count];
                Vector2 side = b - a;
                float length = side.magnitude;
                if (i >= edgeBoxes.Count)
                {
                    GameObject box = new GameObject($"Edge Box {i + 1}");
                    box.layer = edgeLayer;
                    box.transform.SetParent(edgeColliderRoot, false);
                    BoxCollider collider = box.AddComponent<BoxCollider>();
                    collider.sharedMaterial = TabletopPhysicsSettings.Table;
                    edgeBoxes.Add(collider);
                }

                BoxCollider edgeBox = edgeBoxes[i];
                bool usable = length > 1e-4f;
                if (edgeBox.gameObject.activeSelf != usable) edgeBox.gameObject.SetActive(usable);
                if (!usable) continue;
                Vector2 along = side / length;
                Vector2 outward = new Vector2(along.y, -along.x);
                Vector2 middle = ((a + b) * 0.5f) + (outward * (0.5f * width));
                edgeBox.transform.localPosition = new Vector3(middle.x, 0.5f * (height - thickness), middle.y);
                edgeBox.transform.localRotation = Quaternion.LookRotation(new Vector3(along.x, 0f, along.y), Vector3.up);
                edgeBox.size = new Vector3(width, height + thickness, length + (0.5f * width));
            }

            for (int i = count; i < edgeBoxes.Count; i++)
            {
                if (edgeBoxes[i].gameObject.activeSelf) edgeBoxes[i].gameObject.SetActive(false);
            }
        }

        private Material WoodMaterial(Material body)
        {
            if (woodMaterial != null || body == null) return woodMaterial != null ? woodMaterial : body;
            woodMaterial = new Material(body) { name = "Generated Table Wooden Rail" };
            SetColour(woodMaterial, WoodColour);
            return woodMaterial;
        }

        // The theme's teal, glowing (URP Lit emission), made once.
        // LOOK-2 (owner, 2026-10-27: "the classic and other tables the same orange"): the edge uses the Classic table's
        // rim material itself (Content/Environment/ConsoleTableEdge.mat after Console Cards > Look > Use Console Table
        // Top), so one material sets every table's edge. A rim material with a picture is laid out for the classic
        // model only and would look scrambled here, so then the plain black body is used, as before.
        private static Material EdgeMaterial(Material rim, Material sides)
        {
            if (rim == null) return sides;
            bool picture = (rim.HasProperty("_BaseMap") && rim.GetTexture("_BaseMap") != null)
                || (rim.HasProperty("_MainTex") && rim.GetTexture("_MainTex") != null);
            return picture ? sides : rim;
        }

        // The trim's three colours: plain copies of the body material, the neon line glowing as the Neon edge does.
        private Material[] TrimMaterials(Material body)
        {
            if (trimMaterials[0] != null || body == null) return trimMaterials;
            trimMaterials[0] = new Material(body) { name = "Generated Table Trim Orange" };
            SetColour(trimMaterials[0], TrimOrange);
            trimMaterials[1] = new Material(body) { name = "Generated Table Trim Red" };
            SetColour(trimMaterials[1], TrimRed);
            trimMaterials[2] = new Material(body) { name = "Generated Table Trim Neon" };
            SetColour(trimMaterials[2], TrimCyan);
            if (trimMaterials[2].HasProperty("_EmissionColor"))
            {
                trimMaterials[2].EnableKeyword("_EMISSION");
                trimMaterials[2].globalIlluminationFlags = MaterialGlobalIlluminationFlags.RealtimeEmissive;
                trimMaterials[2].SetColor("_EmissionColor", TrimCyan * TrimGlow);
            }

            return trimMaterials;
        }

        private Material NeonMaterial(Material body)
        {
            if (neonMaterial != null || body == null) return neonMaterial != null ? neonMaterial : body;
            neonMaterial = new Material(body) { name = "Generated Table Neon" };
            SetColour(neonMaterial, NeonColour);
            if (neonMaterial.HasProperty("_EmissionColor"))
            {
                neonMaterial.EnableKeyword("_EMISSION");
                neonMaterial.globalIlluminationFlags = MaterialGlobalIlluminationFlags.RealtimeEmissive;
                neonMaterial.SetColor("_EmissionColor", NeonColour * NeonGlow);
            }

            return neonMaterial;
        }

        private static void SetColour(Material material, Color colour)
        {
            if (material.HasProperty("_BaseColor")) material.SetColor("_BaseColor", colour);
            if (material.HasProperty("_Color")) material.SetColor("_Color", colour);
        }

        // Made once from the classic body material: same shader and lighting, no picture, the theme's black.
        private Material BodyMaterial(Material template)
        {
            if (bodyMaterial != null || template == null) return bodyMaterial != null ? bodyMaterial : template;
            bodyMaterial = new Material(template) { name = "Generated Table Body" };
            if (bodyMaterial.HasProperty("_BaseMap")) bodyMaterial.SetTexture("_BaseMap", null);
            if (bodyMaterial.HasProperty("_MainTex")) bodyMaterial.SetTexture("_MainTex", null);
            if (bodyMaterial.HasProperty("_BumpMap")) bodyMaterial.SetTexture("_BumpMap", null);
            if (bodyMaterial.HasProperty("_BaseColor")) bodyMaterial.SetColor("_BaseColor", BodyColour);
            if (bodyMaterial.HasProperty("_Color")) bodyMaterial.SetColor("_Color", BodyColour);
            // LOOK-2b: the Classic rim may be the self-lit orange edge material; the body is never self-lit.
            bodyMaterial.DisableKeyword("_EMISSION");
            if (bodyMaterial.HasProperty("_EmissionColor")) bodyMaterial.SetColor("_EmissionColor", Color.black);
            return bodyMaterial;
        }

        private static void DestroyMesh(Mesh mesh)
        {
            if (mesh != null) Destroy(mesh);
        }
    }

    /// <summary>
    /// Where a generated table stands and how big a table unit is, taken from the classic table (T1): the centre of
    /// its playing area at the top's height, its facing, its frame and its playing-area size in table units.
    /// </summary>
    public readonly struct TableFrame
    {
        public TableFrame(Vector3 centre, Quaternion rotation, Transform frame, float localUnitsPerTableUnit,
            float worldPerTableUnit, Vector2 classicSize)
        {
            if (frame == null) throw new ArgumentNullException(nameof(frame));
            Centre = centre;
            Rotation = rotation;
            Frame = frame;
            LocalUnitsPerTableUnit = localUnitsPerTableUnit;
            WorldPerTableUnit = worldPerTableUnit;
            ClassicSize = classicSize;
        }

        public Vector3 Centre { get; }
        public Quaternion Rotation { get; }
        public Transform Frame { get; }
        public float LocalUnitsPerTableUnit { get; }
        public float WorldPerTableUnit { get; }

        /// <summary>The classic playing area's width and depth in table units.</summary>
        public Vector2 ClassicSize { get; }
    }
}
