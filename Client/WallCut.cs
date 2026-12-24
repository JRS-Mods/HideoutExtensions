using System;
using System.Collections.Generic;
using System.Linq;
using EFT;
using UnityEngine;
using UnityEngine.Bindings;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace HideoutExtensions
{
    /// <summary>
    /// Real doorways through the hideout's own walls. The game keeps its wall meshes on the graphics card only, so each
    /// mesh a doorway goes through (wall, its shadow copy, its colliders, paint over it) is read back from there once,
    /// the doorway's box is cut out of a copy (triangles clipped to what's outside the box, every vertex attribute carried
    /// over), and the copy takes the original's place in its renderer or collider. The originals go back before every
    /// new layout and when the hideout unloads. If anything can't be cut, or a doorway is still blocked after, nothing
    /// is changed and the caller keeps its teleporting doorways.
    /// </summary>
    internal static class WallCut
    {
        /// <summary>A doorway's box through a wall: from the floor to the doorway's top, a little past both wall faces.</summary>
        internal sealed class Hole
        {
            public string Name;
            public Vector3 Centre, Half;
            public Quaternion Rotation;
            public Matrix4x4 ToBox;
            public Bounds World;
        }

        private const float Margin = .06f, FloorClear = .01f;
        private static readonly Dictionary<Mesh, Source> sources = new Dictionary<Mesh, Source>();
        private static readonly List<Swap> swaps = new List<Swap>();
        private static string applied;
        // What the last cut went over: its holes, and every part it found in their way.
        private static List<Hole> currentHoles = new List<Hole>();
        private static readonly HashSet<int> partsLookedAt = new HashSet<int>();

        private sealed class Swap { public MeshFilter Filter; public MeshCollider Collider; public Mesh Original, Cut; }

        // Only structure is cut: walls, the overview cap, room shells (all far bigger than this). Anything smaller standing
        // in a doorway is a prop (crates, tyres, barrels...): cutting those left them sliced in half along the doorway's
        // sides, so a prop that really stands in the doorway is hidden whole instead, and one that only touches its edge
        // is left as it is.
        private const float StructureSize = 5f, EdgeSlack = .12f;
        private static readonly List<(Renderer r, bool was)> hiddenRenderers = new List<(Renderer, bool)>();
        private static readonly List<(Collider c, bool was)> hiddenColliders = new List<(Collider, bool)>();

        private static bool IsStructure(Bounds b) => Mathf.Max(b.size.x, b.size.z) >= StructureSize;

        private static bool IsGroup(string name) =>
            name.StartsWith("level", StringComparison.Ordinal) || name == "highlight_transform" || name == "immediate_enable" ||
            name == "light_levels" || name == "Floor" || name == "Wall" || name.StartsWith("garbage", StringComparison.Ordinal) ||
            name.StartsWith("module_", StringComparison.Ordinal);

        // Mesh bounds of everything under t, switched off or not (Renderer.bounds is empty on switched-off parts).
        private static Bounds? MeshBounds(Transform t)
        {
            Bounds? all = null;
            foreach (MeshFilter f in t.GetComponentsInChildren<MeshFilter>(true))
                if (f.sharedMesh != null) { Bounds b = WorldBounds(f.sharedMesh.bounds, f.transform.localToWorldMatrix); if (all == null) all = b; else { Bounds a = all.Value; a.Encapsulate(b); all = a; } }
            foreach (MeshCollider c in t.GetComponentsInChildren<MeshCollider>(true))
                if (c.sharedMesh != null) { Bounds b = WorldBounds(c.sharedMesh.bounds, c.transform.localToWorldMatrix); if (all == null) all = b; else { Bounds a = all.Value; a.Encapsulate(b); all = a; } }
            return all;
        }

        // The whole prop a part belongs to: the biggest ancestor that's still prop-sized and not one of an area's groups.
        private static Transform PropOf(Transform part)
        {
            Transform thing = part;
            for (Transform up = part.parent; up != null && up.parent != null && !IsGroup(up.name); up = up.parent)
            {
                Bounds? b = MeshBounds(up);
                if (b == null || IsStructure(b.Value)) break;
                thing = up;
            }
            return thing;
        }

        // The doorway's box less a little round its sides and top, as a world box.
        private static Bounds Inner(Hole hole)
        {
            var half = new Vector3(Mathf.Max(.01f, hole.Half.x - EdgeSlack), Mathf.Max(.01f, hole.Half.y - EdgeSlack), hole.Half.z);
            var bounds = new Bounds(hole.Centre, Vector3.zero);
            for (int i = 0; i < 8; i++)
                bounds.Encapsulate(hole.Centre + hole.Rotation * Vector3.Scale(half, Geometry.Corner(i)));
            return bounds;
        }

        private static void Hide(Transform prop)
        {
            foreach (Renderer r in prop.GetComponentsInChildren<Renderer>(true)) { hiddenRenderers.Add((r, r.enabled)); r.enabled = false; }
            foreach (Collider c in prop.GetComponentsInChildren<Collider>(true)) { hiddenColliders.Add((c, c.enabled)); c.enabled = false; }
        }

        /// <summary>The box through the wall between doorway sides <paramref name="a"/> (facing out of its wall) and <paramref name="b"/>.</summary>
        public static Hole Box(string name, Vector3 a, float facing, Vector3 b, float width, float height)
        {
            Quaternion turn = Quaternion.Euler(0, facing, 0);
            float depth = Mathf.Abs(Vector3.Dot(b - a, turn * Vector3.forward));
            Vector3 centre = (a + b) / 2;
            centre.y = a.y + (FloorClear + height) / 2;
            var hole = new Hole { Name = name, Centre = centre, Rotation = turn, Half = new Vector3(width / 2, (height - FloorClear) / 2, depth / 2 + Margin) };
            hole.ToBox = Matrix4x4.TRS(centre, turn, Vector3.one).inverse;
            var bounds = new Bounds(centre, Vector3.zero);
            for (int i = 0; i < 8; i++)
                bounds.Encapsulate(centre + turn * Vector3.Scale(hole.Half, Geometry.Corner(i)));
            hole.World = bounds;
            return hole;
        }

        // Where Hideout Interiors keeps what you've put in the hideout. It's yours to move, so it never stops a doorway being
        // cut: the doorway's opened, and the log says what's standing in it.
        private const string DecorRoot = "Hideout extensions decor";
        private static HashSet<string> appliedOpen = new HashSet<string>();

        private static bool IsDecor(Transform t)
        {
            for (; t != null; t = t.parent) if (t.parent == null && t.name == DecorRoot) return true;
            return false;
        }

        /// <summary>
        /// Cuts every hole it can into whatever of <paramref name="scene"/> it goes through (leaving out
        /// <paramref name="skip"/> and players). A room whose doorway can't be cut (nothing there to cut, or something the
        /// cut can't open still in it) is left out, and the rest are cut without it. Gives the names of the rooms whose
        /// doorways are open; the others keep their teleporting doorways.
        /// </summary>
        public static HashSet<string> Apply(Scene scene, Transform skip, IList<Hole> holes)
        {
            string key = string.Join("|", holes.Select(h => $"{h.Name}@{h.Centre.ToString("F3")}/{h.Half.ToString("F3")}/{h.Rotation.ToString("F4")}"));
            if (key == applied && swaps.All(s => (s.Filter != null || s.Collider != null) && s.Cut != null)) return new HashSet<string>(appliedOpen);
            var left = holes.ToList();
            while (true)
            {
                string failed = TryAll(scene, skip, left);
                if (failed == null) break;
                left.RemoveAll(h => h.Name == failed);
            }
            applied = key;
            appliedOpen = new HashSet<string>(left.Select(h => h.Name));
            return new HashSet<string>(appliedOpen);
        }

        // One try at cutting all of these: null if they're all open, or the name of the room whose doorway couldn't be (and
        // the walls are as the game has them again).
        private static string TryAll(Scene scene, Transform skip, List<Hole> holes)
        {
            Restore();
            currentHoles = holes.ToList();
            partsLookedAt.Clear();
            if (holes.Count == 0) return null;
            try
            {
                bool Skip(Component c) => c == null || c.gameObject.scene != scene || c.transform.IsChildOf(skip) || c.GetComponentInParent<Player>() != null;
                // Switched-off parts count too if they're an area's level (the game switches built levels on after the
                // hideout loads, and on upgrades); other switched-off parts of the scene are old pieces it never shows.
                bool Shown(Component c)
                {
                    if (c.gameObject.activeInHierarchy) return true;
                    for (Transform t = c.transform; t != null; t = t.parent) if (t.name.StartsWith("level", StringComparison.Ordinal)) return true;
                    return false;
                }
                var targets = new Dictionary<Component, List<Hole>>();
                var props = new HashSet<Transform>();
                var doorways = holes.Select(Inner).ToList();
                var looked = new List<string>();
                foreach (GameObject top in scene.GetRootGameObjects())
                    foreach (Component part in top.GetComponentsInChildren<MeshFilter>(true).Where(f => f.sharedMesh != null && f.TryGetComponent(out MeshRenderer _)).Cast<Component>()
                                 .Concat(top.GetComponentsInChildren<MeshCollider>(true).Where(c => !c.convex && c.sharedMesh != null)))
                    {
                        if (Skip(part) || !Shown(part)) continue;
                        Mesh mesh = part is MeshFilter f ? f.sharedMesh : ((MeshCollider)part).sharedMesh;
                        Bounds bounds = WorldBounds(mesh.bounds, part.transform.localToWorldMatrix);
                        var list = holes.Where(h => bounds.Intersects(h.World)).ToList();
                        if (list.Count == 0) continue;
                        partsLookedAt.Add(part.GetInstanceID());
                        if (!IsStructure(bounds))
                        {
                            if (!IsDecor(part.transform) && doorways.Any(b => b.Intersects(bounds))) props.Add(PropOf(part.transform));
                            continue;
                        }
                        targets[part] = list;
                        looked.Add(Geometry.Path(part.transform));
                    }

                var opened = new Dictionary<Hole, (bool seen, bool solid)>();
                foreach (var target in targets)
                {
                    var filter = target.Key as MeshFilter;
                    var collider = target.Key as MeshCollider;
                    Mesh original = filter != null ? filter.sharedMesh : collider.sharedMesh;
                    if (!sources.TryGetValue(original, out Source source)) sources[original] = source = Source.Read(original);
                    var through = new HashSet<Hole>();
                    Mesh cut = source.Cut(original, target.Key.transform.localToWorldMatrix, target.Value, through);
                    if (cut == null) continue;
                    foreach (Hole hole in through)
                    {
                        opened.TryGetValue(hole, out var o);
                        opened[hole] = (o.seen || filter != null, o.solid || collider != null);
                    }
                    swaps.Add(new Swap { Filter = filter, Collider = collider, Original = original, Cut = cut });
                    if (filter != null) filter.sharedMesh = cut;
                    else collider.sharedMesh = cut;
                }

                // A doorway nothing was cut for would be a frame on a solid wall: then not at all.
                foreach (Hole hole in holes)
                {
                    opened.TryGetValue(hole, out var o);
                    if (o.seen && o.solid) continue;
                    string missing = !o.seen && !o.solid ? "anything" : o.seen ? "a collider" : "a visible wall";
                    Plugin.Log.LogWarning($"'{hole.Name}': didn't find {missing} to cut where its doorway goes " +
                                          $"(looked at {(looked.Count == 0 ? "nothing" : string.Join(", ", looked))}); its doors teleport instead.");
                    Restore();
                    return hole.Name;
                }

                foreach (Transform prop in props) Hide(prop);
                if (props.Count > 0)
                    Plugin.Log.LogInfo($"Hidden while their doorways are open (they stand in them): {string.Join(", ", props.Select(p => Geometry.Path(p)))}.");

                // Still blocked for you (something the cut can't open, like a box collider): not that room's. What you've
                // put there yourself doesn't count: you can move it, and it's said so you know to.
                int player = LayerMask.NameToLayer("Player");
                int solid = 0;
                for (int layer = 0; layer < 32; layer++) if (player < 0 || !Physics.GetIgnoreLayerCollision(player, layer)) solid |= 1 << layer;
                foreach (Hole hole in holes)
                {
                    var inner = new Vector3(hole.Half.x - .12f, hole.Half.y - .15f, hole.Half.z - Margin);
                    var inIt = Physics.OverlapBox(hole.Centre, inner, hole.Rotation, solid, QueryTriggerInteraction.Ignore).Where(c => !Skip(c)).ToList();
                    var decor = inIt.Where(c => IsDecor(c.transform)).ToList();
                    if (decor.Count > 0)
                        Plugin.Log.LogWarning($"'{hole.Name}': things you've put in the hideout stand in its doorway, so you may not get through until they're moved: " +
                                              $"{string.Join(", ", decor.Select(c => c.transform.name).Distinct())}.");
                    var blocking = inIt.Where(c => !IsDecor(c.transform)).ToList();
                    if (blocking.Count == 0) continue;
                    Plugin.Log.LogWarning($"'{hole.Name}': its doorway is still blocked by {string.Join(", ", blocking.Select(c => $"{c.GetType().Name} {Geometry.Path(c.transform)}"))}; its doors teleport instead.");
                    Restore();
                    return hole.Name;
                }
                Plugin.Log.LogInfo($"Doorways cut through the hideout's walls ({string.Join(", ", holes.Select(h => h.Name).Distinct())}): " +
                                   string.Join(", ", swaps.Select(s => (s.Collider != null ? "collider " : "") + Geometry.Path((s.Filter as Component ?? s.Collider).transform)
                                                                       + ((s.Filter as Component ?? s.Collider).gameObject.activeInHierarchy ? "" : " (not shown yet)"))) + ".");
                return null;
            }
            catch (Exception e)
            {
                Plugin.Log.LogError("The hideout's walls couldn't be cut for the doorways, so the doors teleport instead: " + e);
                Restore();
                // Nothing to single out: every room keeps its teleporting doorways.
                holes.Clear();
                return null;
            }
        }

        /// <summary>
        /// Something new stands where a doorway was cut. The game puts the walls in from its customization a moment after the
        /// hideout loads, and again when you pick another: the first cut then went through a stand-in that's since been switched
        /// off, and the real wall stands whole in the doorway.
        /// </summary>
        public static bool Stale(Transform style)
        {
            if (applied == null || currentHoles.Count == 0 || style == null) return false;
            foreach (MeshFilter filter in style.GetComponentsInChildren<MeshFilter>(false))
                if (filter.TryGetComponent(out MeshRenderer _) && Unseen(filter, filter.sharedMesh)) return true;
            foreach (MeshCollider collider in style.GetComponentsInChildren<MeshCollider>(false))
                if (!collider.convex && Unseen(collider, collider.sharedMesh)) return true;
            return false;
        }

        private static bool Unseen(Component part, Mesh mesh)
        {
            if (mesh == null || partsLookedAt.Contains(part.GetInstanceID())) return false;
            Bounds bounds = WorldBounds(mesh.bounds, part.transform.localToWorldMatrix);
            foreach (Hole hole in currentHoles) if (bounds.Intersects(hole.World)) return true;
            return false;
        }

        /// <summary>The next layout cuts everything again.</summary>
        public static void Invalidate() => Restore();

        /// <summary>Puts the game's own meshes back.</summary>
        public static void Restore()
        {
            foreach (Swap swap in swaps)
            {
                if (swap.Filter != null && swap.Filter.sharedMesh == swap.Cut) swap.Filter.sharedMesh = swap.Original;
                if (swap.Collider != null && swap.Collider.sharedMesh == swap.Cut) swap.Collider.sharedMesh = swap.Original;
                if (swap.Cut != null) UnityEngine.Object.Destroy(swap.Cut);
            }
            swaps.Clear();
            foreach (var (r, was) in hiddenRenderers) if (r != null) r.enabled = was;
            foreach (var (c, was) in hiddenColliders) if (c != null) c.enabled = was;
            hiddenRenderers.Clear();
            hiddenColliders.Clear();
            applied = null;
        }

        /// <summary>The hideout is gone: drop the copies and what was read back.</summary>
        public static void Forget()
        {
            Restore();
            sources.Clear();
        }

        private static Bounds WorldBounds(Bounds local, Matrix4x4 toWorld)
        {
            var bounds = new Bounds(toWorld.MultiplyPoint3x4(local.center), Vector3.zero);
            for (int i = 0; i < 8; i++)
                bounds.Encapsulate(toWorld.MultiplyPoint3x4(local.center + Vector3.Scale(local.extents, Geometry.Corner(i))));
            return bounds;
        }

        /// <summary>A mesh as read back from the graphics card: its raw vertex streams, layout, indices and submeshes.</summary>
        private sealed class Source
        {
            private VertexAttributeDescriptor[] attributes;
            private int[] offsets, strides;
            private byte[][] streams;
            private int vertexCount;
            private IndexFormat indexFormat;
            private int[][] indices;
            private SubMeshDescriptor[] subMeshes;

            public static Source Read(Mesh mesh)
            {
                var source = new Source { attributes = mesh.GetVertexAttributes(), vertexCount = mesh.vertexCount, indexFormat = mesh.indexFormat };
                source.offsets = source.attributes.Select(a => mesh.GetVertexAttributeOffset(a.attribute)).ToArray();
                int streamCount = mesh.vertexBufferCount;
                source.streams = new byte[streamCount][];
                source.strides = new int[streamCount];
                for (int s = 0; s < streamCount; s++)
                    source.streams[s] = Bytes(Mesh.GetVertexBufferImpl_Injected(mesh.m_CachedPtr, s), $"{mesh.name}'s vertex buffer {s}", out source.strides[s]);
                byte[] bytes = Bytes(Mesh.GetIndexBufferImpl_Injected(mesh.m_CachedPtr), $"{mesh.name}'s index buffer", out int size);
                var all = new int[bytes.Length / size];
                for (int i = 0; i < all.Length; i++) all[i] = size == 2 ? BitConverter.ToUInt16(bytes, i * 2) : (int)BitConverter.ToUInt32(bytes, i * 4);
                source.subMeshes = new SubMeshDescriptor[mesh.subMeshCount];
                source.indices = new int[mesh.subMeshCount][];
                for (int i = 0; i < mesh.subMeshCount; i++)
                {
                    SubMeshDescriptor sub = mesh.GetSubMesh(i);
                    source.subMeshes[i] = sub;
                    source.indices[i] = new int[sub.indexCount];
                    for (int k = 0; k < sub.indexCount; k++) source.indices[i][k] = sub.baseVertex + all[sub.indexStart + k];
                }
                return source;
            }

            // Straight from the engine's buffer. Mesh.GetVertexBuffer and GetIndexBuffer crash the game: the interop's versions
            // wrap the engine's pointer as if it were an IL2CPP object.
            private static unsafe byte[] Bytes(IntPtr buffer, string what, out int stride)
            {
                if (buffer == IntPtr.Zero) throw new InvalidOperationException(what + " isn't on the graphics card");
                try
                {
                    stride = GraphicsBuffer.get_stride_Injected(buffer);
                    var bytes = new byte[GraphicsBuffer.get_count_Injected(buffer) * stride];
                    if (bytes.Length == 0) throw new InvalidOperationException(what + " is empty");
                    fixed (byte* p = bytes)
                    {
                        var span = new ManagedSpanWrapper(p, bytes.Length);
                        GraphicsBuffer.InternalGetData_Injected(buffer, ref span, 0, 0, bytes.Length, 1);
                    }
                    return bytes;
                }
                finally { GraphicsBuffer.DestroyBuffer_Injected(buffer); }
            }

            /// <summary>
            /// A copy with the holes cut out (holes and mesh placed by <paramref name="toWorld"/>), or null if none touch
            /// it; <paramref name="through"/> gets the holes that took something out.
            /// </summary>
            public Mesh Cut(Mesh original, Matrix4x4 toWorld, List<Hole> holes, HashSet<Hole> through)
            {
                var copy = new Copy(this);
                foreach (Hole hole in holes) if (copy.Cut(hole.ToBox * toWorld, hole.Half)) through.Add(hole);
                return through.Count > 0 ? copy.Build(original.name + " (doorways)") : null;
            }

            /// <summary>The mesh being cut: the source's vertices plus new ones, and its triangles so far.</summary>
            private sealed class Copy
            {
                private readonly Source source;
                private readonly byte[][] data;
                private readonly List<Vector3> positions = new List<Vector3>();
                private readonly List<int>[] triangles;
                private int count;
                private readonly int position;

                public Copy(Source source)
                {
                    this.source = source;
                    data = source.streams.Select(s => (byte[])s.Clone()).ToArray();
                    count = source.vertexCount;
                    triangles = source.indices.Select(i => new List<int>(i)).ToArray();
                    position = Array.FindIndex(source.attributes, a => a.attribute == VertexAttribute.Position);
                    if (position < 0) throw new InvalidOperationException("a mesh without positions");
                    var value = new float[4];
                    for (int v = 0; v < count; v++) { Decode(position, v, value); positions.Add(new Vector3 { x = value[0], y = value[1], z = value[2] }); }
                }

                private struct Point { public Vector3 At, Weight; }

                /// <summary>Takes out what's inside the box (half size <paramref name="half"/> about the origin of <paramref name="toBox"/>).</summary>
                public bool Cut(Matrix4x4 toBox, Vector3 half)
                {
                    bool changed = false;
                    for (int s = 0; s < triangles.Length; s++)
                    {
                        if (source.subMeshes[s].topology != MeshTopology.Triangles) continue;
                        List<int> list = triangles[s];
                        var kept = new List<int>(list.Count);
                        for (int t = 0; t + 2 < list.Count; t += 3)
                        {
                            int i0 = list[t], i1 = list[t + 1], i2 = list[t + 2];
                            Vector3 a = Place(toBox, positions[i0]), b = Place(toBox, positions[i1]), c = Place(toBox, positions[i2]);
                            if (Clear(a.x, b.x, c.x, half.x) || Clear(a.y, b.y, c.y, half.y) || Clear(a.z, b.z, c.z, half.z))
                            {
                                kept.Add(i0); kept.Add(i1); kept.Add(i2);
                                continue;
                            }
                            changed = true;
                            var corners = new List<Point>
                            {
                                new Point { At = a, Weight = new Vector3(1, 0, 0) }, new Point { At = b, Weight = new Vector3(0, 1, 0) }, new Point { At = c, Weight = new Vector3(0, 0, 1) },
                            };
                            var made = new List<(Vector3 weight, int index)>();
                            // What's outside the box, in convex pieces: either side of it, then above and below, then in front and behind.
                            Emit(Clip(corners, 0, -1, half.x), i0, i1, i2, made, kept);
                            Emit(Clip(corners, 0, 1, half.x), i0, i1, i2, made, kept);
                            List<Point> across = Clip(Clip(corners, 0, 1, -half.x), 0, -1, -half.x);
                            Emit(Clip(across, 1, -1, half.y), i0, i1, i2, made, kept);
                            Emit(Clip(across, 1, 1, half.y), i0, i1, i2, made, kept);
                            List<Point> core = Clip(Clip(across, 1, 1, -half.y), 1, -1, -half.y);
                            Emit(Clip(core, 2, -1, half.z), i0, i1, i2, made, kept);
                            Emit(Clip(core, 2, 1, half.z), i0, i1, i2, made, kept);
                        }
                        triangles[s] = kept;
                    }
                    return changed;
                }

                // Plain floats: these run for every triangle, and Unity's vector maths is a call into the game each time.
                private static Vector3 Place(in Matrix4x4 m, Vector3 p) => new Vector3
                {
                    x = m.m00 * p.x + m.m01 * p.y + m.m02 * p.z + m.m03,
                    y = m.m10 * p.x + m.m11 * p.y + m.m12 * p.z + m.m13,
                    z = m.m20 * p.x + m.m21 * p.y + m.m22 * p.z + m.m23,
                };

                private static bool Clear(float a, float b, float c, float half) =>
                    (a <= -half && b <= -half && c <= -half) || (a >= half && b >= half && c >= half);

                // The part of the polygon where sign * coordinate >= limit.
                private static List<Point> Clip(List<Point> polygon, int axis, float sign, float limit)
                {
                    var result = new List<Point>(polygon.Count + 2);
                    for (int i = 0; i < polygon.Count; i++)
                    {
                        Point current = polygon[i], previous = polygon[(i + polygon.Count - 1) % polygon.Count];
                        float dc = sign * current.At[axis] - limit, dp = sign * previous.At[axis] - limit;
                        if ((dc >= 0) != (dp >= 0))
                        {
                            float t = dp / (dp - dc);
                            result.Add(new Point { At = Vector3.Lerp(previous.At, current.At, t), Weight = Vector3.Lerp(previous.Weight, current.Weight, t) });
                        }
                        if (dc >= 0) result.Add(current);
                    }
                    return result;
                }

                private void Emit(List<Point> polygon, int i0, int i1, int i2, List<(Vector3 weight, int index)> made, List<int> kept)
                {
                    if (polygon.Count < 3) return;
                    float area = 0;
                    for (int i = 1; i + 1 < polygon.Count; i++) area += Vector3.Cross(polygon[i].At - polygon[0].At, polygon[i + 1].At - polygon[0].At).magnitude;
                    if (area < 1e-6f) return;
                    var index = new int[polygon.Count];
                    for (int i = 0; i < polygon.Count; i++) index[i] = Vertex(polygon[i].Weight, i0, i1, i2, made);
                    for (int i = 1; i + 1 < polygon.Count; i++) { kept.Add(index[0]); kept.Add(index[i]); kept.Add(index[i + 1]); }
                }

                // A corner of the original triangle, or a new vertex blended from its three.
                private int Vertex(Vector3 w, int i0, int i1, int i2, List<(Vector3 weight, int index)> made)
                {
                    if (w.x > .99999f) return i0;
                    if (w.y > .99999f) return i1;
                    if (w.z > .99999f) return i2;
                    foreach (var m in made) if ((m.weight - w).sqrMagnitude < 1e-10f) return m.index;
                    int v = count++;
                    for (int s = 0; s < data.Length; s++)
                    {
                        int stride = source.strides[s];
                        if (data[s].Length < count * stride) Array.Resize(ref data[s], Math.Max(count * stride, data[s].Length * 2));
                        // Bytes no attribute covers (there shouldn't be any) come from the nearest corner.
                        int nearest = w.x >= w.y && w.x >= w.z ? i0 : w.y >= w.z ? i1 : i2;
                        Buffer.BlockCopy(data[s], nearest * stride, data[s], v * stride, stride);
                    }
                    var a = new float[4]; var b = new float[4]; var c = new float[4]; var o = new float[4];
                    for (int k = 0; k < source.attributes.Length; k++)
                    {
                        VertexAttributeFormat format = source.attributes[k].format;
                        if (format == VertexAttributeFormat.UInt8 || format == VertexAttributeFormat.SInt8 || format == VertexAttributeFormat.UInt16
                            || format == VertexAttributeFormat.SInt16 || format == VertexAttributeFormat.UInt32 || format == VertexAttributeFormat.SInt32) continue;
                        Decode(k, i0, a); Decode(k, i1, b); Decode(k, i2, c);
                        for (int d = 0; d < 4; d++) o[d] = a[d] * w.x + b[d] * w.y + c[d] * w.z;
                        VertexAttribute attribute = source.attributes[k].attribute;
                        if (attribute == VertexAttribute.Normal) { var n = new Vector3(o[0], o[1], o[2]).normalized; o[0] = n.x; o[1] = n.y; o[2] = n.z; }
                        if (attribute == VertexAttribute.Tangent) { var n = new Vector3(o[0], o[1], o[2]).normalized; o[0] = n.x; o[1] = n.y; o[2] = n.z; o[3] = a[3]; }
                        Encode(k, v, o);
                    }
                    var p = new float[4];
                    Decode(position, v, p);
                    positions.Add(new Vector3(p[0], p[1], p[2]));
                    made.Add((w, v));
                    return v;
                }

                private void Decode(int k, int vertex, float[] into)
                {
                    VertexAttributeDescriptor a = source.attributes[k];
                    byte[] bytes = data[a.stream];
                    int at = vertex * source.strides[a.stream] + source.offsets[k];
                    for (int d = 0; d < 4; d++) into[d] = 0;
                    for (int d = 0; d < a.dimension; d++)
                    {
                        switch (a.format)
                        {
                            case VertexAttributeFormat.Float32: into[d] = BitConverter.ToSingle(bytes, at + d * 4); break;
                            case VertexAttributeFormat.Float16: into[d] = FromHalf(BitConverter.ToUInt16(bytes, at + d * 2)); break;
                            case VertexAttributeFormat.UNorm8: into[d] = bytes[at + d] / 255f; break;
                            case VertexAttributeFormat.SNorm8: into[d] = Mathf.Max((sbyte)bytes[at + d] / 127f, -1); break;
                            case VertexAttributeFormat.UNorm16: into[d] = BitConverter.ToUInt16(bytes, at + d * 2) / 65535f; break;
                            case VertexAttributeFormat.SNorm16: into[d] = Mathf.Max(BitConverter.ToInt16(bytes, at + d * 2) / 32767f, -1); break;
                            default: return;
                        }
                    }
                }

                private void Encode(int k, int vertex, float[] value)
                {
                    VertexAttributeDescriptor a = source.attributes[k];
                    byte[] bytes = data[a.stream];
                    int at = vertex * source.strides[a.stream] + source.offsets[k];
                    for (int d = 0; d < a.dimension; d++)
                    {
                        float x = value[d];
                        switch (a.format)
                        {
                            case VertexAttributeFormat.Float32: Write(bytes, at + d * 4, BitConverter.GetBytes(x)); break;
                            case VertexAttributeFormat.Float16: Write(bytes, at + d * 2, BitConverter.GetBytes(ToHalf(x))); break;
                            case VertexAttributeFormat.UNorm8: bytes[at + d] = (byte)Mathf.RoundToInt(Mathf.Clamp01(x) * 255); break;
                            case VertexAttributeFormat.SNorm8: bytes[at + d] = (byte)(sbyte)Mathf.RoundToInt(Mathf.Clamp(x, -1, 1) * 127); break;
                            case VertexAttributeFormat.UNorm16: Write(bytes, at + d * 2, BitConverter.GetBytes((ushort)Mathf.RoundToInt(Mathf.Clamp01(x) * 65535))); break;
                            case VertexAttributeFormat.SNorm16: Write(bytes, at + d * 2, BitConverter.GetBytes((short)Mathf.RoundToInt(Mathf.Clamp(x, -1, 1) * 32767))); break;
                        }
                    }
                }

                private static void Write(byte[] into, int at, byte[] value) => Buffer.BlockCopy(value, 0, into, at, value.Length);

                // Unity's half-float conversions are engine calls: kept out of Decode and Encode, so those run (and are
                // tested) without the engine when a mesh has no half floats.
                [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
                private static float FromHalf(ushort half) => Mathf.HalfToFloat(half);

                [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
                private static ushort ToHalf(float value) => Mathf.FloatToHalf(value);

                public unsafe Mesh Build(string name)
                {
                    IndexFormat format = count > 65535 ? IndexFormat.UInt32 : source.indexFormat;
                    var mesh = new Mesh { name = name, indexFormat = format };
                    mesh.SetVertexBufferParams(count, source.attributes);
                    for (int s = 0; s < data.Length; s++)
                    {
                        if (mesh.GetVertexBufferStride(s) != source.strides[s]) { UnityEngine.Object.Destroy(mesh); throw new InvalidOperationException($"{name}: vertex layout came back different"); }
                        fixed (byte* p = data[s])
                        {
                            var span = new ManagedSpanWrapper(p, data[s].Length);
                            Mesh.InternalSetVertexBufferDataFromArray_Injected(mesh.m_CachedPtr, s, ref span, 0, 0, count * source.strides[s], 1, MeshUpdateFlags.Default);
                        }
                    }
                    int total = triangles.Sum(t => t.Count);
                    mesh.SetIndexBufferParams(total, format);
                    int start = 0;
                    var starts = new int[triangles.Length];
                    if (format == IndexFormat.UInt16)
                    {
                        var all = new ushort[total];
                        for (int s = 0; s < triangles.Length; s++) { starts[s] = start; foreach (int i in triangles[s]) all[start++] = (ushort)i; }
                        fixed (ushort* p = all) SetIndices(mesh, p, total, sizeof(ushort));
                    }
                    else
                    {
                        var all = new int[total];
                        for (int s = 0; s < triangles.Length; s++) { starts[s] = start; foreach (int i in triangles[s]) all[start++] = i; }
                        fixed (int* p = all) SetIndices(mesh, p, total, sizeof(int));
                    }
                    mesh.subMeshCount = triangles.Length;
                    for (int s = 0; s < triangles.Length; s++) mesh.SetSubMesh(s, new SubMeshDescriptor(starts[s], triangles[s].Count, source.subMeshes[s].topology));
                    mesh.RecalculateBounds();
                    mesh.UploadMeshData(false);
                    return mesh;
                }

                private static unsafe void SetIndices(Mesh mesh, void* indices, int count, int size)
                {
                    var span = new ManagedSpanWrapper(indices, count * size);
                    Mesh.InternalSetIndexBufferDataFromArray_Injected(mesh.m_CachedPtr, ref span, 0, 0, count, size, MeshUpdateFlags.Default);
                }
            }
        }
    }
}
