using System.Collections.Generic;
using System.Globalization;
using UnityEngine;

namespace IronManGame
{
    /// <summary>
    /// Loads the Kenney CC0 models at runtime from OBJ text files in
    /// Assets/Resources/Models (converted from the original GLBs).
    ///
    /// Why not import the GLBs directly? Unity has no built-in glTF
    /// importer; that needs the glTFast package. Converting to OBJ
    /// plus this small loader keeps the project dependency-free and
    /// deterministic: materials (colors + optional colormap texture)
    /// are baked into "#mat" comment lines in each OBJ file, and the
    /// loader builds one submesh per material.
    /// v0.1.16: face corners are parsed as full v/vt/vn triples
    /// and deduped, so Blender exports (split normals/UVs, flat
    /// faceted shading on the cave model) load correctly beside
    /// the aligned-index Kenney files. LoadMesh exposes the raw
    /// mesh + submesh material names for the cave, whose PBR
    /// materials are assigned by WorldBuilder.
    /// </summary>
    public static class ObjModelLoader
    {
        private static readonly Dictionary<string, GameObject> Cache =
            new Dictionary<string, GameObject>();
        private static Texture2D _colormap;
        private static bool _colormapTried;

        /// <summary>
        /// Returns a fresh instance of the named model (e.g. "barrel"),
        /// or an empty GameObject if the file is missing, so a partial
        /// install degrades instead of crashing.
        /// </summary>
        public static GameObject Load(string modelName)
        {
            GameObject prefab;
            if (!Cache.TryGetValue(modelName, out prefab))
            {
                prefab = BuildPrefab(modelName);
                Cache[modelName] = prefab;
            }
            if (prefab == null)
                return new GameObject(modelName + " (missing)");
            GameObject instance = Object.Instantiate(prefab);
            instance.SetActive(true);
            return instance;
        }

        private static Texture2D Colormap()
        {
            if (!_colormapTried)
            {
                _colormapTried = true;
                _colormap = Resources.Load<Texture2D>("Models/colormap");
                if (_colormap == null)
                {
                    // GitHub copy ships the texture base64-encoded
                    // (colormap.png.b64.txt) because our push path is
                    // text-only; decode it at runtime.
                    TextAsset b64 = Resources.Load<TextAsset>(
                        "Models/colormap.png.b64");
                    if (b64 != null)
                    {
                        byte[] bytes = System.Convert.FromBase64String(
                            b64.text.Trim());
                        var tex = new Texture2D(2, 2);
                        if (tex.LoadImage(bytes))
                            _colormap = tex;
                    }
                }
            }
            return _colormap;
        }

        /// <summary>
        /// Parses a model into a Mesh with one submesh per usemtl
        /// material; materialNames[i] names submesh i. Returns
        /// null (and empty names) when the file is missing.
        /// </summary>
        public static Mesh LoadMesh(string modelName,
            out string[] materialNames,
            out Dictionary<string, Color> materialColors)
        {
            materialNames = new string[0];
            materialColors = new Dictionary<string, Color>();
            TextAsset asset = Resources.Load<TextAsset>(
                "Models/" + modelName + ".obj");
            if (asset == null)
            {
                Debug.LogWarning(
                    "IronManGame: model not found: " + modelName);
                return null;
            }

            var srcVerts = new List<Vector3>();
            var srcNormals = new List<Vector3>();
            var srcUvs = new List<Vector2>();
            var verts = new List<Vector3>();
            var normals = new List<Vector3>();
            var uvs = new List<Vector2>();
            var cornerCache = new Dictionary<string, int>();
            var subTris = new Dictionary<string, List<int>>();
            var subOrder = new List<string>();
            string currentMat = "default";
            materialColors[currentMat] = Color.white;

            string[] lines = asset.text.Split('\n');
            for (int li = 0; li < lines.Length; li++)
            {
                string line = lines[li].Trim();
                if (line.Length == 0) continue;
                if (line.StartsWith("#mat "))
                {
                    string[] p = line.Split(' ');
                    if (p.Length >= 6)
                        materialColors[p[1]] = new Color(
                            Parse(p[2]), Parse(p[3]), Parse(p[4]));
                }
                else if (line.StartsWith("v "))
                {
                    string[] p = line.Split(' ');
                    srcVerts.Add(new Vector3(
                        Parse(p[1]), Parse(p[2]), Parse(p[3])));
                }
                else if (line.StartsWith("vn "))
                {
                    string[] p = line.Split(' ');
                    srcNormals.Add(new Vector3(
                        Parse(p[1]), Parse(p[2]), Parse(p[3])));
                }
                else if (line.StartsWith("vt "))
                {
                    string[] p = line.Split(' ');
                    srcUvs.Add(new Vector2(Parse(p[1]), Parse(p[2])));
                }
                else if (line.StartsWith("usemtl "))
                {
                    currentMat = line.Substring(7).Trim();
                    if (!subTris.ContainsKey(currentMat))
                    {
                        subTris[currentMat] = new List<int>();
                        subOrder.Add(currentMat);
                        if (!materialColors.ContainsKey(currentMat))
                            materialColors[currentMat] = Color.white;
                    }
                }
                else if (line.StartsWith("f "))
                {
                    string[] p = line.Split(' ');
                    if (p.Length < 4) continue;
                    List<int> tris;
                    if (!subTris.TryGetValue(currentMat, out tris))
                    {
                        tris = new List<int>();
                        subTris[currentMat] = tris;
                        subOrder.Add(currentMat);
                    }
                    int first = CornerIndex(p[1], srcVerts,
                        srcNormals, srcUvs, verts, normals, uvs,
                        cornerCache);
                    for (int i = 2; i + 1 < p.Length; i++)
                    {
                        tris.Add(first);
                        tris.Add(CornerIndex(p[i], srcVerts,
                            srcNormals, srcUvs, verts, normals,
                            uvs, cornerCache));
                        tris.Add(CornerIndex(p[i + 1], srcVerts,
                            srcNormals, srcUvs, verts, normals,
                            uvs, cornerCache));
                    }
                }
            }

            if (verts.Count == 0) return null;

            var mesh = new Mesh { name = modelName };
            if (verts.Count > 65000)
                mesh.indexFormat =
                    UnityEngine.Rendering.IndexFormat.UInt32;
            mesh.SetVertices(verts);
            bool hasNormals = normals.Count == verts.Count
                && srcNormals.Count > 0;
            if (hasNormals) mesh.SetNormals(normals);
            if (srcUvs.Count > 0) mesh.SetUVs(0, uvs);
            mesh.subMeshCount = subOrder.Count;
            for (int sub = 0; sub < subOrder.Count; sub++)
                mesh.SetTriangles(subTris[subOrder[sub]], sub);
            if (!hasNormals) mesh.RecalculateNormals();
            mesh.RecalculateTangents();
            mesh.RecalculateBounds();
            materialNames = subOrder.ToArray();
            return mesh;
        }

