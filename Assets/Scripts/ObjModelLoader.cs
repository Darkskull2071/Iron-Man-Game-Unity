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
    /// </summary>
    public static class ObjModelLoader
    {
        private static readonly Dictionary<string, GameObject> Cache =
            new Dictionary<string, GameObject>();
        private static Texture2D _colormap;
        private static bool _colormapTried;

        private struct MatDef
        {
            public Color Color;
            public bool UseTexture;
        }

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

        private static GameObject BuildPrefab(string modelName)
        {
            TextAsset asset = Resources.Load<TextAsset>("Models/" + modelName + ".obj");
            if (asset == null)
            {
                Debug.LogWarning("IronManGame: model not found: " + modelName);
                return null;
            }

            var mats = new Dictionary<string, MatDef>();
            var verts = new List<Vector3>();
            var normals = new List<Vector3>();
            var uvs = new List<Vector2>();
            // Per-material triangle index lists (indices into verts).
            var subTris = new Dictionary<string, List<int>>();
            var subOrder = new List<string>();
            string currentMat = "default";
            mats[currentMat] = new MatDef { Color = Color.white, UseTexture = false };

            string[] lines = asset.text.Split('\n');
            for (int li = 0; li < lines.Length; li++)
            {
                string line = lines[li].Trim();
                if (line.Length == 0) continue;
                if (line.StartsWith("#mat "))
                {
                    string[] p = line.Split(' ');
                    if (p.Length >= 6)
                    {
                        mats[p[1]] = new MatDef
                        {
                            Color = new Color(Parse(p[2]), Parse(p[3]), Parse(p[4])),
                            UseTexture = p[5] == "1"
                        };
                    }
                }
                else if (line.StartsWith("v "))
                {
                    string[] p = line.Split(' ');
                    verts.Add(new Vector3(Parse(p[1]), Parse(p[2]), Parse(p[3])));
                }
                else if (line.StartsWith("vn "))
                {
                    string[] p = line.Split(' ');
                    normals.Add(new Vector3(Parse(p[1]), Parse(p[2]), Parse(p[3])));
                }
                else if (line.StartsWith("vt "))
                {
                    string[] p = line.Split(' ');
                    uvs.Add(new Vector2(Parse(p[1]), Parse(p[2])));
                }
                else if (line.StartsWith("usemtl "))
                {
                    currentMat = line.Substring(7).Trim();
                    if (!subTris.ContainsKey(currentMat))
                    {
                        subTris[currentMat] = new List<int>();
                        subOrder.Add(currentMat);
                        if (!mats.ContainsKey(currentMat))
                            mats[currentMat] = new MatDef { Color = Color.white, UseTexture = false };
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
                    // Fan-triangulate (our files are already triangles).
                    int first = FaceIndex(p[1]);
                    for (int i = 2; i + 1 < p.Length; i++)
                    {
                        tris.Add(first);
                        tris.Add(FaceIndex(p[i]));
                        tris.Add(FaceIndex(p[i + 1]));
                    }
                }
            }

            if (verts.Count == 0) return null;

            var mesh = new Mesh { name = modelName };
            if (verts.Count > 65000)
                mesh.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
            mesh.SetVertices(verts);
            if (normals.Count == verts.Count) mesh.SetNormals(normals);
            if (uvs.Count == verts.Count) mesh.SetUVs(0, uvs);
            mesh.subMeshCount = subOrder.Count;
            var materials = new Material[subOrder.Count];
            for (int s = 0; s < subOrder.Count; s++)
            {
                mesh.SetTriangles(subTris[subOrder[s]], s);
                MatDef def = mats[subOrder[s]];
                Shader shader = IronManGame.HdrpActive
                    ? Shader.Find("HDRP/Lit") : null;
                bool hdrp = shader != null;
                if (!hdrp) shader = Shader.Find("Standard");
                var mat = new Material(shader)
                {
                    name = subOrder[s]
                };
                mat.SetFloat("_Metallic", 0.25f);
                if (hdrp)
                {
                    mat.SetColor("_BaseColor", def.Color);
                    mat.SetFloat("_Smoothness", 0.35f);
                    if (def.UseTexture && Colormap() != null)
                    {
                        mat.SetTexture("_BaseColorMap",
                            Colormap());
                        mat.SetColor("_BaseColor", Color.white);
                    }
                }
                else
                {
                    mat.color = def.Color;
                    mat.SetFloat("_Glossiness", 0.35f);
                    if (def.UseTexture && Colormap() != null)
                    {
                        mat.mainTexture = Colormap();
                        mat.color = Color.white;
                    }
                }
                materials[s] = mat;
            }
            if (normals.Count != verts.Count) mesh.RecalculateNormals();
            mesh.RecalculateBounds();

            var go = new GameObject(modelName);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = go.AddComponent<MeshRenderer>();
            renderer.sharedMaterials = materials;
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.On;
            go.SetActive(false); // template; instances are activated on clone
            Object.DontDestroyOnLoad(go);
            return go;
        }

        private static int FaceIndex(string token)
        {
            int slash = token.IndexOf('/');
            string num = slash >= 0 ? token.Substring(0, slash) : token;
            int idx;
            int.TryParse(num, NumberStyles.Integer, CultureInfo.InvariantCulture, out idx);
            return idx - 1; // OBJ is 1-based; our files never use negative indices
        }

        private static float Parse(string s)
        {
            float v;
            float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v);
            return v;
        }
    }
}
