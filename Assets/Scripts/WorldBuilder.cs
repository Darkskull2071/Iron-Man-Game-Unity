using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace IronManGame
{
    /// <summary>
    /// Builds the entire world from code: cave (real sun through a
    /// roof crack), tunnel, cave workshop, pickups, turrets.
    /// v0.1.15: cave rebuilt from scratch, bigger and more
    /// realistic (Tucker: "rebuild the whole cave"). Main
    /// chamber x -22..22, z -19..19 (44x38 m, ~2x the old
    /// footprint), vaulted ceiling peaking ~15.5 m, larger
    /// skylight crack, zoned wake alcove (south), workshop
    /// (north-west), forge (east), storage ledges, suit stands
    /// (north-east), escape tunnel north to z=-48 with the pad
    /// at z=-44.5. Spawn (0, 0.1, 15) facing -Z.
    /// </summary>
    public partial class IronManGame
    {
        private readonly Dictionary<string, Material> _matCache =
            new Dictionary<string, Material>();
        private readonly Dictionary<string, Texture2D> _texCache =
            new Dictionary<string, Texture2D>();
        private readonly Dictionary<string, Texture2D> _normalCache =
            new Dictionary<string, Texture2D>();
        private readonly Dictionary<string, Texture2D> _pbrCache =
            new Dictionary<string, Texture2D>();
        private readonly Dictionary<string, Texture2D> _aoCache =
            new Dictionary<string, Texture2D>();
        private Mesh _rockMesh;
        private Mesh _coneDownMesh;
        private Mesh _coneUpMesh;
        private Transform _world;
        // Crepuscular-ray shaft pieces (v0.1.6): index 0 = outer
        // cone, 1 = core, 2+ = slim ray streaks. ApplyQuality()
        // trims the list on Low.
        private readonly List<GameObject> _shaftPieces =
            new List<GameObject>();
        private ParticleSystem _shaftDust;
        // v0.1.13 atmosphere + build FX.
        private ParticleSystem _caveDust;
        private ParticleSystem _tunnelDust;
        private readonly List<GameObject> _hazePlanes =
            new List<GameObject>();
        // v0.1.15 single-model cave: every shell grid (chamber
        // walls/wet band/vault/floor + tunnel) accumulates into
        // ONE generated mesh with material submeshes, finalized
        // as a single CaveModel GameObject with a MeshCollider.
        // No primitive assembly for the cave shell itself.
        private readonly List<Vector3> _caveVerts =
            new List<Vector3>();
        private readonly List<Vector2> _caveUvs =
            new List<Vector2>();
        private readonly List<List<int>> _caveSubTris =
            new List<List<int>>();
        private readonly List<Material> _caveMats =
            new List<Material>();
        private GameObject _holoGroup;
        private GameObject _holoRing;
        private ParticleSystem _weldFx;
        private Light _weldLight;
        // Procedural cave shell (v0.1.8): per-wall noise seeds,
        // shared by the shell mesh and the sconce placement so
        // sconces sit exactly on the displaced wall surface.
        private const float SeedSouth = 11.3f, SeedNorth = 23.7f,
            SeedWest = 37.1f, SeedEast = 53.9f;

        // ---------------------------------------------------------- materials

        private const int TexSize = 256;

        /// <summary>Perlin noise blended at the four corners so the
        /// texture tiles seamlessly at TexSize (v0.1.4: albedo and
        /// normal map share this height field, so bumps line up
        /// with the visible grain and neither shows a seam).</summary>
        private static float TileNoise(float x, float y, float scale,
            float offsetX, float offsetY)
        {
            float u = x / TexSize, v = y / TexSize;
            float fx = x * scale + offsetX, fy = y * scale + offsetY;
            float period = TexSize * scale;
            float a = Mathf.PerlinNoise(fx, fy);
            float b = Mathf.PerlinNoise(fx - period, fy);
            float c = Mathf.PerlinNoise(fx, fy - period);
            float d = Mathf.PerlinNoise(fx - period, fy - period);
            return Mathf.Lerp(Mathf.Lerp(a, b, u), Mathf.Lerp(c, d, u), v);
        }

        /// <summary>Procedural height for a surface kind, 0..~1.2.
        /// Single source for both the albedo grain and the normal
        /// map derived from it.</summary>
        private static float HeightValue(string kind, int x, int y)
        {
            float scale = kind == "rock" ? 0.055f
                : kind == "floor" ? 0.09f
                : kind == "wood" ? 0.02f : 0.14f;
            float contrast = kind == "metal" || kind == "suit" ? 0.16f : 0.42f;
            float n = TileNoise(x, y, scale, 0f, 0f) * 0.65f
                + TileNoise(x, y, scale * 3.1f, 40f, 0f) * 0.35f;
            if (kind == "wood")
                // 22 whole grain cycles per tile = seamless.
                n = 0.5f + 0.5f * Mathf.Sin(
                    (22f * y / TexSize + n * 1.93f) * Mathf.PI * 2f);
            return 1f - contrast + n * contrast * 1.4f;
        }

        private Texture2D NoiseTexture(string kind)
        {
            Texture2D tex;
            if (_texCache.TryGetValue(kind, out tex)) return tex;
            tex = new Texture2D(TexSize, TexSize, TextureFormat.RGB24, true)
            {
                wrapMode = TextureWrapMode.Repeat,
                filterMode = FilterMode.Trilinear,
                anisoLevel = 4,
                name = "noise_" + kind
            };
            var pixels = new Color[TexSize * TexSize];
            for (int y = 0; y < TexSize; y++)
            for (int x = 0; x < TexSize; x++)
            {
                float v = HeightValue(kind, x, y);
                pixels[y * TexSize + x] = new Color(v, v, v);
            }
            tex.SetPixels(pixels);
            tex.Apply();
            _texCache[kind] = tex;
            return tex;
        }

        /// <summary>Tangent-space normal map (v0.1.4) derived from
        /// the same height field as the albedo via a Sobel gradient.
        /// Generated in code — no binary asset, so it survives the
        /// text-only GitHub push / in-game updater. Linear texture,
        /// shared per surface kind across all materials.</summary>
        private Texture2D NormalTexture(string kind)
        {
            Texture2D tex;
            if (_normalCache.TryGetValue(kind, out tex)) return tex;
            // Tuned down from first estimates: wood grain and the
            // fine metal octave have steep pixel gradients and
            // would rib/sparkle at full strength.
            float strength = kind == "rock" ? 1.6f
                : kind == "floor" ? 1.3f
                : kind == "wood" ? 0.45f
                : kind == "metal" ? 0.5f : 0.4f; // suit: subtle
            var height = new float[TexSize * TexSize];
            for (int y = 0; y < TexSize; y++)
            for (int x = 0; x < TexSize; x++)
                height[y * TexSize + x] = HeightValue(kind, x, y);
            tex = new Texture2D(TexSize, TexSize, TextureFormat.RGB24,
                true, true) // mipmaps, linear (normal data, not color)
            {
                wrapMode = TextureWrapMode.Repeat,
                filterMode = FilterMode.Trilinear,
                anisoLevel = 4,
                name = "normal_" + kind
            };
            var pixels = new Color[TexSize * TexSize];
            for (int y = 0; y < TexSize; y++)
            for (int x = 0; x < TexSize; x++)
            {
                int xm = (x + TexSize - 1) % TexSize;
                int xp = (x + 1) % TexSize;
                int ym = (y + TexSize - 1) % TexSize;
                int yp = (y + 1) % TexSize;
                float tl = height[ym * TexSize + xm];
                float tc = height[ym * TexSize + x];
                float tr = height[ym * TexSize + xp];
                float ml = height[y * TexSize + xm];
                float mr = height[y * TexSize + xp];
                float bl = height[yp * TexSize + xm];
                float bc = height[yp * TexSize + x];
                float br = height[yp * TexSize + xp];
                float dx = (tr + 2f * mr + br) - (tl + 2f * ml + bl);
                float dy = (bl + 2f * bc + br) - (tl + 2f * tc + tr);
                var normal = new Vector3(-dx * strength,
                    -dy * strength, 1f).normalized;
                pixels[y * TexSize + x] = new Color(
                    normal.x * 0.5f + 0.5f,
                    normal.y * 0.5f + 0.5f,
                    normal.z * 0.5f + 0.5f);
            }
            tex.SetPixels(pixels);
            tex.Apply();
            _normalCache[kind] = tex;
            return tex;
        }


        /// <summary>Normalized height 0..1 for PBR/AO derivation.
        /// HeightValue ranges differ by kind (metal/suit are
        /// low-contrast), so normalize per kind.</summary>
        private static float Height01(string kind, int x, int y)
        {
            float h = HeightValue(kind, x, y);
            return kind == "metal" || kind == "suit"
                ? Mathf.InverseLerp(0.82f, 1.07f, h)
                : Mathf.InverseLerp(0.55f, 1.15f, h);
        }

        /// <summary>Metallic/smoothness map (v0.1.6), Unity Standard
        /// packing: RGB = metallic factor, A = smoothness factor.
        /// Both multiply the material's _Metallic/_Glossiness
        /// sliders, so the map encodes RELATIVE variation and the
        /// per-material values still set the base: worn high spots
        /// on metal/suit go smoother and more metallic, damp low
        /// patches on rock/floor pick up a slight sheen, wood grain
        /// ridges polish a little. Generated in code from the same
        /// height field as albedo/normal — no binary asset.</summary>
        private Texture2D MetallicGlossTexture(string kind)
        {
            Texture2D tex;
            if (_pbrCache.TryGetValue(kind, out tex)) return tex;
            tex = new Texture2D(TexSize, TexSize, TextureFormat.RGBA32,
                true, true) // mipmaps, linear (data, not color)
            {
                wrapMode = TextureWrapMode.Repeat,
                filterMode = FilterMode.Trilinear,
                anisoLevel = 4,
                name = "metallicgloss_" + kind
            };
            var pixels = new Color[TexSize * TexSize];
            for (int y = 0; y < TexSize; y++)
            for (int x = 0; x < TexSize; x++)
            {
                float t = Height01(kind, x, y); // 0 low .. 1 high
                // Large soft patches so variation isn't uniform.
                float patch = TileNoise(x, y, 0.02f, 80f, 30f);
                float worn = Mathf.SmoothStep(0.45f, 0.95f, t)
                    * (0.55f + 0.45f * patch);
                float damp = (1f - t) * (1f - t)
                    * Mathf.SmoothStep(0.35f, 0.85f, patch);
                float metallicFactor, smoothnessFactor;
                switch (kind)
                {
                    case "metal":
                        metallicFactor = 0.55f + 0.45f * worn;
                        smoothnessFactor = 0.45f + 0.55f * worn;
                        break;
                    case "suit":
                        metallicFactor = 0.60f + 0.40f * worn;
                        smoothnessFactor = 0.50f + 0.50f * worn;
                        break;
                    case "wood":
                        metallicFactor = 0.80f + 0.20f * t;
                        smoothnessFactor = 0.35f + 0.45f * t;
                        break;
                    case "floor":
                        metallicFactor = 0.70f + 0.30f * t;
                        smoothnessFactor = 0.22f + 0.63f * damp;
                        break;
                    default: // rock
                        metallicFactor = 0.70f + 0.30f * t;
                        smoothnessFactor = 0.15f + 0.85f * damp;
                        break;
                }
                pixels[y * TexSize + x] = new Color(metallicFactor,
                    metallicFactor, metallicFactor, smoothnessFactor);
            }
            tex.SetPixels(pixels);
            tex.Apply();
            _pbrCache[kind] = tex;
            return tex;
        }

        /// <summary>Ambient occlusion map (v0.1.6) from the height
        /// field: crevices/low areas darker, high spots full bright.
        /// Standard shader reads the green channel; all channels are
        /// set equal. _OcclusionStrength in Mat() sets how deep it
        /// goes per kind. No keyword needed for occlusion in the
        /// Standard shader — assigning the texture is enough.</summary>
        private Texture2D OcclusionTexture(string kind)
        {
            Texture2D tex;
            if (_aoCache.TryGetValue(kind, out tex)) return tex;
            tex = new Texture2D(TexSize, TexSize, TextureFormat.RGB24,
                true, true) // mipmaps, linear
            {
                wrapMode = TextureWrapMode.Repeat,
                filterMode = FilterMode.Trilinear,
                anisoLevel = 4,
                name = "occlusion_" + kind
            };
            float floorAo = kind == "rock" || kind == "floor" ? 0.42f
                : kind == "wood" ? 0.60f : 0.75f; // metal/suit: gentle
            var pixels = new Color[TexSize * TexSize];
            for (int y = 0; y < TexSize; y++)
            for (int x = 0; x < TexSize; x++)
            {
                float t = Height01(kind, x, y);
                float ao = Mathf.Lerp(floorAo, 1f, Mathf.Pow(t, 0.7f));
                pixels[y * TexSize + x] = new Color(ao, ao, ao);
            }
            tex.SetPixels(pixels);
            tex.Apply();
            _aoCache[kind] = tex;
            return tex;
        }

        /// <summary>Cached Standard material. emission &gt; 0 = emissive.</summary>
        private Material Mat(Color color, float roughness = 0.9f,
            float metallic = 0f, float emission = 0f, string texKind = null)
        {
            string key = color + "|" + roughness + "|" + metallic + "|"
                + emission + "|" + texKind;
            Material mat;
            if (_matCache.TryGetValue(key, out mat)) return mat;
            mat = new Material(Shader.Find("Standard")) { color = color };
            mat.SetFloat("_Metallic", metallic);
            mat.SetFloat("_Glossiness", 1f - roughness);
            if (texKind != null)
            {
                mat.mainTexture = NoiseTexture(texKind);
                mat.mainTextureScale = new Vector2(3f, 3f);
                // v0.1.4 normal mapping: procedural bump from the
                // same height field. Rock/floor strong but matte
                // (roughness stays 1 — no chrome-egg specular),
                // metal/suit subtle.
                mat.SetTexture("_BumpMap", NormalTexture(texKind));
                mat.SetTextureScale("_BumpMap", new Vector2(3f, 3f));
                mat.SetFloat("_BumpScale",
                    texKind == "rock" ? 1.0f
                    : texKind == "floor" ? 0.9f
                    : texKind == "wood" ? 0.7f
                    : texKind == "metal" ? 0.45f : 0.4f); // suit
                mat.EnableKeyword("_NORMALMAP");
                // v0.1.6 full PBR maps: metallic/smoothness
                // variation + baked-style AO, same height field.
                // The map multiplies the sliders, so give matte
                // kinds a small gloss floor or their damp-sheen
                // variation would be multiplied by zero.
                float glossFloor = texKind == "rock" ? 0.22f
                    : texKind == "floor" ? 0.20f
                    : texKind == "wood" ? 0.25f : 0f;
                if (1f - roughness < glossFloor)
                    mat.SetFloat("_Glossiness", glossFloor);
                mat.SetTexture("_MetallicGlossMap",
                    MetallicGlossTexture(texKind));
                mat.SetTextureScale("_MetallicGlossMap",
                    new Vector2(3f, 3f));
                mat.EnableKeyword("_METALLICGLOSSMAP");
                mat.SetTexture("_OcclusionMap",
                    OcclusionTexture(texKind));
                mat.SetTextureScale("_OcclusionMap",
                    new Vector2(3f, 3f));
                mat.SetFloat("_OcclusionStrength",
                    texKind == "rock" || texKind == "floor" ? 0.85f
                    : texKind == "wood" ? 0.7f : 0.55f);
            }
            if (emission > 0f)
            {
                mat.EnableKeyword("_EMISSION");
                mat.SetColor("_EmissionColor", color * emission);
            }
            _matCache[key] = mat;
            return mat;
        }

        private Material TransparentMat(Color color)
        {
            string key = "transparent|" + color;
            Material mat;
            if (_matCache.TryGetValue(key, out mat)) return mat;
            mat = new Material(Shader.Find("Standard")) { color = color };
            mat.SetFloat("_Mode", 3f); // transparent
            mat.SetInt("_SrcBlend", (int)BlendMode.SrcAlpha);
            mat.SetInt("_DstBlend", (int)BlendMode.OneMinusSrcAlpha);
            mat.SetInt("_ZWrite", 0);
            mat.DisableKeyword("_ALPHATEST_ON");
            mat.EnableKeyword("_ALPHABLEND_ON");
            mat.DisableKeyword("_ALPHAPREMULTIPLY_ON");
            mat.renderQueue = 3000;
            mat.EnableKeyword("_EMISSION");
            mat.SetColor("_EmissionColor", color * 1.4f); // v0.1.7: beam/rings bloom
            _matCache[key] = mat;
            return mat;
        }

        // ---------------------------------------------------------- primitives

        private GameObject Box(Transform parent, Vector3 pos, Vector3 size,
            Material mat, bool collider = false, Vector3 rot = default(Vector3),
            string name = "Box")
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
            go.name = name;
            go.transform.SetParent(parent, false);
            go.transform.localPosition = pos;
            go.transform.localRotation = Quaternion.Euler(rot);
            go.transform.localScale = size;
            go.GetComponent<Renderer>().sharedMaterial = mat;
            if (!collider) Destroy(go.GetComponent<Collider>());
            return go;
        }

        private GameObject Sphere(Transform parent, Vector3 pos, float radius,
            Material mat, Vector3 scale = default(Vector3), string name = "Sphere")
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            go.name = name;
            Destroy(go.GetComponent<Collider>());
            go.transform.SetParent(parent, false);
            go.transform.localPosition = pos;
            go.transform.localScale = scale == default(Vector3)
                ? Vector3.one * (radius * 2f)
                : new Vector3(radius * 2f * scale.x, radius * 2f * scale.y,
                    radius * 2f * scale.z);
            go.GetComponent<Renderer>().sharedMaterial = mat;
            return go;
        }

        private GameObject Cylinder(Transform parent, Vector3 pos, float radius,
            float height, Material mat, Vector3 rot = default(Vector3),
            bool collider = false, string name = "Cylinder")
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            go.name = name;
            go.transform.SetParent(parent, false);
            go.transform.localPosition = pos;
            go.transform.localRotation = Quaternion.Euler(rot);
            go.transform.localScale = new Vector3(radius * 2f, height * 0.5f, radius * 2f);
            go.GetComponent<Renderer>().sharedMaterial = mat;
            if (!collider) Destroy(go.GetComponent<Collider>());
            return go;
        }

        private Mesh ConeMesh(bool pointDown)
        {
            if (pointDown && _coneDownMesh != null) return _coneDownMesh;
            if (!pointDown && _coneUpMesh != null) return _coneUpMesh;
            const int seg = 10;
            var verts = new List<Vector3>();
            var uvs = new List<Vector2>();
            var tris = new List<int>();
            float tipY = pointDown ? -0.5f : 0.5f;
            float baseY = -tipY;
            for (int i = 0; i < seg; i++)
            {
                float a0 = i / (float)seg * Mathf.PI * 2f;
                float a1 = (i + 1) / (float)seg * Mathf.PI * 2f;
                var p0 = new Vector3(Mathf.Cos(a0) * 0.5f, baseY, Mathf.Sin(a0) * 0.5f);
                var p1 = new Vector3(Mathf.Cos(a1) * 0.5f, baseY, Mathf.Sin(a1) * 0.5f);
                var tip = new Vector3(0f, tipY, 0f);
                float u0 = i / (float)seg, u1 = (i + 1) / (float)seg;
                int b = verts.Count;
                verts.Add(p0); verts.Add(p1); verts.Add(tip);
                uvs.Add(new Vector2(u0, 0f));
                uvs.Add(new Vector2(u1, 0f));
                uvs.Add(new Vector2((u0 + u1) * 0.5f, 1f));
                if (pointDown) { tris.Add(b); tris.Add(b + 2); tris.Add(b + 1); }
                else { tris.Add(b); tris.Add(b + 1); tris.Add(b + 2); }
                // Base cap fan (planar UVs from the rim circle).
                b = verts.Count;
                verts.Add(Vector3.up * baseY); verts.Add(p1); verts.Add(p0);
                uvs.Add(new Vector2(0.5f, 0.5f));
                uvs.Add(new Vector2(p1.x + 0.5f, p1.z + 0.5f));
                uvs.Add(new Vector2(p0.x + 0.5f, p0.z + 0.5f));
                if (pointDown) { tris.Add(b); tris.Add(b + 2); tris.Add(b + 1); }
                else { tris.Add(b); tris.Add(b + 1); tris.Add(b + 2); }
            }
            var mesh = new Mesh { name = pointDown ? "ConeDown" : "ConeUp" };
            mesh.SetVertices(verts);
            mesh.SetUVs(0, uvs);
            mesh.SetTriangles(tris, 0);
            mesh.RecalculateNormals();
            mesh.RecalculateTangents(); // v0.1.4: normal maps need them
            mesh.RecalculateBounds();
            if (pointDown) _coneDownMesh = mesh; else _coneUpMesh = mesh;
            return mesh;
        }

        private GameObject Cone(Transform parent, Vector3 pos, float radius,
            float height, Material mat, bool pointDown,
            Vector3 rot = default(Vector3), string name = "Cone")
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.localPosition = pos;
            go.transform.localRotation = Quaternion.Euler(rot);
            go.transform.localScale = new Vector3(radius * 2f, height, radius * 2f);
            go.AddComponent<MeshFilter>().sharedMesh = ConeMesh(pointDown);
            go.AddComponent<MeshRenderer>().sharedMaterial = mat;
            return go;
        }

        private Mesh RockMesh()
        {
            if (_rockMesh != null) return _rockMesh;
            // Displaced icosphere-ish rock: take a sphere primitive's
            // mesh, push vertices with noise, flat-shade it.
            var tmp = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            Mesh src = tmp.GetComponent<MeshFilter>().sharedMesh;
            Destroy(tmp);
            Vector3[] srcVerts = src.vertices;
            Vector2[] srcUvs = src.uv;
            int[] srcTris = src.triangles;
            var verts = new List<Vector3>();
            var uvs = new List<Vector2>();
            var tris = new List<int>();
            var displaced = new Vector3[srcVerts.Length];
            for (int i = 0; i < srcVerts.Length; i++)
            {
                Vector3 v = srcVerts[i];
                float n = Mathf.PerlinNoise(v.x * 2.3f + 9f, v.y * 2.3f + v.z * 1.7f);
                displaced[i] = v * (0.78f + n * 0.5f);
            }
            for (int i = 0; i < srcTris.Length; i += 3)
            {
                int b = verts.Count;
                verts.Add(displaced[srcTris[i]]);
                verts.Add(displaced[srcTris[i + 1]]);
                verts.Add(displaced[srcTris[i + 2]]);
                // Keep the sphere's UVs so normal maps have a
                // tangent frame (v0.1.4).
                uvs.Add(srcUvs[srcTris[i]]);
                uvs.Add(srcUvs[srcTris[i + 1]]);
                uvs.Add(srcUvs[srcTris[i + 2]]);
                tris.Add(b); tris.Add(b + 1); tris.Add(b + 2);
            }
            _rockMesh = new Mesh { name = "Rock" };
            _rockMesh.SetVertices(verts);
            _rockMesh.SetUVs(0, uvs);
            _rockMesh.SetTriangles(tris, 0);
            _rockMesh.RecalculateNormals(); // flat: vertices are unshared
            _rockMesh.RecalculateTangents();
            _rockMesh.RecalculateBounds();
            return _rockMesh;
        }

        private GameObject Rock(Transform parent, Vector3 pos, float radius,
            Material mat, float squash = 1f, bool castShadow = false)
        {
            var go = new GameObject("Rock");
            go.transform.SetParent(parent, false);
            go.transform.localPosition = pos;
            go.transform.localRotation = Quaternion.Euler(
                Random.Range(-50f, 50f), Random.Range(0f, 360f),
                Random.Range(-50f, 50f));
            go.transform.localScale = new Vector3(
                radius * 2f * Random.Range(0.85f, 1.25f),
                radius * 2f * squash,
                radius * 2f * Random.Range(0.85f, 1.25f));
            go.AddComponent<MeshFilter>().sharedMesh = RockMesh();
            var renderer = go.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = mat;
            renderer.shadowCastingMode = castShadow
                ? ShadowCastingMode.On : ShadowCastingMode.Off;
            return go;
        }

        private Mesh TorusMesh(float ringRadius, float tubeRadius)
        {
            const int ringSeg = 36, tubeSeg = 12;
            var verts = new List<Vector3>();
            var uvs = new List<Vector2>();
            var tris = new List<int>();
            for (int i = 0; i <= ringSeg; i++)
            {
                float a = i / (float)ringSeg * Mathf.PI * 2f;
                for (int j = 0; j <= tubeSeg; j++)
                {
                    float b = j / (float)tubeSeg * Mathf.PI * 2f;
                    float r = ringRadius + Mathf.Cos(b) * tubeRadius;
                    verts.Add(new Vector3(Mathf.Cos(a) * r,
                        Mathf.Sin(b) * tubeRadius, Mathf.Sin(a) * r));
                    uvs.Add(new Vector2(i / (float)ringSeg,
                        j / (float)tubeSeg));
                }
            }
            for (int i = 0; i < ringSeg; i++)
            for (int j = 0; j < tubeSeg; j++)
            {
                int a = i * (tubeSeg + 1) + j;
                int b = a + tubeSeg + 1;
                tris.Add(a); tris.Add(b); tris.Add(a + 1);
                tris.Add(b); tris.Add(b + 1); tris.Add(a + 1);
            }
            var mesh = new Mesh { name = "Torus" };
            mesh.SetVertices(verts);
            mesh.SetUVs(0, uvs);
            mesh.SetTriangles(tris, 0);
            mesh.RecalculateNormals();
            mesh.RecalculateTangents();
            mesh.RecalculateBounds();
            return mesh;
        }

        private GameObject Torus(Transform parent, Vector3 pos, float ringRadius,
            float tubeRadius, Material mat, Vector3 rot = default(Vector3),
            string name = "Torus")
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.localPosition = pos;
            go.transform.localRotation = Quaternion.Euler(rot);
            go.AddComponent<MeshFilter>().sharedMesh =
                TorusMesh(ringRadius, tubeRadius);
            go.AddComponent<MeshRenderer>().sharedMaterial = mat;
            return go;
        }

        private Light PointLight(Transform parent, Vector3 pos, Color color,
            float intensity, float range)
        {
            var go = new GameObject("PointLight");
            go.transform.SetParent(parent, false);
            go.transform.localPosition = pos;
            var light = go.AddComponent<Light>();
            light.type = LightType.Point;
            light.color = color;
            light.intensity = intensity;
            light.range = range;
            light.shadows = LightShadows.None;
            return light;
        }

        /// <summary>Registers a fixture light for procedural
        /// flicker + distance culling (v0.1.13).</summary>
        private Light RegisterProcLight(Light light, float flicker,
            float cullDist = 30f)
        {
            _procLights.Add(new ProcLight
            {
                Light = light,
                Base = light.intensity,
                Flicker = flicker,
                Phase = Random.Range(0f, 6.28f),
                CullDist = cullDist
            });
            return light;
        }

        private static void SetDustCount(ParticleSystem ps, int count)
        {
            if (ps == null) return;
            ParticleSystem.MainModule main = ps.main;
            main.maxParticles = count;
            ParticleSystem.EmissionModule emission = ps.emission;
            emission.rateOverTime = count / 12f;
        }

        /// <summary>
        /// Places a Kenney model. Space Kit models bake a (2,0,1.5)
        /// root offset (mirrored to (-2,0,1.5) by the OBJ conversion);
        /// spaceKit=true cancels it, same as the Godot version.
        /// </summary>
        private GameObject PlaceModel(Transform parent, Vector3 pos,
            string modelName, float scale, float rotY = 0f,
            bool spaceKit = false, bool castShadow = true)
        {
            var wrap = new GameObject(modelName);
            wrap.transform.SetParent(parent, false);
            wrap.transform.localPosition = pos;
            wrap.transform.localRotation = Quaternion.Euler(0f, rotY, 0f);
            wrap.transform.localScale = Vector3.one * scale;
            GameObject model = ObjModelLoader.Load(modelName);
            model.transform.SetParent(wrap.transform, false);
            model.transform.localPosition = spaceKit
                ? new Vector3(2f, 0f, -1.5f) : Vector3.zero;
            foreach (Renderer r in model.GetComponentsInChildren<Renderer>())
                r.shadowCastingMode = castShadow
                    ? ShadowCastingMode.On : ShadowCastingMode.Off;
            return wrap;
        }

        private ParticleSystem MakeParticles(Transform parent, Vector3 pos,
            Color color, float size, float lifetime, float speed,
            int maxParticles, float coneAngle = 25f, float gravity = 0f,
            bool loop = true, Vector3 rot = default(Vector3))
        {
            var go = new GameObject("Particles");
            go.transform.SetParent(parent, false);
            go.transform.localPosition = pos;
            go.transform.localRotation = Quaternion.Euler(rot);
            var ps = go.AddComponent<ParticleSystem>();
            ParticleSystem.MainModule main = ps.main;
            main.loop = loop;
            main.startLifetime = lifetime;
            main.startSpeed = speed;
            main.startSize = size;
            main.startColor = color;
            main.maxParticles = maxParticles;
            main.gravityModifier = gravity;
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            ParticleSystem.EmissionModule emission = ps.emission;
            emission.rateOverTime = maxParticles / Mathf.Max(0.1f, lifetime);
            ParticleSystem.ShapeModule shape = ps.shape;
            shape.shapeType = ParticleSystemShapeType.Cone;
            shape.angle = coneAngle;
            shape.radius = 0.12f;
            var renderer = ps.GetComponent<ParticleSystemRenderer>();
            renderer.material = new Material(Shader.Find("Particles/Standard Unlit"))
            {
                color = color
            };
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            return ps;
        }

        // ---------------------------------------------------------- environment

        private void BuildEnvironment()
        {
            _world = new GameObject("World").transform;

            // Sun: direction matches the Godot cave (patch lands
            // ahead-right of spawn, ~(4.5, 0, -1)).
            var sunGo = new GameObject("Sun");
            sunGo.transform.SetParent(_world, false);
            sunGo.transform.rotation = Quaternion.LookRotation(
                new Vector3(0.355f, -0.743f, -0.567f).normalized);
            var sun = sunGo.AddComponent<Light>();
            _sun = sun;
            sun.type = LightType.Directional;
            sun.color = new Color(1f, 0.95f, 0.86f);
            sun.intensity = 1.55f;
            // Soft directional shadows (v0.1.5): PCF soft edges on
            // the roof-crack shaft, pillars, player and trees.
            // Map size / cascades / distance are per F2 tier in
            // ApplyQuality(). Bias values are tuned for the
            // normal-mapped rock: enough normal bias to stop acne
            // at grazing angles, not so much that feet/pillars
            // peter-pan off the floor.
            sun.shadows = LightShadows.Soft;
            sun.shadowStrength = 0.95f;
            sun.shadowBias = 0.05f;
            sun.shadowNormalBias = 0.55f;
            sun.shadowNearPlane = 0.2f;

            // Sky + ambient fill. The ambient is what keeps the cave
            // readable (the Godot v0.1.8 lesson: sun shadows alone
            // make a pitch-black cave).
            // v0.1.9: custom atmospheric-scattering sky (Rayleigh/
            // Mie, real sun disc, volumetric clouds, stars),
            // driven by the day/night clock in DayNight.cs.
            // Falls back to Unity's procedural sky if the shader
            // fails to load; the cycle still rotates the light.
            Shader skyShader = Resources.Load<Shader>(
                "Shaders/SkyAtmosphere");
            if (skyShader != null && skyShader.isSupported)
            {
                _skyMat = new Material(skyShader);
                _skyMat.SetFloat("_CloudCoverage", 0.5f);
                _skyMat.SetFloat("_CloudSteps", 16f);
                _skyMat.SetFloat("_CloudOctaves", 3f);
                RenderSettings.skybox = _skyMat;
            }
            else
            {
                _skyMat = null;
                var skyMat = new Material(
                    Shader.Find("Skybox/Procedural"));
                skyMat.SetColor("_SkyTint",
                    new Color(0.35f, 0.55f, 0.85f));
                skyMat.SetColor("_GroundColor",
                    new Color(0.32f, 0.30f, 0.26f));
                skyMat.SetFloat("_AtmosphereThickness", 0.9f);
                skyMat.SetFloat("_Exposure", 1.05f);
                RenderSettings.skybox = skyMat;
            }
            RenderSettings.ambientMode = AmbientMode.Trilight;
            // v0.1.11 lighting balance: ambient colours up
            // ~45% and intensity 1.12 -> 1.25 (DayNight.cs
            // drives these per-frame; keep the day values in
            // sync). Tucker's v0.1.10 video showed the cave
            // near-black away from the shaft — this fill is
            // what makes rock/floor read as dim stone.
            RenderSettings.ambientSkyColor = new Color(0.62f, 0.64f, 0.68f);
            RenderSettings.ambientEquatorColor = new Color(0.58f, 0.52f, 0.44f);
            RenderSettings.ambientGroundColor = new Color(0.38f, 0.34f, 0.28f);
            RenderSettings.ambientIntensity = 1.25f;
            RenderSettings.fog = true;
            RenderSettings.fogMode = FogMode.ExponentialSquared;
            RenderSettings.fogColor = new Color(0.62f, 0.70f, 0.80f);
            RenderSettings.fogDensity = 0.0038f;
            DynamicGI.UpdateEnvironment();
        }

        private void BuildPlayer()
        {
            _player = new GameObject("Player");
            _player.transform.position = new Vector3(0f, 0.1f, 15f);
            _controller = _player.AddComponent<CharacterController>();
            _controller.height = 1.8f;
            _controller.radius = 0.35f;
            _controller.center = new Vector3(0f, 0.9f, 0f);
            _controller.stepOffset = 0.35f;
            _controller.slopeLimit = 50f;
            _controller.skinWidth = 0.05f;

            var headGo = new GameObject("Head");
            headGo.transform.SetParent(_player.transform, false);
            headGo.transform.localPosition = new Vector3(0f, 1.62f, 0f);
            _head = headGo.transform;

            var camGo = new GameObject("Main Camera");
            camGo.tag = "MainCamera";
            camGo.transform.SetParent(_head, false);
            _camera = camGo.AddComponent<Camera>();
            _camera.nearClipPlane = 0.08f;
            _camera.farClipPlane = 420f;
            _camera.fieldOfView = 72f;
            _camera.allowHDR = true; // v0.1.7 bloom prefilter
            _postFx = camGo.AddComponent<PostFX>();
            camGo.AddComponent<AudioListener>();

            var flashGo = new GameObject("Flashlight");
            flashGo.transform.SetParent(_head, false);
            flashGo.transform.localPosition = new Vector3(0.12f, -0.08f, 0.1f);
            _flashlight = flashGo.AddComponent<Light>();
            _flashlight.type = LightType.Spot;
            _flashlight.color = new Color(1f, 0.93f, 0.80f);
            _flashlight.intensity = 1.7f;
            _flashlight.range = 36f;
            _flashlight.spotAngle = 52f;
            _flashlight.shadows = LightShadows.None;
            _flashlight.enabled = false;

            // Flame + smoke emitters ride the camera (Mark I).
            _flameFx = MakeParticles(_head, new Vector3(0.25f, -0.25f, 0.7f),
                new Color(1f, 0.55f, 0.15f, 0.85f), 0.32f, 0.45f, 7f, 160, 16f);
            SetEmission(_flameFx, false);
            _smokeFx = MakeParticles(_head, new Vector3(0f, 0.1f, 2.2f),
                new Color(0.25f, 0.25f, 0.25f, 0.5f), 0.55f, 1.4f, 1.2f, 60, 30f,
                gravity: -0.25f);
            SetEmission(_smokeFx, false);
            _flameLight = PointLight(_head, new Vector3(0f, 0f, 1.2f),
                new Color(1f, 0.6f, 0.25f), 2.6f, 9f);
            _flameLight.enabled = false;

            _beamLight = PointLight(_world, Vector3.zero,
                new Color(0.55f, 0.85f, 1f), 3f, 14f);
            _beamLight.enabled = false;
            _beamMesh = Cylinder(_world, Vector3.zero, 0.2f, 42f,
                TransparentMat(new Color(0.70f, 0.93f, 1f, 0.4f)),
                name: "Unibeam");
            _beamMesh.GetComponent<Renderer>().shadowCastingMode =
                ShadowCastingMode.Off;
            _beamMesh.SetActive(false);

            // v0.1.6: player model removed at Tucker's request —
            // no body/gauntlets are built. Weapons/flight effects
            // are camera-relative, so nothing else changes. (This
            // also means no player shadow in the sun patch.)
            ApplyLook();
        }

        // ------------------------------------------------- light shaft

        /// <summary>Crepuscular rays: nested additive frustums
        /// from the roof crack down the sun direction to the floor
        /// patch, plus slim offset streak shafts. Since v0.1.11
        /// these are only a faint dust-volume hint (~25% of their
        /// old intensity) so the beam still reads when the sun is
        /// off-screen; the actual rays are real screen-space
        /// volumetric scattering in PostFX, emanating from the
        /// sun disc and occluded by the rock. Falls back to an
        /// additive Standard material if the shader is missing.
        /// Geometry is authored in world space: crack centre
        /// (-1.25, 14.6, 8.5), sun dir (0.355, -0.743, -0.567),
        /// floor patch ~(5.7, 0, -2.6).</summary>
        private void BuildLightShaft(Transform w)
        {
            // Skylight centre (-1.25, ~14.6, 8.5); sun slope
            // lands the pool near (5.7, 0, -2.6), centre-cave.
            var top = new Vector3(-1.25f, 14.55f, 8.5f);
            var bottom = new Vector3(5.68f, 0.05f, -2.57f);
            var warm = new Color(1f, 0.93f, 0.78f);

            // Outer glow, mid, bright core (scaled to the
            // larger crack and longer throw).
            ShaftPiece(w, top, bottom, 2.65f, 2.40f, 3.90f, 3.45f,
                warm, 0.025f, 14f, 0.22f);
            ShaftPiece(w, top, bottom, 1.95f, 1.75f, 2.90f, 2.55f,
                warm, 0.035f, 18f, 0.28f);
            ShaftPiece(w, top, bottom, 1.25f, 1.10f, 1.95f, 1.70f,
                warm, 0.050f, 22f, 0.34f);

            Vector3 slope = (bottom - top) / (top.y - bottom.y);
            foreach (Vector3 off in new[]
            {
                new Vector3(-1.55f, 0f, 1.05f),
                new Vector3(1.40f, 0f, 0.80f),
                new Vector3(-0.50f, 0f, -1.40f),
                new Vector3(1.65f, 0f, -0.95f)
            })
            {
                Vector3 t = top + off;
                Vector3 b = t + slope * (top.y - bottom.y);
                b.y = bottom.y;
                ShaftPiece(w, t, b, 0.60f, 0.52f, 0.90f, 0.78f,
                    warm, 0.035f, 6f, 0.42f);
            }
        }

        private void ShaftPiece(Transform w, Vector3 top, Vector3 bottom,
            float topRx, float topRz, float botRx, float botRz,
            Color color, float intensity, float streaks,
            float streakStrength)
        {
            const int seg = 28;
            var verts = new List<Vector3>();
            var normals = new List<Vector3>();
            var uvs = new List<Vector2>();
            var tris = new List<int>();
            // Two rings (floor end v=0, crack end v=1), duplicated
            // seam vertex so uv.x wraps cleanly for the streaks.
            for (int ring = 0; ring < 2; ring++)
            {
                Vector3 c = ring == 0 ? bottom : top;
                float rx = ring == 0 ? botRx : topRx;
                float rz = ring == 0 ? botRz : topRz;
                for (int i = 0; i <= seg; i++)
                {
                    float a = i / (float)seg * Mathf.PI * 2f;
                    float cos = Mathf.Cos(a), sin = Mathf.Sin(a);
                    // Relative to the crack (top) so DayNight
                    // can rotate the whole shaft onto the real
                    // sun direction (v0.1.13).
                    verts.Add(new Vector3(
                        c.x + cos * rx, c.y, c.z + sin * rz) - top);
                    normals.Add(new Vector3(cos, 0f, sin));
                    uvs.Add(new Vector2(i / (float)seg, ring));
                }
            }
            for (int i = 0; i < seg; i++)
            {
                int b0 = i, b1 = i + 1;
                int t0 = i + seg + 1, t1 = i + seg + 2;
                tris.Add(b0); tris.Add(t0); tris.Add(b1);
                tris.Add(b1); tris.Add(t0); tris.Add(t1);
            }
            var mesh = new Mesh { name = "LightShaft" };
            mesh.SetVertices(verts);
            mesh.SetNormals(normals);
            mesh.SetUVs(0, uvs);
            mesh.SetTriangles(tris, 0);
            mesh.RecalculateBounds();

            var go = new GameObject("LightShaft");
            go.transform.SetParent(w, false);
            go.transform.position = top;
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = go.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = ShaftMaterial(
                color, intensity, streaks, streakStrength);
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            _shaftPieces.Add(go);
        }

        private Material ShaftMaterial(Color color, float intensity,
            float streaks, float streakStrength)
        {
            Shader shader = Resources.Load<Shader>("Shaders/LightShaft");
            if (shader == null) shader = Shader.Find("IronMan/LightShaft");
            Material mat;
            if (shader != null)
            {
                mat = new Material(shader);
                mat.SetColor("_Color", color);
                mat.SetFloat("_Intensity", intensity);
                mat.SetFloat("_Streaks", streaks);
                mat.SetFloat("_StreakStrength", streakStrength);
                mat.SetFloat("_Speed", 0.25f);
            }
            else
            {
                // Fallback: additive Standard, no edge fade. Still
                // reads as a beam at low alpha; never a hard crash.
                mat = new Material(Shader.Find("Standard"))
                {
                    color = new Color(color.r, color.g, color.b,
                        intensity * 0.5f)
                };
                mat.SetFloat("_Mode", 3f);
                mat.SetInt("_SrcBlend", (int)BlendMode.One);
                mat.SetInt("_DstBlend", (int)BlendMode.One);
                mat.SetInt("_ZWrite", 0);
                mat.DisableKeyword("_ALPHATEST_ON");
                mat.EnableKeyword("_ALPHABLEND_ON");
                mat.DisableKeyword("_ALPHAPREMULTIPLY_ON");
                mat.EnableKeyword("_EMISSION");
                mat.SetColor("_EmissionColor", color * intensity);
            }
            // After opaque + most transparents, before HUD (canvas
            // overlay draws last regardless). No collider is ever
            // added, so raycasts/interaction are unaffected.
            mat.renderQueue = 3050;
            // Registered for the day/night cycle (v0.1.9): shaft
            // intensity/colour follow sun elevation.
            _shaftMats.Add(mat);
            _shaftBaseIntensity.Add(intensity);
            return mat;
        }

        // ---------------------------------------------------------- cave

        private void BuildCave()
        {
            // Deterministic decor: same cave every launch.
            Random.InitState(1515);
            Material rock = Mat(new Color(0.50f, 0.48f, 0.44f), 1f, 0f, 0f, "rock");
            Material rockDark = Mat(new Color(0.37f, 0.36f, 0.33f), 1f, 0f, 0f, "rock");
            Material wetRock = Mat(new Color(0.30f, 0.31f, 0.30f), 0.38f, 0f, 0f, "rock");
            Material floor = Mat(new Color(0.53f, 0.50f, 0.45f), 1f, 0f, 0f, "floor");
            Material crate = Mat(new Color(0.55f, 0.44f, 0.30f), 0.85f, 0f, 0f, "wood");
            Material metal = Mat(new Color(0.48f, 0.50f, 0.54f), 0.55f, 0.75f, 0f, "metal");
            Transform w = _world;

            // Invisible colliders matching the new shell bounds:
            // chamber x +-22, z +-19, tunnel mouth 6 wide x 6
            // tall in the north wall. Visible rock is the
            // procedural shell (BuildProceduralCave).
            Box(w, new Vector3(0f, -0.5f, 0f), new Vector3(45f, 1f, 39f), floor, true).GetComponent<Renderer>().enabled = false;
            Box(w, new Vector3(0f, 8f, 19.5f), new Vector3(45f, 17f, 1f), rock, true).GetComponent<Renderer>().enabled = false;
            Box(w, new Vector3(-22.5f, 8f, 0f), new Vector3(1f, 17f, 39f), rock, true).GetComponent<Renderer>().enabled = false;
            Box(w, new Vector3(22.5f, 8f, 0f), new Vector3(1f, 17f, 39f), rock, true).GetComponent<Renderer>().enabled = false;
            Box(w, new Vector3(-12.75f, 8f, -19.5f), new Vector3(19.5f, 17f, 1f), rock, true).GetComponent<Renderer>().enabled = false;
            Box(w, new Vector3(12.75f, 8f, -19.5f), new Vector3(19.5f, 17f, 1f), rock, true).GetComponent<Renderer>().enabled = false;
            Box(w, new Vector3(0f, 11.25f, -19.5f), new Vector3(6.2f, 10.5f, 1f), rock, true).GetComponent<Renderer>().enabled = false;
            // Stepped ceiling colliders approximating the vault
            // (outer 11.0, mid 12.8, centre 14.7) with the
            // skylight hole (x -4..1.5, z 6..11) left open in
            // the centre slab; sky plug above it stops flight
            // escape but casts no shadow and renders nothing.
            foreach (float sx in new[] { -19f, 19f })
                Box(w, new Vector3(sx, 11f, 0f), new Vector3(6.4f, 1f, 39f), rockDark, true).GetComponent<Renderer>().enabled = false;
            foreach (float sz in new[] { -16f, 16f })
                Box(w, new Vector3(0f, 11f, sz), new Vector3(32f, 1f, 6.4f), rockDark, true).GetComponent<Renderer>().enabled = false;
            foreach (float sx in new[] { -13f, 13f })
                Box(w, new Vector3(sx, 12.8f, 0f), new Vector3(6.4f, 1f, 26.4f), rockDark, true).GetComponent<Renderer>().enabled = false;
            foreach (float sz in new[] { -11.5f, 11.5f })
                Box(w, new Vector3(0f, 12.8f, sz), new Vector3(20f, 1f, 3.4f), rockDark, true).GetComponent<Renderer>().enabled = false;
            Box(w, new Vector3(-7f, 14.7f, 0f), new Vector3(6.2f, 1f, 20f), rockDark, true).GetComponent<Renderer>().enabled = false;
            Box(w, new Vector3(5.75f, 14.7f, 0f), new Vector3(8.7f, 1f, 20f), rockDark, true).GetComponent<Renderer>().enabled = false;
            Box(w, new Vector3(-1.25f, 14.7f, -2f), new Vector3(5.7f, 1f, 16f), rockDark, true).GetComponent<Renderer>().enabled = false;
            Box(w, new Vector3(-1.25f, 14.7f, 10.5f), new Vector3(5.7f, 1f, 1.2f), rockDark, true).GetComponent<Renderer>().enabled = false;
            GameObject plug = Box(w, new Vector3(-1.25f, 15.7f, 8.5f),
                new Vector3(7f, 0.5f, 6.5f),
                Mat(new Color(0.78f, 0.87f, 1f), 1f, 0f, 1.7f), true);
            plug.GetComponent<Renderer>().enabled = false;
            plug.GetComponent<Renderer>().shadowCastingMode = ShadowCastingMode.Off;
            // Rim rocks dapple the sun pool edge.
            for (int i = 0; i < 26; i++)
            {
                float ang = i / 26f * Mathf.PI * 2f;
                Rock(w, new Vector3(
                    -1.25f + Mathf.Cos(ang) * Random.Range(2.6f, 3.2f),
                    Random.Range(13.9f, 14.7f),
                    8.5f + Mathf.Sin(ang) * Random.Range(2.3f, 2.9f)),
                    Random.Range(0.45f, 0.85f), i % 2 == 0 ? rockDark : rock,
                    0.62f, castShadow: true);
            }
            for (int i = 0; i < 8; i++)
            {
                float ang = i / 8f * Mathf.PI * 2f + 0.35f;
                Rock(w, new Vector3(
                    -1.25f + Mathf.Cos(ang) * Random.Range(4f, 4.8f), 15.1f,
                    8.5f + Mathf.Sin(ang) * Random.Range(3.6f, 4.4f)),
                    Random.Range(0.9f, 1.5f), rockDark, 0.65f, castShadow: true);
            }
            // Soft spot pool along the sun direction.
            var spotGo = new GameObject("SunSpot");
            spotGo.transform.SetParent(w, false);
            spotGo.transform.position = new Vector3(-1.25f, 14.2f, 8.5f);
            spotGo.transform.rotation = Quaternion.LookRotation(
                new Vector3(0.355f, -0.743f, -0.567f).normalized);
            var spot = spotGo.AddComponent<Light>();
            spot.type = LightType.Spot;
            spot.color = new Color(1f, 0.93f, 0.78f);
            spot.intensity = 1.35f;
            spot.range = 26f;
            spot.spotAngle = 46f;
            spot.shadows = LightShadows.None;
            _sunSpot = spot;
            BuildLightShaft(w);
            _shaftDust = MakeParticles(w, new Vector3(2.2f, 7f, 3f),
                new Color(1f, 0.94f, 0.80f, 0.72f), 0.07f, 9f, 0.06f, 140, 40f);
            // Bounce fills high in the vault.
            foreach (Vector3 p in new[]
            {
                new Vector3(-12f, 9.5f, -6f), new Vector3(12f, 9.5f, -6f),
                new Vector3(-10f, 9.5f, 10f), new Vector3(10f, 9.5f, 10f)
            })
                RegisterProcLight(PointLight(w, p,
                    new Color(1f, 0.88f, 0.74f), 0.85f, 24f),
                    0.03f, 44f);

            // The new procedural shell: vaulted ceiling, organic
            // displaced walls, wet lower band, undulating floor.
            BuildProceduralCave(w, rock, rockDark, floor, wetRock);

            // Stalactites hanging from the vault (lengths reach
            // into the room but stay above head height on paths).
            for (int i = 0; i < 64; i++)
            {
                float x = Random.Range(-20.5f, 20.5f);
                float z = Random.Range(-17.5f, 17.5f);
                if (x > -5f && x < 2.5f && z > 5f && z < 12f) continue;
                float h = Random.Range(1.2f, 4.2f);
                float topY = CaveCeilingY(x, z) - 0.15f;
                DisplacedCone(w, new Vector3(x, topY - h * 0.5f, z),
                    Random.Range(0.35f, 0.8f), h, rockDark, true, i * 1.37f);
            }
            // Stalagmites, kept off the spawn->bench->tunnel
            // routes and out of the workshop.
            for (int i = 0; i < 34; i++)
            {
                float x = Random.Range(-20.5f, 20.5f);
                float z = Random.Range(-17.5f, 17.5f);
                if (Mathf.Abs(x) < 4.5f && z < 16f) continue;
                if (x < -4f && x > -16f && z < -8f) continue;
                if (Mathf.Abs(x) < 3f && z > 11f) continue;
                float h = Random.Range(0.7f, 2.6f);
                GameObject mite = DisplacedCone(w,
                    new Vector3(x, h * 0.5f - 0.05f, z),
                    Random.Range(0.4f, 0.85f), h, rock, false, i * 2.11f);
                if (h > 1.5f)
                {
                    var col = mite.AddComponent<CapsuleCollider>();
                    col.radius = 0.42f;
                    col.height = h;
                }
            }
            // Rock columns floor-to-vault (collide), framing the
            // central chamber without blocking routes.
            foreach (Vector3 p in new[]
            {
                new Vector3(-8f, 0f, 4f), new Vector3(9f, 0f, -2f),
                new Vector3(-14f, 0f, -5f), new Vector3(14.5f, 0f, 7f)
            })
            {
                float ceilY = CaveCeilingY(p.x, p.z);
                for (int segI = 0; segI < 5; segI++)
                {
                    float y = (segI + 0.5f) / 5f * ceilY;
                    Rock(w, new Vector3(p.x, y, p.z),
                        1.55f - Mathf.Abs(segI - 2) * 0.16f, rock,
                        ceilY / 5f / 2.6f, castShadow: true);
                }
                var colGo = new GameObject("ColumnCollider");
                colGo.transform.SetParent(w, false);
                colGo.transform.position = p + Vector3.up * (ceilY * 0.5f);
                var col = colGo.AddComponent<CapsuleCollider>();
                col.radius = 1.35f;
                col.height = ceilY;
            }
            // Natural arch over the tunnel mouth.
            for (int i = 0; i < 9; i++)
            {
                float t = i / 8f;
                float ang = Mathf.Lerp(Mathf.PI, 0f, t);
                Rock(w, new Vector3(Mathf.Cos(ang) * 3.6f,
                    5.6f + Mathf.Sin(ang) * 1.9f, -18.55f),
                    Random.Range(0.7f, 1.05f), i % 2 == 0 ? rock : rockDark,
                    0.85f, castShadow: true);
            }
            // Traversable ledges: west storage ledge, east
            // lookout ledge, south wake platform. Rock bodies
            // with dusty tops, ramps with matching colliders.
            Box(w, new Vector3(-18.5f, 0.55f, 10f), new Vector3(6f, 1.1f, 7f), rock, true);
            Box(w, new Vector3(-18.5f, 1.13f, 10f), new Vector3(6.1f, 0.08f, 7.1f), floor, true);
            Box(w, new Vector3(-14.9f, 0.42f, 10f), new Vector3(3.4f, 0.24f, 3f),
                floor, true, new Vector3(0f, 0f, -17f));
            Box(w, new Vector3(18.5f, 0.7f, -14f), new Vector3(6f, 1.4f, 6f), rock, true);
            Box(w, new Vector3(18.5f, 1.43f, -14f), new Vector3(6.1f, 0.08f, 6.1f), floor, true);
            Box(w, new Vector3(14.9f, 0.55f, -14f), new Vector3(3.4f, 0.24f, 3f),
                floor, true, new Vector3(0f, 0f, 21f));
            Box(w, new Vector3(7f, 0.25f, 16f), new Vector3(11f, 0.5f, 5f), rock, true);
            Box(w, new Vector3(7f, 0.53f, 16f), new Vector3(11.1f, 0.08f, 5.1f), floor, true);
            Box(w, new Vector3(7f, 0.18f, 12.9f), new Vector3(4f, 0.22f, 2.6f),
                floor, true, new Vector3(11f, 0f, 0f));
            for (int i = 0; i < 22; i++)
            {
                float side = i % 2 == 0 ? -1f : 1f;
                Rock(w, new Vector3(side * Random.Range(15.6f, 21f),
                    Random.Range(0.2f, 1.0f),
                    (i % 3 == 0 ? 10f : -14f) + Random.Range(-3.4f, 3.4f)),
                    Random.Range(0.4f, 0.9f), rockDark, 0.7f);
            }
            // Puddles: still, glossy water in the low spots.
            Material puddle = Mat(new Color(0.16f, 0.22f, 0.27f), 0.10f, 0.05f);
            foreach (Vector3 p in new[]
            {
                new Vector3(3.5f, 0.03f, -8f), new Vector3(-15f, 0.03f, 2f),
                new Vector3(12f, 0.03f, 12.5f), new Vector3(-5f, 0.03f, 12f),
                new Vector3(16f, 0.03f, 2f)
            })
            {
                GameObject pool = Cylinder(w, p, 1.5f, 0.05f, puddle);
                pool.transform.localScale = new Vector3(
                    Random.Range(2.6f, 3.8f), 0.025f, Random.Range(1.8f, 2.6f));
                pool.GetComponent<Renderer>().shadowCastingMode =
                    ShadowCastingMode.Off;
            }
            // Scree and rubble, denser near the walls.
            for (int i = 0; i < 70; i++)
            {
                float x = Random.Range(-21f, 21f);
                float z = Random.Range(-18f, 18f);
                if (Mathf.Abs(x) < 3.5f && z < 16f) continue;
                Rock(w, new Vector3(x, 0.10f, z),
                    Random.Range(0.14f, 0.5f),
                    i % 2 == 0 ? rock : rockDark, 0.58f);
            }

            // Hanging work lamps on long cables from the vault.
            foreach (Vector3 p in new[]
            {
                new Vector3(-11f, 6.2f, -13f), new Vector3(0f, 7.2f, -8f),
                new Vector3(12f, 6.6f, -12f), new Vector3(-12f, 6.6f, 6f),
                new Vector3(12f, 6.6f, 8f), new Vector3(0f, 7.2f, 13f)
            })
            {
                float cableTop = CaveCeilingY(p.x, p.z) - 0.2f;
                float cableLen = cableTop - (p.y + 0.3f);
                Cylinder(w, p + Vector3.up * (0.3f + cableLen * 0.5f),
                    0.025f, cableLen, Mat(new Color(0.1f, 0.1f, 0.1f), 0.8f));
                Cone(w, p + Vector3.up * 0.16f, 0.34f, 0.28f,
                    Mat(new Color(0.30f, 0.32f, 0.34f), 0.5f, 0.8f, 0f, "metal"),
                    pointDown: false);
                Sphere(w, p, 0.15f,
                    Mat(new Color(1f, 0.85f, 0.55f), 0.3f, 0f, 2.0f))
                    .GetComponent<Renderer>().shadowCastingMode =
                    ShadowCastingMode.Off;
                RegisterProcLight(PointLight(w,
                    p + Vector3.down * 0.35f,
                    new Color(1f, 0.82f, 0.55f), 1.85f, 17f),
                    0.05f, 40f);
            }

            // Workshop zone (north-west): bench, suit frame,
            // generator on the west wall.
            BuildForge();
            BuildWorkbench(CaveBenchPos - Vector3.up, 0f);
            BuildSuitFrame(new Vector3(-6.5f, 0f, -15.8f));
            PlaceModel(w, new Vector3(-20.4f, 0f, -2f),
                "machine_generator", 2.4f, 90f, spaceKit: true);
            _audio.MakeLoop("hum_loop", new Vector3(-20.4f, 1f, -2f), 0.35f, 14f);
            Sphere(w, new Vector3(-19.35f, 1.6f, -2f), 0.08f,
                Mat(new Color(0.45f, 0.95f, 0.75f), 0.3f, 0f, 2.4f))
                .GetComponent<Renderer>().shadowCastingMode =
                ShadowCastingMode.Off;
            RegisterProcLight(PointLight(w,
                new Vector3(-19.2f, 1.65f, -2f),
                new Color(0.55f, 0.95f, 0.80f), 0.7f, 8f),
                0.18f, 26f);
            // Crystal clusters in the corners and alcoves.
            PlaceModel(w, new Vector3(-20.6f, 0f, 17.4f), "rock_crystals", 2.8f, 40f, true);
            PlaceModel(w, new Vector3(20.7f, 0f, -17.5f), "rock_crystals", 2.4f, 137f, true);
            PlaceModel(w, new Vector3(-20.7f, 0f, -17.6f), "rock_crystals", 2.0f, 240f, true);
            PlaceModel(w, new Vector3(20.8f, 0f, 17.5f), "rock_crystals", 2.2f, 310f, true);
            PlaceModel(w, new Vector3(-18.5f, 1.15f, 7.2f), "rock_crystals", 1.5f, 95f, true);
            RegisterProcLight(PointLight(w,
                new Vector3(-20.1f, 1f, 17f),
                new Color(0.45f, 0.80f, 1f), 0.55f, 6f),
                0.10f, 24f);
            RegisterProcLight(PointLight(w,
                new Vector3(20.2f, 1f, -17.1f),
                new Color(0.45f, 0.80f, 1f), 0.5f, 6f),
                0.10f, 24f);
            // Wake alcove (south): cot on the platform, chest,
            // shelves along the south wall, storage crates.
            PlaceModel(w, new Vector3(-9f, 0f, 17.6f), "chest", 3.4f, 9f);
            PlaceModel(w, new Vector3(16.5f, 0f, -10.5f), "box", 3.2f, 17f);
            PlaceModel(w, new Vector3(16.45f, 0.8f, -10.45f), "box", 2.4f, 43f);
            PlaceModel(w, new Vector3(-18.5f, 1.15f, 12.5f), "box", 2.6f, 71f);
            Box(w, new Vector3(7f, 0.85f, 16.8f), new Vector3(2.4f, 0.18f, 1.2f),
                crate, true);
            PlaceModel(w, new Vector3(7f, 1.03f, 16.8f), "bedroll", 3.5f, 83f);
            foreach (float sx in new[] { -15f, 15.5f })
            {
                for (int shelf = 0; shelf < 3; shelf++)
                    Box(w, new Vector3(sx, 0.8f + shelf * 0.9f, 18.2f),
                        new Vector3(3.8f, 0.09f, 0.75f), crate, shelf == 0);
                for (int i = 0; i < 6; i++)
                    Box(w, new Vector3(sx + Random.Range(-1.6f, 1.6f),
                        1.1f + Random.Range(0, 3) * 0.9f, 18.2f),
                        Vector3.one * Random.Range(0.32f, 0.55f),
                        i % 2 == 0 ? crate : metal);
            }
            // Drums around the zones.
            foreach (Vector3 p in new[]
            {
                new Vector3(20.6f, 0f, 12f), new Vector3(-20.6f, 0f, -12f),
                new Vector3(20.7f, 0f, -4f), new Vector3(-20.7f, 0f, 5f),
                new Vector3(18.5f, 1.45f, -16.2f), new Vector3(-12f, 0f, 17.8f)
            })
                PlaceModel(w, p, "barrel", 4.4f, Random.Range(0f, 360f), true);

            // Warning lamp above the tunnel mouth (door itself
            // was removed in v0.1.12; passage stays open).
            Box(w, new Vector3(0f, 6.45f, -18.7f), new Vector3(0.55f, 0.3f, 0.24f),
                Mat(new Color(0.16f, 0.16f, 0.18f), 0.6f, 0.6f));
            Sphere(w, new Vector3(0f, 6.45f, -18.5f), 0.10f,
                Mat(new Color(1f, 0.25f, 0.15f), 0.3f, 0f, 2.2f))
                .GetComponent<Renderer>().shadowCastingMode =
                ShadowCastingMode.Off;
            _doorAlarmLight = PointLight(w, new Vector3(0f, 6.4f, -18.1f),
                new Color(1f, 0.3f, 0.18f), 0f, 10f);

            BuildWallLights(w);
            BuildCaveAtmosphere(w);
        }

        // --------------------------------------- procedural cave (v0.1.8)

        /// <summary>Deterministic 2-layer value noise, ~0..1.
        /// PerlinNoise is a pure function of its inputs, so the
        /// cave shell is identical every launch/update.</summary>
        private static float CaveNoise(float u, float v, float seed)
        {
            return Mathf.PerlinNoise(u * 0.32f + seed, v * 0.32f + seed * 1.7f)
                * 0.65f
                + Mathf.PerlinNoise(u * 0.95f + seed * 2.3f, v * 0.95f + seed)
                * 0.35f;
        }

        /// <summary>How far a cave wall bulges into the room at
        /// (u along wall, y height): 0..~0.5 m of rock. Tapered
        /// near the floor (props/anchors against walls stay clear)
        /// and near corners (adjacent walls meet cleanly). The
        /// sconce placement calls this too, so fixtures sit on the
        /// displaced surface instead of floating or buried.</summary>
        private static float CaveWallDisp(float u, float y, float seed,
            float halfLen)
        {
            float disp = 0.10f + CaveNoise(u, y, seed) * 0.85f;
            disp *= 0.42f + 0.58f * Mathf.SmoothStep(0f, 1f,
                Mathf.Clamp01(y / 1.8f));
            disp *= 0.25f + 0.75f * Mathf.SmoothStep(0f, 1f,
                Mathf.Clamp01((halfLen - Mathf.Abs(u)) / 2f));
            return disp;
        }

        /// <summary>Grid mesh from position/UV functions over
        /// (u01, v01). flip reverses winding. skipQuad(u01, v01)
        /// drops quads (doorway, roof crack). Smooth normals +
        /// tangents for the normal/PBR maps.</summary>
        private static Mesh GridMesh(int segU, int segV,
            System.Func<float, float, Vector3> pos,
            System.Func<float, float, Vector2> uv,
            System.Func<float, float, bool> skipQuad, bool flip)
        {
            var verts = new List<Vector3>();
            var uvs = new List<Vector2>();
            var tris = new List<int>();
            for (int j = 0; j <= segV; j++)
            for (int i = 0; i <= segU; i++)
            {
                float u = i / (float)segU, v = j / (float)segV;
                verts.Add(pos(u, v));
                uvs.Add(uv(u, v));
            }
            for (int j = 0; j < segV; j++)
            for (int i = 0; i < segU; i++)
            {
                if (skipQuad != null && skipQuad(
                    (i + 0.5f) / segU, (j + 0.5f) / segV)) continue;
                int a = j * (segU + 1) + i;
                int b = a + 1, c = a + segU + 1, d = c + 1;
                if (!flip)
                {
                    tris.Add(a); tris.Add(b); tris.Add(c);
                    tris.Add(b); tris.Add(d); tris.Add(c);
                }
                else
                {
                    tris.Add(a); tris.Add(c); tris.Add(b);
                    tris.Add(b); tris.Add(c); tris.Add(d);
                }
            }
            var mesh = new Mesh { name = "CaveShell" };
            mesh.SetVertices(verts);
            mesh.SetUVs(0, uvs);
            mesh.SetTriangles(tris, 0);
            mesh.RecalculateNormals();
            mesh.RecalculateTangents();
            mesh.RecalculateBounds();
            return mesh;
        }

        /// <summary>Feeds one generated shell grid into the
        /// single cave model accumulator (v0.1.15). The grid
        /// mesh is temporary data; nothing is placed in the
        /// scene until FinalizeCaveModel merges every grid
        /// into one mesh. Material identity picks the submesh
        /// (rock / dark rock / floor / wet rock).</summary>
        private GameObject ShellPiece(Transform w, Mesh mesh,
            Material mat, string name, bool castShadow)
        {
            int sub = _caveMats.IndexOf(mat);
            if (sub < 0)
            {
                sub = _caveMats.Count;
                _caveMats.Add(mat);
                _caveSubTris.Add(new List<int>());
            }
            int offset = _caveVerts.Count;
            _caveVerts.AddRange(mesh.vertices);
            _caveUvs.AddRange(mesh.uv);
            int[] tris = mesh.triangles;
            for (int t = 0; t < tris.Length; t++)
                _caveSubTris[sub].Add(tris[t] + offset);
            Destroy(mesh);
            return null;
        }

        /// <summary>Builds the cave as ONE model (v0.1.15,
        /// Tucker's correction: "build the whole model from
        /// scratch"): a single runtime-generated mesh holding
        /// the chamber walls, wet band, vaulted ceiling with
        /// skylight hole, floor, and the full tunnel, with
        /// proper UVs, smooth normals/tangents and material
        /// submeshes. One GameObject, one MeshRenderer, one
        /// MeshCollider (primary collision, so the displaced
        /// rock surface is what you bump into); the invisible
        /// bound boxes remain only as a flight safety net.
        /// Props/workshop items stay separate objects.</summary>
        private void FinalizeCaveModel(Transform w)
        {
            var mesh = new Mesh { name = "CaveModel" };
            mesh.indexFormat =
                UnityEngine.Rendering.IndexFormat.UInt32;
            mesh.SetVertices(_caveVerts);
            mesh.SetUVs(0, _caveUvs);
            mesh.subMeshCount = _caveSubTris.Count;
            for (int sub = 0; sub < _caveSubTris.Count; sub++)
                mesh.SetTriangles(_caveSubTris[sub], sub);
            mesh.RecalculateNormals();
            mesh.RecalculateTangents();
            mesh.RecalculateBounds();
            var go = new GameObject("CaveModel");
            go.transform.SetParent(w, false);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = go.AddComponent<MeshRenderer>();
            renderer.sharedMaterials = _caveMats.ToArray();
            // TwoSided: single inward-facing skin; the sun
            // above the vault must see it in the shadow map
            // or light leaks through the roof.
            renderer.shadowCastingMode =
                ShadowCastingMode.TwoSided;
            renderer.receiveShadows = true;
            var collider = go.AddComponent<MeshCollider>();
            collider.sharedMesh = mesh;
            int triCount = 0;
            foreach (List<int> subTris in _caveSubTris)
                triCount += subTris.Count / 3;
            Debug.Log("CaveModel: " + _caveVerts.Count
                + " verts, " + triCount
                + " tris, " + _caveSubTris.Count + " submeshes");
        }

        /// <summary>Vaulted ceiling height (v0.1.15): ~15.5 m
        /// at the centre, ~10.8 m at the side walls, with noise
        /// relief that fades at the skylight rim and perimeter.
        /// Shared by the ceiling mesh, wall tops, stalactites,
        /// columns and lamp cables so everything meets.</summary>
        private static float CaveCeilingY(float x, float z)
        {
            float fx = Mathf.Clamp01(1f - (x / 22f) * (x / 22f));
            float fz = 1f - 0.35f * Mathf.Clamp01((z / 19f) * (z / 19f));
            float y = 10.8f + 4.7f * Mathf.Pow(fx, 0.7f) * fz;
            float dx = Mathf.Max(0f, Mathf.Max(-4f - x, x - 1.5f));
            float dz = Mathf.Max(0f, Mathf.Max(6f - z, z - 11f));
            float crackFade = Mathf.SmoothStep(0f, 1f,
                Mathf.Clamp01(Mathf.Sqrt(dx * dx + dz * dz) / 2f));
            float edgeFade = Mathf.SmoothStep(0f, 1f,
                Mathf.Clamp01(Mathf.Min(22f - Mathf.Abs(x),
                    19f - Mathf.Abs(z)) / 2.5f));
            y -= CaveNoise(x, z, 71.7f) * 0.55f
                * crackFade * (0.25f + 0.75f * edgeFade);
            return y;
        }

        /// <summary>Visual floor height: flat through the
        /// central routes/workshop, gently undulating toward
        /// the walls. Collider floor stays at y=0; relief is
        /// kept under 0.12 m so feet never visibly sink/float.</summary>
        private static float CaveFloorY(float x, float z)
        {
            float edge = Mathf.SmoothStep(0f, 1f,
                Mathf.Clamp01((Mathf.Max(Mathf.Abs(x) / 22f,
                    Mathf.Abs(z) / 19f) - 0.5f) / 0.45f));
            return -0.03f + CaveNoise(x, z, 97.3f) * 0.13f * edge;
        }

        /// <summary>Procedural cave shell (v0.1.15 rebuild):
        /// noise-displaced organic walls, wet lower band,
        /// vaulted ceiling with skylight hole, undulating
        /// floor. Chamber 44x38 m, ceiling peak ~15.5 m.
        /// Invisible box colliders in BuildCave match the
        /// bounds; grids merge into the single CaveModel mesh
        /// (see FinalizeCaveModel).</summary>
        private void BuildProceduralCave(Transform w, Material rock,
            Material rockDark, Material floor, Material wetRock)
        {
            // UVs in world units /12 (material texture scale 3,
            // so the grain repeats roughly every 4 m).
            System.Func<float, float, Vector2> wallUv =
                (u, v) => new Vector2(u * 44f / 12f, v * 14f / 12f);
            System.Func<float, float, Vector2> sideUv =
                (u, v) => new Vector2(u * 38f / 12f, v * 14f / 12f);
            System.Func<float, float, bool> doorHole =
                (u, v) => Mathf.Abs(Mathf.Lerp(-22f, 22f, u)) < 3.05f
                    && v * CaveCeilingY(Mathf.Lerp(-22f, 22f, u), -19f) < 6.05f;

            // South wall (z=+19, faces -z: flip), top follows
            // the vault profile.
            ShellPiece(w, GridMesh(72, 16,
                (u, v) =>
                {
                    float x = Mathf.Lerp(-22f, 22f, u);
                    float y = v * CaveCeilingY(x, 19f);
                    return new Vector3(x, y,
                        19f - CaveWallDisp(x, y, SeedSouth, 22f));
                }, wallUv, null, flip: true), rock, "CaveWallSouth", true);
            // North wall (z=-19, faces +z), tunnel mouth hole
            // 6 wide x 6 tall at x=0.
            ShellPiece(w, GridMesh(72, 16,
                (u, v) =>
                {
                    float x = Mathf.Lerp(-22f, 22f, u);
                    float y = v * CaveCeilingY(x, -19f);
                    return new Vector3(x, y,
                        -19f + CaveWallDisp(x, y, SeedNorth, 22f));
                }, wallUv, doorHole, flip: false), rock, "CaveWallNorth", true);
            // West wall (x=-22, faces +x: flip).
            ShellPiece(w, GridMesh(60, 16,
                (u, v) =>
                {
                    float z = Mathf.Lerp(-19f, 19f, u);
                    float y = v * CaveCeilingY(-22f, z);
                    return new Vector3(
                        -22f + CaveWallDisp(z, y, SeedWest, 19f), y, z);
                }, sideUv, null, flip: true), rock, "CaveWallWest", true);
            // East wall (x=+22, faces -x).
            ShellPiece(w, GridMesh(60, 16,
                (u, v) =>
                {
                    float z = Mathf.Lerp(-19f, 19f, u);
                    float y = v * CaveCeilingY(22f, z);
                    return new Vector3(
                        22f - CaveWallDisp(z, y, SeedEast, 19f), y, z);
                }, sideUv, null, flip: false), rock, "CaveWallEast", true);

            // Wet lower band: darker, glossier rock for the
            // bottom 2.4 m, sitting 0.035 m proud of the wall
            // displacement so it reads as damp stone.
            System.Func<float, float, Vector2> wetUv =
                (u, v) => new Vector2(u * 44f / 12f, v * 2.4f / 12f);
            System.Func<float, float, Vector2> wetSideUv =
                (u, v) => new Vector2(u * 38f / 12f, v * 2.4f / 12f);
            ShellPiece(w, GridMesh(72, 3,
                (u, v) =>
                {
                    float x = Mathf.Lerp(-22f, 22f, u), y = v * 2.4f;
                    return new Vector3(x, y,
                        19f - CaveWallDisp(x, y, SeedSouth, 22f) - 0.035f);
                }, wetUv, null, flip: true), wetRock, "WetBandSouth", false);
            ShellPiece(w, GridMesh(72, 3,
                (u, v) =>
                {
                    float x = Mathf.Lerp(-22f, 22f, u), y = v * 2.4f;
                    return new Vector3(x, y,
                        -19f + CaveWallDisp(x, y, SeedNorth, 22f) + 0.035f);
                }, wetUv,
                (u, v) => Mathf.Abs(Mathf.Lerp(-22f, 22f, u)) < 3.05f,
                flip: false), wetRock, "WetBandNorth", false);
            ShellPiece(w, GridMesh(60, 3,
                (u, v) =>
                {
                    float z = Mathf.Lerp(-19f, 19f, u), y = v * 2.4f;
                    return new Vector3(
                        -22f + CaveWallDisp(z, y, SeedWest, 19f) + 0.035f, y, z);
                }, wetSideUv, null, flip: true), wetRock, "WetBandWest", false);
            ShellPiece(w, GridMesh(60, 3,
                (u, v) =>
                {
                    float z = Mathf.Lerp(-19f, 19f, u), y = v * 2.4f;
                    return new Vector3(
                        22f - CaveWallDisp(z, y, SeedEast, 19f) - 0.035f, y, z);
                }, wetSideUv, null, flip: false), wetRock, "WetBandEast", false);

            // Vaulted ceiling (faces down) with a real skylight
            // hole (x -4..1.5, z 6..11) for the sun shaft.
            ShellPiece(w, GridMesh(56, 48,
                (u, v) =>
                {
                    float x = Mathf.Lerp(-22f, 22f, u);
                    float z = Mathf.Lerp(-19f, 19f, v);
                    return new Vector3(x, CaveCeilingY(x, z), z);
                },
                (u, v) => new Vector2(u * 44f / 12f, v * 38f / 12f),
                (u, v) =>
                {
                    float x = Mathf.Lerp(-22f, 22f, u);
                    float z = Mathf.Lerp(-19f, 19f, v);
                    return x > -4.05f && x < 1.55f
                        && z > 5.95f && z < 11.05f;
                },
                flip: false), rockDark, "CaveCeiling", true);

            // Floor (faces up: flip).
            ShellPiece(w, GridMesh(48, 40,
                (u, v) =>
                {
                    float x = Mathf.Lerp(-22f, 22f, u);
                    float z = Mathf.Lerp(-19f, 19f, v);
                    return new Vector3(x, CaveFloorY(x, z), z);
                },
                (u, v) => new Vector2(u * 44f / 12f, v * 38f / 12f),
                null, flip: true), floor, "CaveFloor", false);
        }

        /// <summary>Noise-displaced cone mesh (stalactites /
        /// stalagmites, v0.1.8): stacked rings with a tapering,
        /// wobbling radius instead of a perfect primitive cone.
        /// 8 segments x 5 rings = 80 tris.</summary>
        private GameObject DisplacedCone(Transform parent, Vector3 pos,
            float radius, float height, Material mat, bool pointDown,
            float seed)
        {
            const int seg = 8, rings = 5;
            var verts = new List<Vector3>();
            var uvs = new List<Vector2>();
            var tris = new List<int>();
            for (int r = 0; r <= rings; r++)
            {
                float t = r / (float)rings; // 0 base .. 1 tip
                float y = (pointDown ? 0.5f - t : t - 0.5f) * height;
                float ringR = radius * (1f - t * 0.92f)
                    * (1f + Mathf.Sin(t * 9f + seed) * 0.12f);
                float wobbleX = Mathf.Sin(t * 5f + seed * 2f)
                    * radius * 0.18f * t;
                float wobbleZ = Mathf.Cos(t * 4f + seed)
                    * radius * 0.18f * t;
                for (int i = 0; i <= seg; i++)
                {
                    float a = i / (float)seg * Mathf.PI * 2f;
                    float rr = ringR * (0.82f + CaveNoise(
                        Mathf.Cos(a) * 1.5f + seed, t * 3f, seed) * 0.36f);
                    verts.Add(new Vector3(
                        wobbleX + Mathf.Cos(a) * rr, y,
                        wobbleZ + Mathf.Sin(a) * rr));
                    uvs.Add(new Vector2(i / (float)seg, t));
                }
            }
            for (int r = 0; r < rings; r++)
            for (int i = 0; i < seg; i++)
            {
                int a = r * (seg + 1) + i;
                int b = a + 1, c = a + seg + 1, d = c + 1;
                // Outward-facing for a tip-up cone; mirrored when
                // pointDown flips the ring order along Y.
                if (!pointDown)
                {
                    tris.Add(a); tris.Add(c); tris.Add(b);
                    tris.Add(b); tris.Add(c); tris.Add(d);
                }
                else
                {
                    tris.Add(a); tris.Add(b); tris.Add(c);
                    tris.Add(b); tris.Add(d); tris.Add(c);
                }
            }
            var mesh = new Mesh { name = "DisplacedCone" };
            mesh.SetVertices(verts);
            mesh.SetUVs(0, uvs);
            mesh.SetTriangles(tris, 0);
            mesh.RecalculateNormals();
            mesh.RecalculateTangents();
            mesh.RecalculateBounds();
            var go = new GameObject(pointDown ? "Stalactite" : "Stalagmite");
            go.transform.SetParent(parent, false);
            go.transform.localPosition = pos;
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            go.AddComponent<MeshRenderer>().sharedMaterial = mat;
            return go;
        }

        /// <summary>Cave wall lights (v0.1.8): warm sconces mounted
        /// in the rock walls — 8 around the cave, 2 in the tunnel.
        /// Each is a dark metal backplate + arm + cone shade with an
        /// emissive bulb (2.2x since v0.1.11, was 2.8x) and a
        /// shadowless warm PointLight (range 11 since v0.1.11,
        /// was 7.5 — pools were tiny) pooling light on
        /// the wall/floor. Flicker runs in UpdateAmbientFx; F2 Low
        /// disables half the lights (bulbs stay emissive). Order is
        /// round-robin by wall so the Low half still covers all
        /// four cave walls. Placement avoids the door (x +-2 north),
        /// forge chimney (east z=-6.5), generator (west z=-0.6) and
        /// quest anchors; housings sit proud of the flat wall faces
        /// (cave x +-15 / z +-13, tunnel x +-4) so random wall-rock
        /// decor reads as the sconce being set into the rock.</summary>
        private void BuildWallLights(Transform w)
        {
            Material housing = Mat(new Color(0.16f, 0.16f, 0.18f),
                0.55f, 0.7f, 0f, "metal");
            Material bulb = Mat(new Color(1f, 0.72f, 0.38f),
                0.3f, 0f, 2.2f);
            // (wall point, inward direction) v0.1.15 layout:
            // sconces ride the new shell displacement.
            var spots = new[]
            {
                (new Vector3(-14f, 3.2f,
                    -19f + CaveWallDisp(-14f, 3.2f, SeedNorth, 22f) - 0.04f),
                    Vector3.forward),
                (new Vector3(
                    22f - CaveWallDisp(4f, 3.2f, SeedEast, 19f) + 0.04f,
                    3.2f, 4f), Vector3.left),
                (new Vector3(-12f, 3.2f,
                    19f - CaveWallDisp(-12f, 3.2f, SeedSouth, 22f) + 0.04f),
                    Vector3.back),
                (new Vector3(
                    -22f + CaveWallDisp(8f, 3.2f, SeedWest, 19f) - 0.04f,
                    3.2f, 8f), Vector3.right),
                (new Vector3(14f, 3.2f,
                    -19f + CaveWallDisp(14f, 3.2f, SeedNorth, 22f) - 0.04f),
                    Vector3.forward),
                (new Vector3(
                    22f - CaveWallDisp(-15f, 3.2f, SeedEast, 19f) + 0.04f,
                    3.2f, -15f), Vector3.left),
                (new Vector3(12f, 3.2f,
                    19f - CaveWallDisp(12f, 3.2f, SeedSouth, 22f) + 0.04f),
                    Vector3.back),
                (new Vector3(
                    -22f + CaveWallDisp(-12f, 3.2f, SeedWest, 19f) - 0.04f,
                    3.2f, -12f), Vector3.right),
                // Tunnel walls (inner faces x +-5).
                (new Vector3(-4.85f, 3.2f, -26f), Vector3.right),
                (new Vector3(4.85f, 3.2f, -38f), Vector3.left),
            };
            foreach (var (pos, inward) in spots)
            {
                var sconce = new GameObject("WallLight");
                sconce.transform.SetParent(w, false);
                sconce.transform.position = pos;
                sconce.transform.rotation =
                    Quaternion.LookRotation(inward);
                Transform t = sconce.transform;
                // Backplate set into the rock, arm reaching out,
                // cone shade over the bulb. Local +Z = into cave.
                Box(t, new Vector3(0f, 0f, 0.06f),
                    new Vector3(0.36f, 0.52f, 0.12f), housing);
                Box(t, new Vector3(0f, 0.18f, 0.30f),
                    new Vector3(0.08f, 0.08f, 0.48f), housing);
                Cone(t, new Vector3(0f, 0.24f, 0.52f), 0.27f, 0.24f,
                    housing, pointDown: false);
                Sphere(t, new Vector3(0f, 0.09f, 0.52f), 0.11f, bulb);
                Cylinder(t, new Vector3(0f, -0.05f, 0.52f),
                    0.035f, 0.12f, housing);
                foreach (Renderer r in
                    sconce.GetComponentsInChildren<Renderer>())
                    r.shadowCastingMode = ShadowCastingMode.Off;
                _wallLights.Add(PointLight(t,
                    new Vector3(0f, 0.05f, 0.68f),
                    new Color(1f, 0.68f, 0.36f), 1.90f, 14f));
            }
        }

        private void BuildForge()
        {
            Transform w = _world;
            Material stone = Mat(new Color(0.34f, 0.30f, 0.27f), 1f, 0f, 0f, "rock");
            Material metal = Mat(new Color(0.36f, 0.37f, 0.40f), 0.5f, 0.85f, 0f, "metal");
            // Forge body on the east wall (v0.1.15: x 20.4, z -9)
            // with hood + chimney reaching into the vault.
            Box(w, new Vector3(20.4f, 0.75f, -9f), new Vector3(2.2f, 1.5f, 2.6f),
                stone, true);
            Box(w, new Vector3(20.1f, 1.15f, -9f), new Vector3(1.4f, 0.7f, 2.0f),
                Mat(new Color(0.12f, 0.10f, 0.09f), 1f));
            Cone(w, new Vector3(20.4f, 2.3f, -9f), 1.5f, 1.6f, metal,
                pointDown: false);
            Cylinder(w, new Vector3(20.4f, 6.2f, -9f), 0.42f, 6.6f, metal);
            // Glowing coals + fire particles + light + loop.
            for (int i = 0; i < 9; i++)
                Sphere(w, new Vector3(20.1f + Random.Range(-0.4f, 0.4f),
                    1.35f + Random.Range(0f, 0.18f),
                    -9f + Random.Range(-0.75f, 0.75f)),
                    Random.Range(0.13f, 0.22f),
                    Mat(new Color(1f, 0.45f, 0.12f), 0.6f, 0f, 2.0f));
            // CPU fire (kept as the fallback if compute is
            // unavailable) + GPU fire (v0.1.9). The CPU systems
            // are only switched off once the GPU sim is up.
            ParticleSystem cpuFlames = MakeParticles(w,
                new Vector3(20.1f, 1.6f, -9f),
                new Color(1f, 0.6f, 0.2f, 0.8f), 0.18f, 0.8f, 1.4f, 90, 22f);
            ParticleSystem cpuSparks = MakeParticles(w,
                new Vector3(20.1f, 1.7f, -9f),
                new Color(1f, 0.8f, 0.35f, 0.9f), 0.05f, 1.6f, 1.8f, 50, 18f);
            var gpuFireGo = new GameObject("GpuForgeFire");
            gpuFireGo.transform.SetParent(w, false);
            _gpuFire = gpuFireGo.AddComponent<GpuForgeFire>();
            if (_gpuFire.Initialize(
                    new Vector3(20.1f, 1.5f, -9f),
                    new Vector3(0.34f, 0f, 0.62f))) // v0.1.11: tighter spawn, flame column reads
            {
                cpuFlames.Stop(true,
                    ParticleSystemStopBehavior.StopEmittingAndClear);
                cpuSparks.Stop(true,
                    ParticleSystemStopBehavior.StopEmittingAndClear);
                cpuFlames.gameObject.SetActive(false);
                cpuSparks.gameObject.SetActive(false);
            }
            _forgeLight = PointLight(w, new Vector3(19.1f, 1.9f, -9f),
                new Color(1f, 0.62f, 0.30f), 2.1f, 12f);
            _audio.MakeLoop("forge_loop", new Vector3(19.9f, 1.5f, -9f), 0.5f, 14f);
            // Anvil.
            Box(w, new Vector3(18.3f, 0.45f, -9f), new Vector3(0.5f, 0.9f, 0.5f),
                Mat(new Color(0.40f, 0.32f, 0.22f), 0.9f, 0f, 0f, "wood"), true);
            Box(w, new Vector3(18.3f, 1.02f, -9f), new Vector3(1.15f, 0.24f, 0.42f),
                metal);
            Cone(w, new Vector3(17.65f, 1.02f, -9f), 0.2f, 0.55f, metal,
                pointDown: false, rot: new Vector3(0f, 0f, 90f));
        }

        private GameObject BuildWorkbench(Vector3 basePos, float rotY)
        {
            var bench = new GameObject("Workbench");
            bench.transform.SetParent(_world, false);
            bench.transform.position = basePos;
            bench.transform.rotation = Quaternion.Euler(0f, rotY, 0f);
            Transform b = bench.transform;
            Material top = Mat(new Color(0.66f, 0.55f, 0.42f), 0.8f, 0f, 0f, "wood");
            Material legs = Mat(new Color(0.36f, 0.37f, 0.40f), 0.5f, 0.85f, 0f, "metal");
            Box(b, new Vector3(0f, 1f, 0f), new Vector3(3.4f, 0.16f, 1.3f), top, true);
            foreach (float sx in new[] { -1.5f, 1.5f })
            foreach (float sz in new[] { -0.5f, 0.5f })
                Box(b, new Vector3(sx, 0.5f, sz), new Vector3(0.14f, 1f, 0.14f),
                    legs, true);
            // Monitor with glowing schematic, computer screen model, hammer.
            Box(b, new Vector3(-1.15f, 1.62f, -0.32f), new Vector3(1.05f, 0.68f, 0.07f),
                legs, false, new Vector3(-6f, 14f, 0f));
            Box(b, new Vector3(-1.13f, 1.62f, -0.27f), new Vector3(0.92f, 0.55f, 0.03f),
                Mat(new Color(0.12f, 0.52f, 0.78f), 0.25f, 0f, 2f),
                false, new Vector3(-6f, 14f, 0f));
            PlaceModel(b, new Vector3(1.32f, 1.08f, -0.36f),
                "desk_computerScreen", 1.05f, -20f, spaceKit: true, castShadow: false);
            GameObject hammer = PlaceModel(b, new Vector3(0.42f, 1.13f, 0.44f),
                "tool-hammer", 2.4f, 34f, castShadow: false);
            hammer.transform.rotation = Quaternion.Euler(0f, 34f, 90f);
            RegisterProcLight(PointLight(b,
                new Vector3(0f, 2.1f, 0.4f),
                new Color(0.85f, 0.92f, 1f), 0.65f, 7f),
                0.07f, 22f);
            return bench;
        }

        private void BuildSuitFrame(Vector3 pos)
        {
            _suitFrame = new GameObject("SuitFrame");
            _suitFrame.transform.SetParent(_world, false);
            _suitFrame.transform.position = pos;
            _suitFrame.transform.rotation = Quaternion.Euler(0f, 180f, 0f);
            Transform f = _suitFrame.transform;
            Material grey = Mat(SuitColors[1], 0.6f, 0.8f, 0f, "suit");
            Material dark = Mat(SuitAccent[1], 0.6f, 0.8f, 0f, "suit");
            // Stand pole (always visible).
            Cylinder(f, new Vector3(0f, 1f, -0.25f), 0.05f, 2f, dark);
            Box(f, new Vector3(0f, 0.05f, -0.1f), new Vector3(0.9f, 0.1f, 0.7f), dark);
            void Part(string name, Vector3 p, Vector3 size, Material m)
            {
                GameObject part = Box(f, p, size, m, false, name: name);
                part.SetActive(false);
                _suitFrameParts.Add(part);
            }
            GameObject ring = Torus(f, new Vector3(0f, 1.42f, 0.24f), 0.13f, 0.035f,
                Mat(new Color(0.65f, 0.92f, 1f), 0.2f, 0f, 2.6f),
                name: "ReactorRing");
            ring.SetActive(false);
            _suitFrameParts.Add(ring);
            Part("Torso", new Vector3(0f, 1.32f, 0f), new Vector3(0.62f, 0.62f, 0.38f), grey);
            Part("ChestPlate", new Vector3(0f, 1.45f, 0.2f), new Vector3(0.56f, 0.34f, 0.08f), grey);
            Part("Abs0", new Vector3(0f, 1.08f, 0.18f), new Vector3(0.46f, 0.11f, 0.07f), dark);
            Part("Abs1", new Vector3(0f, 0.95f, 0.18f), new Vector3(0.44f, 0.11f, 0.07f), grey);
            Part("Abs2", new Vector3(0f, 0.82f, 0.18f), new Vector3(0.42f, 0.11f, 0.07f), dark);
            Part("PauldronL", new Vector3(-0.44f, 1.56f, 0f), new Vector3(0.3f, 0.26f, 0.36f), grey);
            Part("PauldronR", new Vector3(0.44f, 1.56f, 0f), new Vector3(0.3f, 0.26f, 0.36f), grey);
            Part("ArmL", new Vector3(-0.46f, 1.12f, 0f), new Vector3(0.2f, 0.66f, 0.24f), grey);
            Part("ArmR", new Vector3(0.46f, 1.12f, 0f), new Vector3(0.2f, 0.66f, 0.24f), grey);
            Part("LegL", new Vector3(-0.18f, 0.45f, 0f), new Vector3(0.26f, 0.78f, 0.3f), grey);
            Part("LegR", new Vector3(0.18f, 0.45f, 0f), new Vector3(0.26f, 0.78f, 0.3f), grey);
            Part("BootL", new Vector3(-0.18f, 0.07f, 0.06f), new Vector3(0.28f, 0.14f, 0.44f), dark);
            Part("BootR", new Vector3(0.18f, 0.07f, 0.06f), new Vector3(0.28f, 0.14f, 0.44f), dark);
            Part("Helmet", new Vector3(0f, 1.86f, 0f), new Vector3(0.36f, 0.4f, 0.38f), grey);
            Part("Faceplate", new Vector3(0f, 1.84f, 0.19f), new Vector3(0.3f, 0.32f, 0.05f), dark);
            Part("Visor", new Vector3(0f, 1.92f, 0.22f), new Vector3(0.24f, 0.05f, 0.03f),
                Mat(new Color(0.65f, 0.92f, 1f), 0.2f, 0f, 2.6f));

            // Holographic assembly display + welding rig
            // (v0.1.13): shown while a build stage runs.
            _holoGroup = new GameObject("HoloAssembly");
            _holoGroup.transform.SetParent(f, false);
            _holoGroup.transform.localPosition =
                new Vector3(0f, 1.35f, 0f);
            Transform hg = _holoGroup.transform;
            Material holo = TransparentMat(
                new Color(0.35f, 0.85f, 1f, 0.35f));
            _holoRing = Torus(hg, Vector3.zero, 0.95f, 0.02f,
                holo, new Vector3(90f, 0f, 0f), "HoloRing");
            _holoRing.GetComponent<Renderer>().shadowCastingMode =
                ShadowCastingMode.Off;
            Torus(hg, new Vector3(0f, -0.85f, 0f), 0.75f, 0.015f,
                holo, new Vector3(90f, 0f, 0f), "HoloRingBase")
                .GetComponent<Renderer>().shadowCastingMode =
                ShadowCastingMode.Off;
            foreach (float hx in new[] { -1.25f, 1.25f })
            {
                GameObject panel = Box(hg,
                    new Vector3(hx, 0.25f, 0.35f),
                    new Vector3(0.85f, 0.55f, 0.02f), holo,
                    false, new Vector3(0f, hx < 0f ? 24f : -24f, 0f));
                panel.GetComponent<Renderer>().shadowCastingMode =
                    ShadowCastingMode.Off;
            }
            RegisterProcLight(PointLight(hg,
                new Vector3(0f, 0.2f, 0.6f),
                new Color(0.45f, 0.85f, 1f), 0.8f, 6f),
                0.12f, 22f);
            _holoGroup.SetActive(false);
            _weldFx = MakeParticles(f,
                new Vector3(0.45f, 1.35f, 0.45f),
                new Color(1f, 0.85f, 0.45f, 0.95f),
                0.035f, 0.55f, 2.6f, 140, 55f, gravity: 0.55f);
            SetEmission(_weldFx, false);
            _weldLight = PointLight(f,
                new Vector3(0.45f, 1.4f, 0.55f),
                new Color(0.75f, 0.88f, 1f), 1.6f, 7f);
            _weldLight.enabled = false;
        }

        // --------------------------------------- atmosphere (v0.1.13)

        private ParticleSystem MakeDust(Transform parent,
            Vector3 pos, Vector3 boxSize, int count, Color color)
        {
            var go = new GameObject("DustVolume");
            go.transform.SetParent(parent, false);
            go.transform.localPosition = pos;
            var ps = go.AddComponent<ParticleSystem>();
            ParticleSystem.MainModule main = ps.main;
            main.loop = true;
            main.startLifetime = 12f;
            main.startSpeed = 0.05f;
            main.startSize = 0.04f;
            main.startColor = color;
            main.maxParticles = count;
            main.simulationSpace =
                ParticleSystemSimulationSpace.World;
            ParticleSystem.EmissionModule emission = ps.emission;
            emission.rateOverTime = count / 12f;
            ParticleSystem.ShapeModule shape = ps.shape;
            shape.shapeType = ParticleSystemShapeType.Box;
            shape.scale = boxSize;
            ParticleSystem.VelocityOverLifetimeModule vel =
                ps.velocityOverLifetime;
            vel.enabled = true;
            vel.x = new ParticleSystem.MinMaxCurve(-0.03f, 0.03f);
            vel.y = new ParticleSystem.MinMaxCurve(-0.015f, 0.01f);
            vel.z = new ParticleSystem.MinMaxCurve(-0.03f, 0.03f);
            var renderer = ps.GetComponent<ParticleSystemRenderer>();
            renderer.material = new Material(
                Shader.Find("Particles/Standard Unlit"))
            {
                color = color
            };
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            return ps;
        }

        private Material HazeMat()
        {
            string key = "haze";
            Material mat;
            if (_matCache.TryGetValue(key, out mat)) return mat;
            mat = new Material(Shader.Find("Standard"))
            {
                color = new Color(0.72f, 0.66f, 0.58f, 0.045f)
            };
            mat.SetFloat("_Mode", 3f);
            mat.SetInt("_SrcBlend", (int)BlendMode.SrcAlpha);
            mat.SetInt("_DstBlend",
                (int)BlendMode.OneMinusSrcAlpha);
            mat.SetInt("_ZWrite", 0);
            mat.DisableKeyword("_ALPHATEST_ON");
            mat.EnableKeyword("_ALPHABLEND_ON");
            mat.DisableKeyword("_ALPHAPREMULTIPLY_ON");
            mat.renderQueue = 2990;
            _matCache[key] = mat;
            return mat;
        }

        /// <summary>Volumetric-feel cave air (v0.1.13): drifting
        /// dust motes through the whole cave + tunnel, plus a
        /// few very faint haze sheets the lamp/sun light reads
        /// against. Cheapest built-in-RP approximation; F2 Low
        /// thins the dust and drops the sheets.</summary>
        private void BuildCaveAtmosphere(Transform w)
        {
            _caveDust = MakeDust(w, new Vector3(0f, 5f, 0f),
                new Vector3(40f, 9f, 34f), 340,
                new Color(1f, 0.90f, 0.75f, 0.18f));
            _tunnelDust = MakeDust(w, new Vector3(0f, 4f, -33.5f),
                new Vector3(8.5f, 7f, 27f), 140,
                new Color(1f, 0.88f, 0.72f, 0.16f));
            Material haze = HazeMat();
            foreach (Vector3 hp in new[]
            {
                new Vector3(0f, 3.4f, -12f),
                new Vector3(-3f, 4f, -3f),
                new Vector3(3f, 3.6f, 6f),
                new Vector3(0f, 4.2f, 14f),
                new Vector3(0f, 3.6f, -26f),
                new Vector3(0f, 3.8f, -38f)
            })
            {
                bool tunnel = hp.z < -19f;
                GameObject sheet = Box(w, hp,
                    new Vector3(tunnel ? 9.4f : 40f, 5f, 0.05f),
                    haze, false,
                    new Vector3(0f, hp.z * 0.8f, 0f));
                sheet.GetComponent<Renderer>().shadowCastingMode =
                    ShadowCastingMode.Off;
                sheet.GetComponent<Renderer>().receiveShadows = false;
                _hazePlanes.Add(sheet);
            }
        }

        // ---------------------------------------------------------- tunnel + outside

        private void BuildTunnel()
        {
            Transform w = _world;
            Material rock = Mat(new Color(0.50f, 0.48f, 0.44f), 1f, 0f, 0f, "rock");
            Material rockDark = Mat(new Color(0.37f, 0.36f, 0.33f), 1f, 0f, 0f, "rock");
            Material wetRock = Mat(new Color(0.30f, 0.31f, 0.30f), 0.38f, 0f, 0f, "rock");
            Material floor = Mat(new Color(0.53f, 0.50f, 0.45f), 1f, 0f, 0f, "floor");
            Material crate = Mat(new Color(0.55f, 0.44f, 0.30f), 0.85f, 0f, 0f, "wood");

            // Tunnel z -19..-48, 10 wide, 9 tall arched.
            // Invisible colliders; visible shell is displaced
            // grid meshes below.
            Box(w, new Vector3(0f, -0.5f, -33.5f), new Vector3(11f, 1f, 30f), floor, true).GetComponent<Renderer>().enabled = false;
            Box(w, new Vector3(0f, 9.4f, -33.5f), new Vector3(11f, 1f, 30f), rockDark, true).GetComponent<Renderer>().enabled = false;
            Box(w, new Vector3(-5.5f, 4.5f, -33.5f), new Vector3(1f, 10f, 30f), rock, true).GetComponent<Renderer>().enabled = false;
            Box(w, new Vector3(5.5f, 4.5f, -33.5f), new Vector3(1f, 10f, 30f), rock, true).GetComponent<Renderer>().enabled = false;
            Box(w, new Vector3(0f, 4.5f, -48.7f), new Vector3(11f, 10f, 1f), rock, true).GetComponent<Renderer>().enabled = false;

            System.Func<float, float, Vector2> tunUv =
                (u, v) => new Vector2(u * 29f / 12f, v * 9f / 12f);
            // West tunnel wall (faces +x: flip).
            ShellPiece(w, GridMesh(44, 12,
                (u, v) =>
                {
                    float z = Mathf.Lerp(-19f, -48f, u), y = v * 9f;
                    return new Vector3(
                        -5f + CaveWallDisp(z, y, SeedWest + 4f, 29f) * 0.8f, y, z);
                }, tunUv, null, flip: true), rock, "TunnelWallWest", true);
            // East tunnel wall (faces -x).
            ShellPiece(w, GridMesh(44, 12,
                (u, v) =>
                {
                    float z = Mathf.Lerp(-19f, -48f, u), y = v * 9f;
                    return new Vector3(
                        5f - CaveWallDisp(z, y, SeedEast + 4f, 29f) * 0.8f, y, z);
                }, tunUv, null, flip: false), rock, "TunnelWallEast", true);
            // Wet bands.
            ShellPiece(w, GridMesh(44, 3,
                (u, v) =>
                {
                    float z = Mathf.Lerp(-19f, -48f, u), y = v * 2.2f;
                    return new Vector3(
                        -5f + CaveWallDisp(z, y, SeedWest + 4f, 29f) * 0.8f + 0.035f, y, z);
                }, tunUv, null, flip: true), wetRock, "TunnelWetWest", false);
            ShellPiece(w, GridMesh(44, 3,
                (u, v) =>
                {
                    float z = Mathf.Lerp(-19f, -48f, u), y = v * 2.2f;
                    return new Vector3(
                        5f - CaveWallDisp(z, y, SeedEast + 4f, 29f) * 0.8f - 0.035f, y, z);
                }, tunUv, null, flip: false), wetRock, "TunnelWetEast", false);
            // Arched ceiling (faces down).
            ShellPiece(w, GridMesh(14, 44,
                (u, v) =>
                {
                    float x = Mathf.Lerp(-5f, 5f, u);
                    float z = Mathf.Lerp(-19f, -48f, v);
                    float y = 9f - (x / 5f) * (x / 5f) * 1.3f
                        - CaveNoise(x, z, 83.1f) * 0.35f;
                    return new Vector3(x, y, z);
                },
                (u, v) => new Vector2(u * 10f / 12f, v * 29f / 12f),
                null, flip: false), rockDark, "TunnelCeiling", true);
            // Floor (faces up: flip).
            ShellPiece(w, GridMesh(12, 40,
                (u, v) =>
                {
                    float x = Mathf.Lerp(-5f, 5f, u);
                    float z = Mathf.Lerp(-19f, -48f, v);
                    float edge = Mathf.SmoothStep(0f, 1f,
                        Mathf.Clamp01((Mathf.Abs(x) / 5f - 0.45f) / 0.5f));
                    float y = -0.03f + CaveNoise(x, z, 97.3f) * 0.12f * edge;
                    return new Vector3(x, y, z);
                },
                (u, v) => new Vector2(u * 10f / 12f, v * 29f / 12f),
                null, flip: true), floor, "TunnelFloor", false);
            // End cap (faces +z).
            ShellPiece(w, GridMesh(14, 12,
                (u, v) =>
                {
                    float x = Mathf.Lerp(-5f, 5f, u), y = v * 9f;
                    return new Vector3(x, y,
                        -48f + CaveWallDisp(x, y, SeedNorth + 4f, 5f) * 0.8f);
                },
                (u, v) => new Vector2(u * 10f / 12f, v * 9f / 12f),
                null, flip: false), rock, "TunnelEndCap", true);

            for (int i = 0; i < 26; i++)
            {
                float h = Random.Range(1f, 3f);
                float x = Random.Range(-4.2f, 4.2f);
                float z = Random.Range(-47f, -20.5f);
                float topY = 8.85f - (x / 5f) * (x / 5f) * 1.3f;
                DisplacedCone(w, new Vector3(x, topY - h * 0.5f, z),
                    Random.Range(0.3f, 0.6f), h, rockDark, true, i * 1.91f);
            }
            for (int i = 0; i < 18; i++)
            {
                float side = i % 2 == 0 ? -1f : 1f;
                Rock(w, new Vector3(side * Random.Range(3.6f, 4.5f), 0.14f,
                    Random.Range(-47f, -20.5f)), Random.Range(0.2f, 0.55f),
                    i % 2 == 0 ? rock : rockDark, 0.6f);
            }
            foreach (float z in new[] { -24f, -30f, -36f, -42f })
            {
                Cylinder(w, new Vector3(0f, 8.15f, z), 0.02f, 1.5f,
                    Mat(new Color(0.1f, 0.1f, 0.1f), 0.8f));
                Cone(w, new Vector3(0f, 7.55f, z), 0.32f, 0.26f,
                    Mat(new Color(0.30f, 0.32f, 0.34f), 0.5f, 0.8f, 0f, "metal"),
                    pointDown: false);
                Sphere(w, new Vector3(0f, 7.35f, z), 0.14f,
                    Mat(new Color(1f, 0.8f, 0.5f), 0.3f, 0f, 2.4f))
                    .GetComponent<Renderer>().shadowCastingMode =
                    ShadowCastingMode.Off;
                _tunnelLamps.Add(RegisterProcLight(PointLight(w,
                    new Vector3(0f, 7f, z),
                    new Color(1f, 0.78f, 0.5f), 1.6f, 14f),
                    0.04f, 36f));
            }
            foreach (Vector3 p in new[]
            {
                new Vector3(-3.9f, 0.65f, -25f), new Vector3(3.9f, 0.65f, -29f),
                new Vector3(-3.9f, 0.65f, -35f), new Vector3(3.9f, 0.65f, -40f),
                new Vector3(3.9f, 1.9f, -40f), new Vector3(-3.9f, 0.65f, -44f)
            })
                Box(w, p, Vector3.one * 1.3f, crate, true,
                    new Vector3(0f, Random.Range(-11f, 11f), 0f));

            // Escape pad at the tunnel end (z=-44.5).
            Cylinder(w, new Vector3(0f, 0.12f, -44.5f), 2f,
                0.24f, Mat(new Color(0.42f, 0.44f, 0.48f),
                    0.6f, 0.5f, 0f, "metal"), collider: true);
            GameObject padRing = Torus(w,
                new Vector3(0f, 0.30f, -44.5f), 1.6f, 0.07f,
                Mat(new Color(0.45f, 0.90f, 1f), 0.3f, 0f, 2.6f),
                new Vector3(90f, 0f, 0f), "EscapePadRing");
            padRing.GetComponent<Renderer>().shadowCastingMode =
                ShadowCastingMode.Off;
            RegisterProcLight(PointLight(w,
                new Vector3(0f, 1.8f, -44.5f),
                new Color(0.55f, 0.90f, 1f), 1.2f, 10f),
                0.14f, 32f);
            MakeParticles(w, new Vector3(0f, 0.4f, -44.5f),
                new Color(0.55f, 0.9f, 1f, 0.65f),
                0.07f, 2.0f, 1.4f, 50, 16f);
            // Chamber + tunnel shell grids become ONE model.
            FinalizeCaveModel(w);
        }

        /// <summary>Suit display stands inside the cave
        /// along the north-east wall of the rebuilt cave.</summary>
        private void BuildSuitStands()
        {
            Transform w = _world;
            for (int mark = 1; mark <= 3; mark++)
            {
                var stand = new GameObject("SuitStand" + mark);
                stand.transform.SetParent(w, false);
                stand.transform.position = new Vector3(
                    6.2f + mark * 3.3f, 0.1f, -17.6f);
                Transform st = stand.transform;
                Cylinder(st, new Vector3(0f, 0.12f, 0f), 0.55f, 0.24f,
                    Mat(new Color(0.30f, 0.31f, 0.34f), 0.5f, 0.8f, 0f, "metal"));
                Material armor = Mat(SuitColors[mark], 0.45f, 0.85f, 0f, "suit");
                Material accent = Mat(SuitAccent[mark], 0.45f, 0.85f, 0f, "suit");
                float bulk = mark == 1 ? 1.18f : 1f;
                Box(st, new Vector3(0f, 1.35f, 0f),
                    new Vector3(0.6f * bulk, 0.66f, 0.38f * bulk), armor);
                Box(st, new Vector3(0f, 1.5f, 0.2f),
                    new Vector3(0.54f * bulk, 0.34f, 0.08f), accent);
                Sphere(st, new Vector3(0f, 1.48f, 0.26f), 0.09f,
                    Mat(new Color(0.65f, 0.92f, 1f), 0.2f, 0f, 3f));
                Box(st, new Vector3(-0.46f * bulk, 1.15f, 0f),
                    new Vector3(0.2f, 0.72f, 0.24f), armor);
                Box(st, new Vector3(0.46f * bulk, 1.15f, 0f),
                    new Vector3(0.2f, 0.72f, 0.24f), armor);
                Box(st, new Vector3(-0.18f, 0.55f, 0f),
                    new Vector3(0.26f * bulk, 0.85f, 0.3f), armor);
                Box(st, new Vector3(0.18f, 0.55f, 0f),
                    new Vector3(0.26f * bulk, 0.85f, 0.3f), armor);
                Box(st, new Vector3(0f, 1.92f, 0f),
                    new Vector3(0.36f, 0.4f, 0.38f), armor);
                Box(st, new Vector3(0f, 1.90f, 0.19f),
                    new Vector3(0.3f, 0.32f, 0.05f), accent);
                Box(st, new Vector3(0f, 1.98f, 0.22f),
                    new Vector3(0.24f, 0.05f, 0.03f),
                    Mat(new Color(0.65f, 0.92f, 1f), 0.2f, 0f, 2.6f));
                RegisterProcLight(PointLight(st,
                    new Vector3(0f, 2.3f, 0.7f),
                    new Color(0.75f, 0.88f, 1f), 0.45f, 5f),
                    0.06f, 20f);
                stand.SetActive(false);
                _stands[mark] = stand;
            }
        }

        // ---------------------------------------------------------- pickups / turrets / rings

        private void AddPickup(string kind, Vector3 pos)
        {
            var node = new GameObject("Pickup_" + kind);
            node.transform.SetParent(_world, false);
            node.transform.position = pos;
            Transform n = node.transform;
            if (kind == "cell")
            {
                Cylinder(n, Vector3.zero, 0.16f, 0.5f,
                    Mat(new Color(0.55f, 0.90f, 1f), 0.25f, 0f, 2.6f));
                Cylinder(n, new Vector3(0f, 0.32f, 0f), 0.10f, 0.14f,
                    Mat(new Color(0.25f, 0.25f, 0.28f), 0.4f, 0.9f));
            }
            else if (kind == "scrap")
            {
                GameObject panel = PlaceModel(n, new Vector3(0f, -0.26f, 0f),
                    "metal-panel", 1.15f, 0f, castShadow: false);
                panel.transform.rotation = Quaternion.Euler(-26f, 0f, 0f);
                Box(n, new Vector3(0.12f, -0.16f, 0.08f),
                    new Vector3(0.4f, 0.08f, 0.3f),
                    Mat(new Color(0.55f, 0.52f, 0.48f), 0.6f, 0.82f, 0f, "suit"),
                    false, new Vector3(-17f, 11f, 29f));
            }
            else if (kind == "fuel")
            {
                // Real red drum, no glow ball.
                PlaceModel(n, new Vector3(0f, -0.26f, 0f), "barrel", 2.1f, 0f,
                    spaceKit: true, castShadow: false);
            }
            else if (kind == "core")
            {
                Sphere(n, Vector3.zero, 0.24f,
                    Mat(new Color(1f, 0.72f, 0.25f), 0.25f, 0f, 2.6f));
                Torus(n, Vector3.zero, 0.35f, 0.05f,
                    Mat(new Color(0.80f, 0.82f, 0.86f), 0.35f, 0.92f, 0f, "metal"),
                    new Vector3(75f, 0f, 0f));
            }
            else // medkit: white box + red cross, no glow ball
            {
                Box(n, Vector3.zero, new Vector3(0.55f, 0.4f, 0.4f),
                    Mat(new Color(0.92f, 0.92f, 0.92f), 0.7f));
                Material red = Mat(new Color(0.85f, 0.15f, 0.15f), 0.6f, 0f, 0.6f);
                Box(n, new Vector3(0f, 0f, 0.21f), new Vector3(0.34f, 0.12f, 0.03f), red);
                Box(n, new Vector3(0f, 0f, 0.21f), new Vector3(0.12f, 0.34f, 0.03f), red);
                Box(n, new Vector3(0f, 0f, -0.21f), new Vector3(0.34f, 0.12f, 0.03f), red);
                Box(n, new Vector3(0f, 0f, -0.21f), new Vector3(0.12f, 0.34f, 0.03f), red);
            }
            Color lightColor = kind == "cell" ? new Color(0.55f, 0.85f, 1f)
                : kind == "scrap" ? new Color(0.85f, 0.88f, 0.92f)
                : kind == "fuel" ? new Color(1f, 0.62f, 0.38f)
                : kind == "core" ? new Color(1f, 0.75f, 0.35f)
                : new Color(1f, 0.85f, 0.80f);
            Light pickupLight = PointLight(n,
                new Vector3(0f, 0.25f, 0f), lightColor,
                kind == "cell" || kind == "core" ? 0.55f : 0.35f, 3f);
            _pickups.Add(new Pickup
            {
                Node = node, Kind = kind, BaseY = pos.y,
                Phase = Random.Range(0f, 6.28f),
                Light = pickupLight
            });
        }

        private void BuildPickups()
        {
            // v0.1.15: spread across the bigger cave zones
            // (ledges, workshop, forge, storage, tunnel).
            // Totals unchanged: cells/scrap/fuel/cores cover
            // every build stage with spares.
            foreach (Vector3 p in new[]
            {
                new Vector3(-18.5f, 1.85f, 10f), new Vector3(18.5f, 2.15f, -14f),
                new Vector3(19f, 0.9f, 15f), new Vector3(-19f, 0.9f, -16f)
            }) AddPickup("cell", p);
            foreach (Vector3 p in new[]
            {
                new Vector3(-20f, 0.8f, -6f), new Vector3(20f, 0.8f, 1f),
                new Vector3(-8f, 0.8f, 17.5f), new Vector3(14f, 0.8f, 16.5f),
                new Vector3(-16f, 0.8f, 3f), new Vector3(10f, 0.8f, -17.5f),
                new Vector3(-3f, 0.8f, -10f), new Vector3(4f, 0.8f, -22f),
                new Vector3(-4f, 0.8f, -28f), new Vector3(3.6f, 0.8f, -37f),
                new Vector3(-18f, 0.8f, -10f), new Vector3(18f, 0.8f, 10f),
                new Vector3(-12f, 0.8f, 14f), new Vector3(8f, 0.8f, -12f),
                new Vector3(-2f, 0.8f, 17f), new Vector3(15f, 0.8f, -16f)
            }) AddPickup("scrap", p);
            foreach (Vector3 p in new[]
            {
                new Vector3(20.2f, 1.42f, -13f), new Vector3(-20.2f, 1.42f, -10f),
                new Vector3(19.5f, 0.8f, 7f)
            }) AddPickup("fuel", p);
            AddPickup("medkit", new Vector3(4.5f, 0.8f, 15.5f));
            AddPickup("medkit", new Vector3(4f, 1.35f, -35f));
            foreach (Vector3 p in new[]
            {
                new Vector3(-15f, 0.9f, -17.5f),
                new Vector3(19f, 0.9f, -6f),
                new Vector3(-19.5f, 0.9f, 4f),
                new Vector3(4f, 1f, -25f),
                new Vector3(-4f, 1f, -32f),
                new Vector3(4f, 1f, -41f),
                new Vector3(15f, 0.9f, 17.5f),
                new Vector3(-6f, 0.9f, -17.8f)
            }) AddPickup("core", p);
            AddPickup("medkit", new Vector3(-3.8f, 0.9f, -43.5f));
            AddPickup("medkit", new Vector3(19.5f, 0.9f, 17.5f));
        }

        private void BuildTurrets()
        {
            foreach (Vector3 p in new[]
                { new Vector3(-3.6f, 0f, -29f), new Vector3(3.6f, 0f, -38f) })
            {
                var node = new GameObject("Turret");
                node.transform.SetParent(_world, false);
                node.transform.position = p;
                node.transform.rotation = Quaternion.Euler(0f, 180f, 0f);
                node.transform.localScale = Vector3.one * 2.3f;
                GameObject baseModel = ObjModelLoader.Load("turret_base");
                baseModel.transform.SetParent(node.transform, false);
                baseModel.transform.localPosition = new Vector3(2f, 0f, -1.5f);
                // Head pivot at the model's head origin (0.35 up).
                var headPivot = new GameObject("TurretHead");
                headPivot.transform.SetParent(node.transform, false);
                headPivot.transform.localPosition = new Vector3(0f, 0.35f, -0.01f);
                GameObject headModel = ObjModelLoader.Load("turret_head");
                headModel.transform.SetParent(headPivot.transform, false);
                headModel.transform.localPosition = Vector3.zero;
                GameObject muzzle = Sphere(headPivot.transform,
                    new Vector3(0f, 0.28f, -0.42f), 0.09f,
                    Mat(new Color(1f, 0.62f, 0.25f), 0.3f, 0f, 3f),
                    name: "MuzzleFlash");
                muzzle.SetActive(false);
                _turrets.Add(new Turret
                {
                    Node = node,
                    Head = headPivot.transform,
                    Muzzle = muzzle,
                    Timer = Random.Range(0.4f, 1.2f)
                });
            }
        }

    }
}