        private static int CornerIndex(string token,
            List<Vector3> srcVerts, List<Vector3> srcNormals,
            List<Vector2> srcUvs, List<Vector3> verts,
            List<Vector3> normals, List<Vector2> uvs,
            Dictionary<string, int> cache)
        {
            int cached;
            if (cache.TryGetValue(token, out cached)) return cached;
            string[] parts = token.Split('/');
            int vi = ObjIndex(parts[0], srcVerts.Count);
            int ti = parts.Length > 1 && parts[1].Length > 0
                ? ObjIndex(parts[1], srcUvs.Count) : -1;
            int ni = parts.Length > 2 && parts[2].Length > 0
                ? ObjIndex(parts[2], srcNormals.Count) : -1;
            int idx = verts.Count;
            verts.Add(vi >= 0 ? srcVerts[vi] : Vector3.zero);
            normals.Add(ni >= 0 ? srcNormals[ni] : Vector3.up);
            uvs.Add(ti >= 0 ? srcUvs[ti] : Vector2.zero);
            cache[token] = idx;
            return idx;
        }

        private static int ObjIndex(string num, int count)
        {
            int idx;
            if (!int.TryParse(num, NumberStyles.Integer,
                    CultureInfo.InvariantCulture, out idx))
                return -1;
            if (idx < 0) idx = count + idx + 1;
            return idx >= 1 && idx <= count ? idx - 1 : -1;
        }

        private static GameObject BuildPrefab(string modelName)
        {
            string[] subOrder;
            Dictionary<string, Color> colors;
            Mesh mesh = LoadMesh(modelName, out subOrder, out colors);
            if (mesh == null) return null;

            // Texture flag rides in the #mat lines; re-read them
            // cheaply for the Kenney colormap models.
            var texMats = new HashSet<string>();
            TextAsset asset = Resources.Load<TextAsset>(
                "Models/" + modelName + ".obj");
            if (asset != null)
            {
                foreach (string raw in asset.text.Split('\n'))
                {
                    string line = raw.Trim();
                    if (!line.StartsWith("#mat ")) continue;
                    string[] p = line.Split(' ');
                    if (p.Length >= 6 && p[5] == "1")
                        texMats.Add(p[1]);
                }
            }

            var materials = new Material[subOrder.Length];
            for (int sIdx = 0; sIdx < subOrder.Length; sIdx++)
            {
                string matName = subOrder[sIdx];
                Color col;
                if (!colors.TryGetValue(matName, out col))
                    col = Color.white;
                var mat = new Material(Shader.Find("Standard"))
                {
                    name = matName,
                    color = col
                };
                mat.SetFloat("_Metallic", 0.25f);
                mat.SetFloat("_Glossiness", 0.35f);
                if (texMats.Contains(matName) && Colormap() != null)
                {
                    mat.mainTexture = Colormap();
                    mat.color = Color.white;
                }
                materials[sIdx] = mat;
            }

            var go = new GameObject(modelName);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = go.AddComponent<MeshRenderer>();
            renderer.sharedMaterials = materials;
            renderer.shadowCastingMode =
                UnityEngine.Rendering.ShadowCastingMode.On;
            go.SetActive(false);
            Object.DontDestroyOnLoad(go);
            return go;
        }

        private static float Parse(string s)
        {
            float v;
            float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v);
            return v;
        }
    }
}
