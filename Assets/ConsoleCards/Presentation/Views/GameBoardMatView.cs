using System.Collections.Generic;
using ConsoleCards.Core.Domain.Boards;
using UnityEngine;

namespace ConsoleCards.Presentation.Views
{
    /// <summary>
    /// Game board v2 (doc 22 §15): an orange-framed mat with a grid of card spaces. The frame, the surface collider
    /// and the spaces are laid out from a <see cref="BoardGrid"/>, so the grid can change size in the game while the
    /// physical mat stays the same. Spaces are copies of one authored space template, kept and reused (no new
    /// objects once a size has been shown). Presentation-only: the grid is Runtime State.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class GameBoardMatView : MonoBehaviour
    {
        [SerializeField] private BoxCollider surface;
        [SerializeField] private Transform frame;
        [SerializeField] private Transform spacesRoot;
        [SerializeField] private GameObject spaceTemplate;
        [SerializeField, Min(0.005f)] private float thickness = 0.04f;

        private readonly List<GameObject> spaces = new List<GameObject>();
        private bool hasGrid;

        // T-1: the mat's own size and centre (mat-local); the spaces area with its frame unless SetMatSize says more.
        private Vector2 matSize;
        private Vector2 matCentre;

        // BOARD-1 (owner, 2026-10-23): a game's playmat picture (Trap Floor: the printed 35 x 24" board with its grid
        // taken out) lies on the mat, and the spaces become thin outlines in the printed grid's colour, laid out by
        // the grid so any number of columns and rows fits.
        // BOARD-CELL (owner art, 2026-12-23, "Rectangle 361"): a space is a rounded frame in the art's teal (#55F3DC),
        // its stroke 2.7% and its outer corner 4.8% of the space's width.
        private static readonly Color PictureOutlineColour = new Color(0.333f, 0.953f, 0.863f, 1f);
        private const float OutlineStrokeShare = 0.0267f;
        private const float OutlineCornerShare = 0.048f;
        private const int OutlineCornerSteps = 8;
        private Mesh outlineMesh;
        private float outlineMeshWidth = -1f;
        private float outlineMeshDepth = -1f;
        private const float PictureOutlineWidth = 0.025f;
        private Texture2D picture;
        private Transform pictureQuad;
        private Material pictureMaterial;
        private Material outlineMaterial;
        private readonly List<Transform> outlineSpaces = new List<Transform>();

        // Doc 62 (owner, 2026-11-21): hexagon spaces, made from two flat hexagon meshes (edge and fill, like the
        // authored space) or, over a playmat picture, a thin hexagon ring. Kept and reused like the other spaces.
        private const float HexFillShare = 0.88f;
        private readonly List<GameObject> hexSpaces = new List<GameObject>();
        private readonly List<GameObject> hexOutlines = new List<GameObject>();
        private Mesh hexMesh;
        private Mesh hexRingMesh;
        private float hexRingDepth = -1f;

        public BoardGrid Grid { get; private set; }
        public bool HasGrid => hasGrid;
        public float Thickness => thickness;
        public BoxCollider Surface => surface;
        public bool IsComplete => surface != null && frame != null && spacesRoot != null && spaceTemplate != null;

        public void Apply(BoardGrid grid)
        {
            if (!grid.IsValid || !IsComplete) return;
            Grid = grid;
            hasGrid = true;
            frame.localRotation = Quaternion.identity;
            LayOutMat(new Vector2(grid.Width, grid.Depth), Vector2.zero);
            LayOutSpaces();
        }

        // The spaces for the grid: the authored space copies, or (with a playmat picture) outlines. Objects are made
        // only when the grid grows past what was shown before, then kept and reused.
        private void LayOutSpaces()
        {
            spaceTemplate.SetActive(false);
            BoardGrid grid = Grid;
            int count = grid.Columns * grid.Rows;
            LayOutHexSpaces(grid.Hex ? count : 0);
            if (grid.Hex) count = 0; // the rectangle spaces all hide
            bool outlines = picture != null;
            while (!outlines && spaces.Count < count)
            {
                GameObject space = Instantiate(spaceTemplate, spacesRoot, false);
                space.name = "Space";
                spaces.Add(space);
            }

            for (int i = 0; i < spaces.Count; i++)
            {
                GameObject space = spaces[i];
                bool used = !outlines && i < count;
                if (space.activeSelf != used) space.SetActive(used);
                if (!used) continue;
                grid.SpaceCentre(i % grid.Columns, i / grid.Columns, out float x, out float z);
                space.transform.localPosition = new Vector3(x, thickness + 0.001f, z);
                space.transform.localRotation = Quaternion.identity;
                space.transform.localScale = new Vector3(grid.SpaceWidth, 1f, grid.SpaceDepth);
            }

            while (outlines && outlineSpaces.Count < count) outlineSpaces.Add(CreateOutlineSpace());
            for (int i = 0; i < outlineSpaces.Count; i++)
            {
                Transform outline = outlineSpaces[i];
                bool used = outlines && i < count;
                if (outline.gameObject.activeSelf != used) outline.gameObject.SetActive(used);
                if (!used) continue;
                grid.SpaceCentre(i % grid.Columns, i / grid.Columns, out float x, out float z);
                outline.localPosition = new Vector3(x, thickness + 0.0015f, z);
                outline.localRotation = Quaternion.identity;
                LayOutOutline(outline, grid.SpaceWidth, grid.SpaceDepth);
            }
        }

        // Doc 62: the hexagon spaces for <paramref name="count"/> spaces (0: none shown).
        private void LayOutHexSpaces(int count)
        {
            BoardGrid grid = Grid;
            bool outlines = picture != null;
            int solid = outlines ? 0 : count;
            int rings = outlines ? count : 0;
            if (solid > 0 && hexMesh == null) hexMesh = HexMesh(0f);
            if (rings > 0 && !Mathf.Approximately(hexRingDepth, grid.SpaceDepth))
            {
                if (hexRingMesh != null) Destroy(hexRingMesh);
                hexRingDepth = grid.SpaceDepth;
                hexRingMesh = HexMesh(Mathf.Clamp01(1f - (2f * PictureOutlineWidth / Mathf.Max(0.01f, grid.SpaceDepth))));
            }

            while (hexSpaces.Count < solid) hexSpaces.Add(CreateHexSpace());
            while (hexOutlines.Count < rings) hexOutlines.Add(CreateHexOutline());
            PlaceHexes(hexSpaces, solid, thickness + 0.001f);
            PlaceHexes(hexOutlines, rings, thickness + 0.0015f);
        }

        private void PlaceHexes(List<GameObject> hexes, int count, float height)
        {
            BoardGrid grid = Grid;
            for (int i = 0; i < hexes.Count; i++)
            {
                GameObject hex = hexes[i];
                bool used = i < count;
                if (hex.activeSelf != used) hex.SetActive(used);
                if (!used) continue;
                grid.SpaceCentre(i % grid.Columns, i / grid.Columns, out float x, out float z);
                hex.transform.localPosition = new Vector3(x, height, z);
                hex.transform.localRotation = Quaternion.identity;
                hex.transform.localScale = new Vector3(grid.CellWidth, 1f, grid.SpaceDepth);
            }
        }

        // A hexagon space: the edge colour over the whole hexagon, the fill colour a little smaller on top.
        private GameObject CreateHexSpace()
        {
            Renderer edge = FindSpaceRenderer("Edge");
            Renderer fill = FindSpaceRenderer("Fill");
            Material edgeMaterial = edge != null ? edge.sharedMaterial : frame.GetComponent<Renderer>().sharedMaterial;
            GameObject root = new GameObject("Hex Space");
            root.transform.SetParent(spacesRoot, false);
            AddHexPart(root.transform, "Edge", hexMesh, edgeMaterial, 0f, 1f);
            AddHexPart(root.transform, "Fill", hexMesh, fill != null ? fill.sharedMaterial : edgeMaterial, 0.0005f, HexFillShare);
            return root;
        }

        private GameObject CreateHexOutline()
        {
            EnsureOutlineMaterial();
            GameObject root = new GameObject("Hex Space Outline");
            root.transform.SetParent(spacesRoot, false);
            AddHexPart(root.transform, "Ring", hexRingMesh, outlineMaterial, 0f, 1f);
            return root;
        }

        private void AddHexPart(Transform parent, string name, Mesh mesh, Material material, float lift, float share)
        {
            GameObject part = new GameObject(name);
            part.transform.SetParent(parent, false);
            part.transform.localPosition = new Vector3(0f, lift, 0f);
            part.transform.localScale = new Vector3(share, 1f, share);
            part.AddComponent<MeshFilter>().sharedMesh = mesh;
            MeshRenderer renderer = part.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        }

        // A flat hexagon 1 wide (flat side to flat side) and 1 deep (point to point), facing up; with an inner share
        // above 0 only the ring between the outline and that smaller hexagon.
        private static Mesh HexMesh(float inner)
        {
            Vector3[] outline =
            {
                new Vector3(0f, 0f, 0.5f), new Vector3(0.5f, 0f, 0.25f), new Vector3(0.5f, 0f, -0.25f),
                new Vector3(0f, 0f, -0.5f), new Vector3(-0.5f, 0f, -0.25f), new Vector3(-0.5f, 0f, 0.25f),
            };
            Mesh mesh = new Mesh { name = inner > 0f ? "Hex Ring" : "Hex" };
            Vector3[] vertices;
            int[] triangles;
            if (inner <= 0f)
            {
                vertices = new Vector3[7];
                triangles = new int[18];
                for (int i = 0; i < 6; i++)
                {
                    vertices[i + 1] = outline[i];
                    triangles[(i * 3) + 1] = i + 1; // clockwise seen from above: the face looks up
                    triangles[(i * 3) + 2] = ((i + 1) % 6) + 1;
                }
            }
            else
            {
                vertices = new Vector3[12];
                triangles = new int[36];
                for (int i = 0; i < 6; i++)
                {
                    vertices[i] = outline[i];
                    vertices[i + 6] = outline[i] * inner;
                }

                for (int i = 0; i < 6; i++)
                {
                    int next = (i + 1) % 6;
                    int t = i * 6;
                    triangles[t] = i;
                    triangles[t + 1] = next;
                    triangles[t + 2] = next + 6;
                    triangles[t + 3] = i;
                    triangles[t + 4] = next + 6;
                    triangles[t + 5] = i + 6;
                }
            }

            Vector3[] normals = new Vector3[vertices.Length];
            Vector2[] uvs = new Vector2[vertices.Length];
            for (int i = 0; i < vertices.Length; i++)
            {
                normals[i] = Vector3.up;
                uvs[i] = new Vector2(vertices[i].x + 0.5f, vertices[i].z + 0.5f);
            }

            mesh.vertices = vertices;
            mesh.normals = normals;
            mesh.uv = uvs;
            mesh.triangles = triangles;
            mesh.RecalculateBounds();
            return mesh;
        }

        // One space outline: a rounded frame (BOARD-CELL), one mesh shared by every space of the same size.
        private Transform CreateOutlineSpace()
        {
            EnsureOutlineMaterial();
            Transform root = new GameObject("Space Outline").transform;
            root.SetParent(spacesRoot, false);
            root.gameObject.AddComponent<MeshFilter>();
            MeshRenderer renderer = root.gameObject.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = outlineMaterial;
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            return root;
        }

        private void EnsureOutlineMaterial()
        {
            if (outlineMaterial == null)
            {
                Renderer edge = FindSpaceRenderer("Edge");
                outlineMaterial = new Material(edge != null ? edge.sharedMaterial : frame.GetComponent<Renderer>().sharedMaterial)
                {
                    name = "Board Space Outline",
                };
                SetColour(outlineMaterial, PictureOutlineColour);
                if (outlineMaterial.HasProperty("_EmissionColor"))
                {
                    outlineMaterial.EnableKeyword("_EMISSION");
                    outlineMaterial.SetColor("_EmissionColor", PictureOutlineColour * 0.6f);
                }
            }
        }

        private void LayOutOutline(Transform outline, float width, float depth)
        {
            if (outlineMesh == null || !Mathf.Approximately(outlineMeshWidth, width) || !Mathf.Approximately(outlineMeshDepth, depth))
            {
                if (outlineMesh != null) Destroy(outlineMesh);
                outlineMeshWidth = width;
                outlineMeshDepth = depth;
                outlineMesh = RoundedFrameMesh(width, depth, width * OutlineStrokeShare, width * OutlineCornerShare);
            }

            outline.localScale = Vector3.one;
            MeshFilter filter = outline.GetComponent<MeshFilter>();
            if (filter != null && !ReferenceEquals(filter.sharedMesh, outlineMesh)) filter.sharedMesh = outlineMesh;
        }

        // BOARD-CELL: a flat rounded-rectangle frame width x depth, facing up (clockwise seen from above, as HexMesh).
        private static Mesh RoundedFrameMesh(float width, float depth, float stroke, float corner)
        {
            int perLoop = 4 * (OutlineCornerSteps + 1);
            Vector3[] vertices = new Vector3[perLoop * 2];
            int[] triangles = new int[perLoop * 6];
            float innerCorner = Mathf.Max(0f, corner - stroke);
            int v = 0;
            for (int c = 0; c < 4; c++)
            {
                // Corner centres from the far right, clockwise; each corner turns through a quarter.
                float sx = c == 0 || c == 1 ? 1f : -1f;
                float sz = c == 0 || c == 3 ? 1f : -1f;
                float start = 90f - (c * 90f);
                for (int s = 0; s <= OutlineCornerSteps; s++)
                {
                    float angle = (start - (90f * s / OutlineCornerSteps)) * Mathf.Deg2Rad;
                    float cos = Mathf.Cos(angle);
                    float sin = Mathf.Sin(angle);
                    float ox = sx * ((width * 0.5f) - corner);
                    float oz = sz * ((depth * 0.5f) - corner);
                    vertices[v] = new Vector3(ox + (cos * corner), 0f, oz + (sin * corner));
                    vertices[v + perLoop] = new Vector3(ox + (cos * innerCorner), 0f, oz + (sin * innerCorner));
                    v++;
                }
            }

            for (int i = 0; i < perLoop; i++)
            {
                int next = (i + 1) % perLoop;
                int t = i * 6;
                triangles[t] = i;
                triangles[t + 1] = next;
                triangles[t + 2] = next + perLoop;
                triangles[t + 3] = i;
                triangles[t + 4] = next + perLoop;
                triangles[t + 5] = i + perLoop;
            }

            Vector3[] normals = new Vector3[vertices.Length];
            Vector2[] uvs = new Vector2[vertices.Length];
            for (int i = 0; i < vertices.Length; i++)
            {
                normals[i] = Vector3.up;
                uvs[i] = new Vector2((vertices[i].x / width) + 0.5f, (vertices[i].z / depth) + 0.5f);
            }

            Mesh mesh = new Mesh { name = "Space Frame" };
            mesh.vertices = vertices;
            mesh.normals = normals;
            mesh.uv = uvs;
            mesh.triangles = triangles;
            mesh.RecalculateBounds();
            return mesh;
        }

        /// <summary>
        /// BOARD-1: draws <paramref name="texture"/> over the whole mat (null: the plain mat and the authored spaces).
        /// The picture follows the mat's size and centre.
        /// </summary>
        public void SetMatPicture(Texture2D texture)
        {
            if (!IsComplete) return;
            bool changed = !ReferenceEquals(picture, texture);
            picture = texture;
            if (picture != null && pictureQuad == null)
            {
                pictureMaterial = new Material(frame.GetComponent<Renderer>().sharedMaterial) { name = "Board Playmat" };
                pictureQuad = CreateFlatQuad("Playmat Picture", pictureMaterial).transform;
                pictureQuad.SetParent(transform, false);
            }

            if (pictureMaterial != null && changed)
            {
                pictureMaterial.SetTexture("_BaseMap", picture);
                pictureMaterial.SetTexture("_MainTex", picture);
                SetColour(pictureMaterial, Color.white);
                if (pictureMaterial.HasProperty("_Smoothness")) pictureMaterial.SetFloat("_Smoothness", 0.2f);
            }

            LayOutPicture();
            if (changed && hasGrid) LayOutSpaces();
        }

        private void LayOutPicture()
        {
            if (pictureQuad == null) return;
            bool shown = picture != null;
            if (pictureQuad.gameObject.activeSelf != shown) pictureQuad.gameObject.SetActive(shown);
            pictureQuad.localPosition = new Vector3(matCentre.x, thickness + 0.0005f, matCentre.y);
            pictureQuad.localRotation = Quaternion.Euler(90f, 0f, 0f); // picture top toward the mat's far side
            pictureQuad.localScale = new Vector3(matSize.x, matSize.y, 1f);
        }

        // A built-in quad without its collider (the mat's own surface takes the clicks), casting no shadow.
        private static GameObject CreateFlatQuad(string name, Material material)
        {
            GameObject quad = GameObject.CreatePrimitive(PrimitiveType.Quad);
            quad.name = name;
            Collider collider = quad.GetComponent<Collider>();
            if (collider != null) Destroy(collider);
            MeshRenderer renderer = quad.GetComponent<MeshRenderer>();
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            return quad;
        }

        private Renderer FindSpaceRenderer(string name)
        {
            Renderer[] renderers = spaceTemplate.GetComponentsInChildren<Renderer>(true);
            for (int i = 0; i < renderers.Length; i++)
            {
                if (renderers[i] != null && renderers[i].name == name) return renderers[i];
            }

            return null;
        }

        private static void SetColour(Material material, Color colour)
        {
            if (material.HasProperty("_BaseColor")) material.SetColor("_BaseColor", colour);
            if (material.HasProperty("_Color")) material.SetColor("_Color", colour);
        }

        private void OnDestroy()
        {
            if (pictureMaterial != null) Destroy(pictureMaterial);
            if (outlineMaterial != null) Destroy(outlineMaterial);
            if (outlineMesh != null) Destroy(outlineMesh);
            if (hexMesh != null) Destroy(hexMesh);
            if (hexRingMesh != null) Destroy(hexRingMesh);
        }

        /// <summary>
        /// T-1 (owner, 2026-10-23: the play area is a 35 x 24" playmat): the mat is drawn this big (never smaller than
        /// its spaces with their frame), centred on <paramref name="localCentre"/> (mat-local x/z); the spaces stay
        /// where they are.
        /// </summary>
        public void SetMatSize(float width, float depth, Vector2 localCentre)
        {
            if (!hasGrid || !IsComplete) return;
            LayOutMat(new Vector2(Mathf.Max(width, Grid.Width), Mathf.Max(depth, Grid.Depth)), localCentre);
        }

        private void LayOutMat(Vector2 size, Vector2 centre)
        {
            matSize = size;
            matCentre = centre;
            frame.localPosition = new Vector3(centre.x, thickness * 0.5f, centre.y);
            frame.localScale = new Vector3(size.x, thickness, size.y);
            surface.center = new Vector3(centre.x, thickness * 0.5f, centre.y);
            surface.size = new Vector3(size.x, thickness, size.y);
            LayOutPicture();
        }

        public void SetSurfaceEnabled(bool enabled)
        {
            if (surface != null) surface.enabled = enabled;
        }

        /// <summary>The centre (on the mat top) of the space under a world point; false off the spaces area.</summary>
        public bool TryNearestSpace(Vector3 worldPoint, out Vector3 spaceCentre)
        {
            spaceCentre = Vector3.zero;
            if (!hasGrid) return false;
            Vector3 local = transform.InverseTransformPoint(worldPoint);
            if (!Grid.TryNearestSpace(local.x, local.z, out int column, out int row)) return false;
            Grid.SpaceCentre(column, row, out float x, out float z);
            spaceCentre = transform.TransformPoint(new Vector3(x, thickness, z));
            return true;
        }

        /// <summary>True when a world point lies on the mat, frame included (for its right-click menu).</summary>
        public bool Contains(Vector3 worldPoint)
        {
            if (!hasGrid) return false;
            Vector3 local = transform.InverseTransformPoint(worldPoint);
            return Mathf.Abs(local.x - matCentre.x) <= matSize.x * 0.5f && Mathf.Abs(local.z - matCentre.y) <= matSize.y * 0.5f;
        }
    }
}
