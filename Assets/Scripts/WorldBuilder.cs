using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace IronManGame
{
    /// <summary>
    /// Builds the entire world from code: cave (real sun through a
    /// roof crack), tunnel, cave workshop, pickups, turrets.
    /// v0.1.16: cave sculpted in Blender (Tools/blender_cave.py,
    /// headless bpy) as ONE faceted low-poly model matching
    /// Tucker's reference: warm tan/brown flat-shaded rock,
    /// darker grey edges, wooden beam frame over the workshop,
    /// brick forge, Stark Industries crates. Current layout
    /// (v0.1.18, interior tidied v0.1.19): 10x10 m chamber
    /// (x/z -5..5, vault ~4.9 m), workshop north-west, suit
    /// stands north-east, storage east, cot/shelves south,
    /// v0.1.23 film-inspired cave: darker rough rock,
    /// buttress ribs/alcove lintels/floor slabs in the
    /// Blender model, furnished workshop/forge/storage/cot.
    /// lamp-lined tunnel north (z -4.6..-12.9, arched tube
    /// 4.0 wide x 3.8 tall rebuilt in Blender v0.1.21) to an
    /// outside daylight ledge with the escape pad at z=-14.6.
    /// Spawn (0, 0.1, 4.2) facing -Z; centre floor and the
    /// spawn -> workshop -> tunnel paths stay clear of props.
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
        private GameObject _holoGroup;
        private GameObject _holoRing;
        private ParticleSystem _weldFx;
        private Light _weldLight;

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
            // Particles removed (v0.1.22): spawn nothing.
            if (!ParticlesEnabled) return null;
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
            RenderSettings.ambientIntensity = 0.80f;
            RenderSettings.fog = true;
            RenderSettings.fogMode = FogMode.ExponentialSquared;
            RenderSettings.fogColor = new Color(0.62f, 0.70f, 0.80f);
            RenderSettings.fogDensity = 0.0075f;
            DynamicGI.UpdateEnvironment();
        }

        private void BuildPlayer()
        {
            _player = new GameObject("Player");
            _player.transform.position = new Vector3(0f, 0.1f, 4.2f);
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
            // Lamp glow/cone soft depth fade (v0.1.22).
            _camera.depthTextureMode |= DepthTextureMode.Depth;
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
            var top = new Vector3(-0.28f, 4.85f, 2.24f);
            var bottom = new Vector3(2.04f, 0.05f, -1.46f);
            var warm = new Color(1f, 0.93f, 0.78f);

            // Outer glow, mid, bright core (scaled to the
            // larger crack and longer throw).
            ShaftPiece(w, top, bottom, 0.85f, 0.75f, 1.25f, 1.10f,
                warm, 0.025f, 14f, 0.22f);
            ShaftPiece(w, top, bottom, 0.62f, 0.55f, 0.95f, 0.82f,
                warm, 0.035f, 18f, 0.28f);
            ShaftPiece(w, top, bottom, 0.38f, 0.34f, 0.62f, 0.54f,
                warm, 0.050f, 22f, 0.34f);

            Vector3 slope = (bottom - top) / (top.y - bottom.y);
            foreach (Vector3 off in new[]
            {
                new Vector3(-0.45f, 0f, 0.30f),
                new Vector3(0.40f, 0f, 0.24f),
                new Vector3(-0.15f, 0f, -0.40f),
                new Vector3(0.48f, 0f, -0.28f)
            })
            {
                Vector3 t = top + off;
                Vector3 b = t + slope * (top.y - bottom.y);
                b.y = bottom.y;
                ShaftPiece(w, t, b, 0.30f, 0.26f, 0.45f, 0.39f,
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
            // Reference palette: warm tan/brown faceted rock,
            // darker grey edges. No noise texture on the cave
            // mats — flat colour + flat normals = low-poly facets.
            Material rock = Mat(new Color(0.27f, 0.23f, 0.19f), 1f);
            Material rockDark = Mat(new Color(0.16f, 0.15f, 0.14f), 1f);
            Material wetRock = Mat(new Color(0.19f, 0.16f, 0.13f), 0.38f);
            Material floor = Mat(new Color(0.25f, 0.21f, 0.17f), 1f);
            Material crate = Mat(new Color(0.55f, 0.44f, 0.30f), 0.85f, 0f, 0f, "wood");
            Material metal = Mat(new Color(0.48f, 0.50f, 0.54f), 0.55f, 0.75f, 0f, "metal");
            Transform w = _world;

            // Invisible colliders matching the shell bounds:
            // chamber x/z +-5, tunnel mouth 4.1 wide x 3.85 tall
            // in the north wall (v0.1.21 Blender tunnel tube:
            // bore x +-2.0, arch peak 3.8; bounds sit just
            // OUTSIDE the bore so nothing invisible blocks it).
            // Visible rock is the Blender cave model.
            Box(w, new Vector3(0f, -0.5f, 0f), new Vector3(10.6f, 1f, 10.6f), floor, true).GetComponent<Renderer>().enabled = false;
            Box(w, new Vector3(0f, 2.6f, 5.25f), new Vector3(10.6f, 6f, 1f), rock, true).GetComponent<Renderer>().enabled = false;
            Box(w, new Vector3(-5.25f, 2.6f, 0f), new Vector3(1f, 6f, 10.6f), rock, true).GetComponent<Renderer>().enabled = false;
            Box(w, new Vector3(5.25f, 2.6f, 0f), new Vector3(1f, 6f, 10.6f), rock, true).GetComponent<Renderer>().enabled = false;
            Box(w, new Vector3(-3.68f, 2.6f, -5.25f), new Vector3(3.25f, 6f, 1f), rock, true).GetComponent<Renderer>().enabled = false;
            Box(w, new Vector3(3.68f, 2.6f, -5.25f), new Vector3(3.25f, 6f, 1f), rock, true).GetComponent<Renderer>().enabled = false;
            Box(w, new Vector3(0f, 4.5f, -5.25f), new Vector3(4.1f, 1.3f, 1f), rock, true).GetComponent<Renderer>().enabled = false;
            // Stepped ceiling colliders approximating the vault
            // with the skylight hole left open in
            // the centre slab; sky plug above it stops flight
            // escape but casts no shadow and renders nothing.
            foreach (float sx in new[] { -4.3f, 4.3f })
                Box(w, new Vector3(sx, 3.9f, 0f), new Vector3(1.6f, 1f, 10.6f), rockDark, true).GetComponent<Renderer>().enabled = false;
            foreach (float sz in new[] { -4.2f, 4.2f })
                Box(w, new Vector3(0f, 3.9f, sz), new Vector3(7.4f, 1f, 1.8f), rockDark, true).GetComponent<Renderer>().enabled = false;
            foreach (float sx in new[] { -3.1f, 3.1f })
                Box(w, new Vector3(sx, 4.45f, 0f), new Vector3(1.8f, 1f, 7f), rockDark, true).GetComponent<Renderer>().enabled = false;
            foreach (float sz in new[] { -3f, 3f })
                Box(w, new Vector3(0f, 4.45f, sz), new Vector3(4.6f, 1f, 1.2f), rockDark, true).GetComponent<Renderer>().enabled = false;
            Box(w, new Vector3(-2f, 4.95f, 0f), new Vector3(2.2f, 1f, 6f), rockDark, true).GetComponent<Renderer>().enabled = false;
            Box(w, new Vector3(1.85f, 4.95f, 0f), new Vector3(2.5f, 1f, 6f), rockDark, true).GetComponent<Renderer>().enabled = false;
            Box(w, new Vector3(-0.28f, 4.95f, -0.7f), new Vector3(1.4f, 1f, 4.6f), rockDark, true).GetComponent<Renderer>().enabled = false;
            Box(w, new Vector3(-0.28f, 4.95f, 3.35f), new Vector3(1.4f, 1f, 0.9f), rockDark, true).GetComponent<Renderer>().enabled = false;
            GameObject plug = Box(w, new Vector3(-0.28f, 5.35f, 2.24f),
                new Vector3(2.2f, 0.5f, 2.2f),
                Mat(new Color(0.78f, 0.87f, 1f), 1f, 0f, 1.7f), true);
            plug.GetComponent<Renderer>().enabled = false;
            plug.GetComponent<Renderer>().shadowCastingMode = ShadowCastingMode.Off;
            // Rim rocks dapple the sun pool edge.
            for (int i = 0; i < 26; i++)
            {
                float ang = i / 26f * Mathf.PI * 2f;
                Rock(w, new Vector3(
                    -0.28f + Mathf.Cos(ang) * Random.Range(0.75f, 0.95f),
                    Random.Range(4.6f, 4.9f),
                    2.24f + Mathf.Sin(ang) * Random.Range(0.65f, 0.85f)),
                    Random.Range(0.28f, 0.5f), i % 2 == 0 ? rockDark : rock,
                    0.62f, castShadow: true);
            }
            for (int i = 0; i < 8; i++)
            {
                float ang = i / 8f * Mathf.PI * 2f + 0.35f;
                Rock(w, new Vector3(
                    -0.28f + Mathf.Cos(ang) * Random.Range(1.2f, 1.45f), 5.05f,
                    2.24f + Mathf.Sin(ang) * Random.Range(1.05f, 1.3f)),
                    Random.Range(0.5f, 0.85f), rockDark, 0.65f, castShadow: true);
            }
            // Soft spot pool along the sun direction.
            var spotGo = new GameObject("SunSpot");
            spotGo.transform.SetParent(w, false);
            spotGo.transform.position = new Vector3(-0.28f, 4.7f, 2.24f);
            spotGo.transform.rotation = Quaternion.LookRotation(
                new Vector3(0.355f, -0.743f, -0.567f).normalized);
            var spot = spotGo.AddComponent<Light>();
            spot.type = LightType.Spot;
            spot.color = new Color(1f, 0.93f, 0.78f);
            spot.intensity = 1.35f;
            spot.range = 11f;
            spot.spotAngle = 46f;
            spot.shadows = LightShadows.None;
            _sunSpot = spot;
            BuildLightShaft(w);
            _shaftDust = MakeParticles(w, new Vector3(0.9f, 2.4f, 0.4f),
                new Color(1f, 0.94f, 0.80f, 0.72f), 0.07f, 9f, 0.06f, 140, 40f);
            // Bounce fills high in the vault.
            foreach (Vector3 p in new[]
            {
                new Vector3(-3f, 3.4f, -2f), new Vector3(3f, 3.4f, -2f),
                new Vector3(-2.6f, 3.4f, 2.6f), new Vector3(2.6f, 3.4f, 2.6f)
            })
                RegisterProcLight(PointLight(w, p,
                    new Color(1f, 0.88f, 0.74f), 0.45f, 13f),
                    0.03f, 26f);

            // The Blender-sculpted cave model (one mesh: shell,
            // tunnel, stalactites, columns, arch, ledges).
            BuildBlenderCave(w, rock, rockDark, floor, wetRock);

            // (Stalactites, stalagmites, columns, arch and
            // ledges are part of the Blender cave model.)
            // Empty cave (v0.1.20): everything below in this
            // block is skipped; only the bench spawns.
            if (InteriorPropsEnabled)
            {
            // Puddles: still, glossy water in the low spots.
            Material puddle = Mat(new Color(0.16f, 0.22f, 0.27f), 0.10f, 0.05f);
            foreach (Vector3 p in new[]
            {
                new Vector3(3.9f, 0.03f, 3.9f), new Vector3(-3.9f, 0.03f, -3.9f),
                new Vector3(4.1f, 0.03f, -0.4f)
            })
            {
                GameObject pool = Cylinder(w, p, 1.5f, 0.05f, puddle);
                pool.transform.localScale = new Vector3(
                    1.5f, 0.025f, 1.1f);
                pool.GetComponent<Renderer>().shadowCastingMode =
                    ShadowCastingMode.Off;
            }
            // Scree and rubble tucked against the walls only,
            // so the centre floor and walk paths stay clear.
            for (int i = 0; i < 32; i++)
            {
                float t = Random.Range(-4.6f, 4.6f);
                float edge = Random.Range(4.35f, 4.7f)
                    * (i % 2 == 0 ? 1f : -1f);
                Vector3 pos = i % 4 < 2
                    ? new Vector3(edge, 0.08f, t)
                    : new Vector3(t, 0.08f, edge);
                if (Mathf.Abs(pos.x) < 1.6f && pos.z < -4f) continue;
                Rock(w, pos, Random.Range(0.12f, 0.30f),
                    i % 2 == 0 ? rock : rockDark, 0.58f);
            }

            // Hanging work lamps on long cables from the vault.
            foreach (Vector3 p in new[]
            {
                new Vector3(2.8f, 2.85f, -3.2f), new Vector3(-3.2f, 2.85f, 1.6f),
                new Vector3(3.2f, 2.85f, 1.6f), new Vector3(0f, 2.95f, 3.6f)
            })
            {
                float cableTop = CaveCeilingY(p.x, p.z) - 0.2f;
                float cableLen = cableTop - (p.y + 0.3f);
                Cylinder(w, p + Vector3.up * (0.3f + cableLen * 0.5f),
                    0.025f, cableLen, Mat(new Color(0.1f, 0.1f, 0.1f), 0.8f));
                Cone(w, p + Vector3.up * 0.16f, 0.34f, 0.28f,
                    Mat(new Color(0.30f, 0.32f, 0.34f), 0.5f, 0.8f, 0f, "metal"),
                    pointDown: false);
                GameObject bulbGo = Sphere(w, p, 0.15f,
                    Mat(new Color(1f, 0.85f, 0.55f), 0.3f, 0f, 2.0f));
                AddLamp(LampKind.HangingLamp, p, Vector3.down,
                    bulbGo.GetComponent<Renderer>(),
                    2.6f, 0.85f, 10f, 78f);
            }

            // Workshop zone (north-west): bench, suit frame,
            // generator on the west wall.
            BuildForge();
            }
            // The one kept interior item: the workbench.
            BuildWorkbench(CaveBenchPos - Vector3.up, 0f);
            if (InteriorPropsEnabled)
            {
            BuildSuitFrame(new Vector3(-0.95f, 0f, -4.35f));
            BuildWorkshopFrame(w);
            PlaceModel(w, new Vector3(-4.45f, 0f, 1.6f),
                "machine_generator", 1.8f, 90f, spaceKit: true);
            _audio.MakeLoop("hum_loop", new Vector3(-4.45f, 1f, 1.6f), 0.35f, 8f);
            Sphere(w, new Vector3(-3.8f, 1.3f, 1.6f), 0.08f,
                Mat(new Color(0.45f, 0.95f, 0.75f), 0.3f, 0f, 2.4f))
                .GetComponent<Renderer>().shadowCastingMode =
                ShadowCastingMode.Off;
            RegisterProcLight(PointLight(w,
                new Vector3(-3.7f, 1.35f, 1.6f),
                new Color(0.55f, 0.95f, 0.80f), 0.7f, 8f),
                0.18f, 26f);
            // Crystal clusters in the corners and alcoves.
            PlaceModel(w, new Vector3(-4.65f, 0f, 4.65f), "rock_crystals", 1.3f, 40f, true);
            PlaceModel(w, new Vector3(4.65f, 0f, -4.65f), "rock_crystals", 1.3f, 137f, true);
            RegisterProcLight(PointLight(w,
                new Vector3(-4.4f, 0.9f, 4.4f),
                new Color(0.45f, 0.80f, 1f), 0.55f, 6f),
                0.10f, 24f);
            RegisterProcLight(PointLight(w,
                new Vector3(4.4f, 0.9f, -4.4f),
                new Color(0.45f, 0.80f, 1f), 0.5f, 6f),
                0.10f, 24f);
            // Wake alcove (south): cot on the platform, chest,
            // shelves along the south wall, storage crates.
            PlaceModel(w, new Vector3(-3.9f, 0f, 4.4f), "chest", 2.6f, 0f);
            Box(w, new Vector3(3.1f, 0.45f, 4.3f), new Vector3(2.4f, 0.18f, 1.2f),
                crate, true);
            PlaceModel(w, new Vector3(3.1f, 0.63f, 4.3f), "bedroll", 3.5f, 90f);
            // One shelf unit on the south wall, items in a neat
            // aligned grid (spawn at x=0 stays clear).
            foreach (float upright in new[] { -2.85f, -0.75f })
                Box(w, new Vector3(upright, 1.35f, 4.65f),
                    new Vector3(0.1f, 2.7f, 0.65f), crate, true);
            for (int shelf = 0; shelf < 3; shelf++)
            {
                float sy = 0.55f + shelf * 0.85f;
                Box(w, new Vector3(-1.8f, sy, 4.65f),
                    new Vector3(2.2f, 0.09f, 0.65f), crate, shelf == 0);
                for (int i = 0; i < 4; i++)
                    Box(w, new Vector3(-2.55f + i * 0.52f,
                        sy + 0.24f, 4.65f),
                        new Vector3(0.4f, 0.4f, 0.45f),
                        (i + shelf) % 2 == 0 ? crate : metal);
            }
            // Drums around the zones.
            foreach (Vector3 p in new[]
            {
                new Vector3(4.55f, 0f, 1.7f),
                new Vector3(4.55f, 0f, 2.6f)
            })
                PlaceModel(w, p, "barrel", 3.6f, 0f, true);

            // Stacked green crates + inert storage props
            // (reference dressing, east storage side).
            Material greenCrate = Mat(new Color(0.36f, 0.45f, 0.30f),
                0.85f, 0f, 0f, "wood");
            BuildStarkCrates(w, greenCrate);
            BuildFilmCaveDressing(w);
            }

            // Warning lamp above the tunnel mouth (door itself
            // was removed in v0.1.12; passage stays open).
            Box(w, new Vector3(0f, 4.16f, -4.52f), new Vector3(0.55f, 0.3f, 0.24f),
                Mat(new Color(0.16f, 0.16f, 0.18f), 0.6f, 0.6f));
            Sphere(w, new Vector3(0f, 4.16f, -4.32f), 0.10f,
                Mat(new Color(1f, 0.25f, 0.15f), 0.3f, 0f, 2.2f))
                .GetComponent<Renderer>().shadowCastingMode =
                ShadowCastingMode.Off;
            _doorAlarmLight = PointLight(w, new Vector3(0f, 4.0f, -4.1f),
                new Color(1f, 0.3f, 0.18f), 0f, 10f);

            BuildWallLights(w);
            BuildCaveAtmosphere(w);
        }

        // --------------------------------------- Blender cave (v0.1.16)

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

        /// <summary>Vaulted ceiling height of the Blender cave
        /// model (matches Tools/blender_cave.py ceiling_y):
        /// ~15.5 m centre, ~10.8 m at side walls. Used for lamp
        /// cable lengths so cables meet the vault.</summary>
        private static float CaveCeilingY(float x, float z)
        {
            float fx = Mathf.Clamp01(1f - (x / 5f) * (x / 5f));
            float fz = 1f - 0.35f * Mathf.Clamp01((z / 5f) * (z / 5f));
            float y = 3.46f + 1.50f * Mathf.Pow(fx, 0.7f) * fz;
            float dx = Mathf.Max(0f, Mathf.Max(-0.91f - x, x - 0.34f));
            float dz = Mathf.Max(0f, Mathf.Max(1.58f - z, z - 2.89f));
            float crackFade = Mathf.SmoothStep(0f, 1f,
                Mathf.Clamp01(Mathf.Sqrt(dx * dx + dz * dz) / 2f));
            float edgeFade = Mathf.SmoothStep(0f, 1f,
                Mathf.Clamp01(Mathf.Min(5f - Mathf.Abs(x),
                    5f - Mathf.Abs(z)) / 0.66f));
            y -= CaveNoise(x, z, 71.7f) * 0.18f
                * crackFade * (0.25f + 0.75f * edgeFade);
            return y;
        }

        /// <summary>Loads the Blender-sculpted cave (v0.1.16,
        /// Tools/blender_cave.py): ONE faceted low-poly model —
        /// chamber shell, wet band, vault + skylight, floor,
        /// tunnel, stalactites/stalagmites, columns, tunnel-mouth
        /// arch and ledges/ramps merged into a single mesh with
        /// rock/rockDark/wetRock/floor submeshes and flat
        /// normals. Same anchors as v0.1.15, so quest, props,
        /// lighting and the sun shaft line up unchanged. One
        /// GameObject, MeshRenderer (TwoSided shadows so the sun
        /// only enters through the skylight), MeshCollider as
        /// primary collision; invisible bound boxes stay as the
        /// flight safety net. Falls back to a warning + bound
        /// boxes only if the model file is missing.</summary>
        private void BuildBlenderCave(Transform w, Material rock,
            Material rockDark, Material floor, Material wetRock)
        {
            string[] matNames;
            System.Collections.Generic.Dictionary<string, Color> cols;
            Mesh mesh = ObjModelLoader.LoadMesh("cave",
                out matNames, out cols);
            if (mesh == null)
            {
                Debug.LogError("CaveModel: cave.obj.txt missing, "
                    + "cave shell not built");
                return;
            }
            var byName = new System.Collections.Generic
                .Dictionary<string, Material>
            {
                { "rock", rock }, { "rockDark", rockDark },
                { "wetRock", wetRock }, { "floor", floor }
            };
            var mats = new Material[matNames.Length];
            for (int i = 0; i < matNames.Length; i++)
            {
                Material m;
                mats[i] = byName.TryGetValue(matNames[i], out m)
                    ? m : rock;
            }
            var go = new GameObject("CaveModel");
            go.transform.SetParent(w, false);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = go.AddComponent<MeshRenderer>();
            renderer.sharedMaterials = mats;
            renderer.shadowCastingMode =
                ShadowCastingMode.TwoSided;
            renderer.receiveShadows = true;
            var collider = go.AddComponent<MeshCollider>();
            collider.sharedMesh = mesh;
            int triCount = 0;
            for (int sub = 0; sub < mesh.subMeshCount; sub++)
                triCount += (int)mesh.GetIndexCount(sub) / 3;
            Debug.Log("CaveModel (Blender): " + mesh.vertexCount
                + " verts, " + triCount + " tris, "
                + mesh.subMeshCount + " submeshes");
        }

        /// <summary>Wooden beam frame over the workshop
        /// (reference dressing): four posts, side + cross beams,
        /// two hanging cone lamps with warm light pooling on the
        /// bench/suit frame. Posts stand clear of the bench
        /// (-2.9,-4.15) and suit frame (-0.95,-4.35) anchors.</summary>
        private void BuildWorkshopFrame(Transform w)
        {
            Material beam = Mat(new Color(0.42f, 0.29f, 0.17f),
                0.85f, 0f, 0f, "wood");
            Material shade = Mat(new Color(0.16f, 0.20f, 0.24f),
                0.5f, 0.6f, 0f, "metal");
            foreach (float px in new[] { -4.7f, -0.7f })
            foreach (float pz in new[] { -4.7f, -1.0f })
                Box(w, new Vector3(px, 1.45f, pz),
                    new Vector3(0.26f, 2.9f, 0.26f), beam, true);
            foreach (float pz in new[] { -4.7f, -1.0f })
                Box(w, new Vector3(-2.7f, 3.0f, pz),
                    new Vector3(4.2f, 0.28f, 0.32f), beam, true);
            foreach (float px in new[] { -4.7f, -2.7f, -0.7f })
                Box(w, new Vector3(px, 3.22f, -2.85f),
                    new Vector3(0.28f, 0.24f, 3.9f), beam, true);
            foreach (float lx in new[] { -3.7f, -1.7f })
            {
                Cylinder(w, new Vector3(lx, 2.85f, -2.85f), 0.02f,
                    0.7f, Mat(new Color(0.1f, 0.1f, 0.1f), 0.8f));
                Cone(w, new Vector3(lx, 2.48f, -2.85f), 0.42f,
                    0.36f, shade, pointDown: false);
                GameObject frameBulb = Sphere(w,
                    new Vector3(lx, 2.34f, -2.85f), 0.13f,
                    Mat(new Color(1f, 0.85f, 0.55f), 0.3f, 0f, 2.2f));
                AddLamp(LampKind.HangingLamp,
                    new Vector3(lx, 2.34f, -2.85f), Vector3.down,
                    frameBulb.GetComponent<Renderer>(),
                    2.4f, 0.8f, 8.5f, 82f);
            }
        }

        /// <summary>Stacked military crates stencilled
        /// "STARK INDUSTRIES" (fan homage text, Tucker request
        /// v0.1.18): olive/grey crates in the east storage corner
        /// plus one open crate with scrap by the workshop. The
        /// stencil is a procedural texture with a tiny 5x7
        /// bitmap font drawn in code — no image assets.</summary>
        private void BuildStarkCrates(Transform w, Material greenCrate)
        {
            Material stark = new Material(Shader.Find("Standard"))
            {
                mainTexture = StarkCrateTexture()
            };
            stark.SetFloat("_Metallic", 0.15f);
            stark.SetFloat("_Glossiness", 0.25f);
            Material grey = Mat(new Color(0.42f, 0.44f, 0.42f),
                0.7f, 0.35f, 0f, "metal");
            // East storage: one neat aligned stack + grey crate
            // in a row along the east wall.
            Box(w, new Vector3(4.25f, 0.55f, -2.2f),
                new Vector3(1.5f, 1.1f, 1.1f), stark, true,
                new Vector3(0f, -90f, 0f));
            Box(w, new Vector3(4.25f, 1.5f, -2.2f),
                new Vector3(1.3f, 0.8f, 1.0f), stark, true,
                new Vector3(0f, -90f, 0f));
            Box(w, new Vector3(4.3f, 0.4f, -0.85f),
                new Vector3(1.1f, 0.8f, 0.95f), grey, true,
                new Vector3(0f, -90f, 0f));
            // Open crate with scrap by the workshop (west wall,
            // clear of the forge footprint).
            Box(w, new Vector3(-4.4f, 0.3f, 0.1f),
                new Vector3(1.05f, 0.6f, 0.9f), stark, true,
                new Vector3(0f, 90f, 0f));
            Box(w, new Vector3(-4.78f, 0.45f, 0.1f),
                new Vector3(0.08f, 0.9f, 0.92f), greenCrate, false,
                new Vector3(0f, 0f, 18f));
            for (int i = 0; i < 4; i++)
                Box(w, new Vector3(-4.4f, 0.62f + i * 0.07f, 0.1f),
                    new Vector3(0.42f, 0.07f, 0.3f),
                    Mat(new Color(0.55f, 0.52f, 0.48f), 0.6f, 0.82f,
                        0f, "suit"),
                    false,
                    new Vector3(0f, i * 12f, 0f));
        }


        /// <summary>Film-cave dressing (v0.1.23, Tucker: "THE
        /// CAVE FROM IRON MAN 1" — original homage, no Marvel
        /// assets): cable runs to the hanging lamps, welding
        /// tanks, red tool chest, leaning armour plates,
        /// blueprints, stool, floor cable coils, battery unit,
        /// cot lantern, chains over the suit frame and a tripod
        /// work light. Everything hugs walls/zones; centre and
        /// spawn -> workshop -> tunnel paths stay clear, and
        /// nothing here blocks the tunnel bore.</summary>
        private void BuildFilmCaveDressing(Transform w)
        {
            Material cable = Mat(new Color(0.08f, 0.08f, 0.09f),
                0.85f);
            Material steel = Mat(new Color(0.46f, 0.47f, 0.50f),
                0.5f, 0.85f, 0f, "suit");
            Material darkSteel = Mat(new Color(0.28f, 0.29f, 0.31f),
                0.55f, 0.8f, 0f, "metal");
            Material paper = Mat(new Color(0.82f, 0.86f, 0.90f),
                0.9f);
            Material blueprint = Mat(new Color(0.16f, 0.34f, 0.58f),
                0.85f);
            // Overhead cable runs feeding the hanging lamps.
            Cylinder(w, new Vector3(-2.7f, 3.38f, -2.85f), 0.025f,
                4.4f, cable, new Vector3(0f, 0f, 90f));
            Cylinder(w, new Vector3(0f, 3.45f, 1.6f), 0.025f,
                9.2f, cable, new Vector3(0f, 0f, 90f));
            Cylinder(w, new Vector3(2.8f, 3.4f, -0.8f), 0.025f,
                4.8f, cable, new Vector3(90f, 0f, 0f));
            Cylinder(w, new Vector3(-4.55f, 2.6f, -0.2f), 0.03f,
                4.6f, cable, new Vector3(90f, 0f, 0f));
            // Chains + hooks over the suit-assembly frame.
            foreach (float cx in new[] { -1.55f, -0.35f })
            {
                Cylinder(w, new Vector3(cx, 3.05f, -4.35f), 0.022f,
                    1.1f, darkSteel);
                Torus(w, new Vector3(cx, 2.45f, -4.35f), 0.09f,
                    0.025f, darkSteel);
            }
            // Welding gas tanks against the west wall.
            foreach (var (tz, col) in new[]
            {
                (-0.55f, new Color(0.20f, 0.45f, 0.48f)),
                (-0.08f, new Color(0.52f, 0.30f, 0.18f))
            })
            {
                Cylinder(w, new Vector3(-4.62f, 0.68f, tz), 0.21f,
                    1.36f, Mat(col, 0.5f, 0.7f, 0f, "metal"),
                    collider: true);
                Sphere(w, new Vector3(-4.62f, 1.38f, tz), 0.21f,
                    Mat(col, 0.5f, 0.7f, 0f, "metal"),
                    new Vector3(1f, 0.55f, 1f));
                Cylinder(w, new Vector3(-4.62f, 1.56f, tz), 0.06f,
                    0.16f, darkSteel);
            }
            // Red rolling tool chest, south-west wall.
            Material chestRed = Mat(new Color(0.55f, 0.14f, 0.12f),
                0.55f, 0.5f, 0f, "metal");
            Box(w, new Vector3(-4.55f, 0.58f, 3.15f),
                new Vector3(0.72f, 1.16f, 1.15f), chestRed, true);
            for (int i = 0; i < 4; i++)
                Box(w, new Vector3(-4.17f, 0.28f + i * 0.27f, 3.15f),
                    new Vector3(0.04f, 0.05f, 0.95f), darkSteel);
            Box(w, new Vector3(-4.55f, 1.22f, 3.15f),
                new Vector3(0.8f, 0.08f, 1.22f), darkSteel);
            // Armour plates leaning on the north wall + sheets
            // on the bench; blueprints pinned by the bench.
            foreach (float px in new[] { -4.25f, -3.78f })
                Box(w, new Vector3(px, 0.48f, -4.66f),
                    new Vector3(0.42f, 0.96f, 0.06f), steel, false,
                    new Vector3(-12f, 0f, 0f));
            Box(w, new Vector3(-3.45f, 1.12f, -3.95f),
                new Vector3(0.7f, 0.05f, 0.5f), steel, false,
                new Vector3(0f, 14f, 0f));
            Box(w, new Vector3(-2.35f, 1.11f, -4.35f),
                new Vector3(0.62f, 0.02f, 0.45f), blueprint, false,
                new Vector3(0f, -9f, 0f));
            Box(w, new Vector3(-1.95f, 1.11f, -3.9f),
                new Vector3(0.5f, 0.02f, 0.38f), paper, false,
                new Vector3(0f, 22f, 0f));
            Box(w, new Vector3(-3.3f, 2.05f, -4.82f),
                new Vector3(0.85f, 0.62f, 0.03f), blueprint);
            Box(w, new Vector3(-2.35f, 2.0f, -4.82f),
                new Vector3(0.62f, 0.5f, 0.03f), paper);
            // Workshop stool in front of the bench.
            Cylinder(w, new Vector3(-2.9f, 0.62f, -3.05f), 0.34f,
                0.09f, Mat(new Color(0.42f, 0.29f, 0.17f),
                    0.85f, 0f, 0f, "wood"), collider: true);
            Cylinder(w, new Vector3(-2.9f, 0.3f, -3.05f), 0.06f,
                0.6f, darkSteel);
            Cylinder(w, new Vector3(-2.9f, 0.04f, -3.05f), 0.3f,
                0.07f, darkSteel);
            // Floor cable coils: generator, bench, forge.
            foreach (var (cp, cr) in new[]
            {
                (new Vector3(-3.85f, 0.07f, 1.6f), 0.46f),
                (new Vector3(-2.05f, 0.07f, -3.25f), 0.36f),
                (new Vector3(-3.15f, 0.07f, -0.85f), 0.4f)
            })
            {
                Torus(w, cp, cr, 0.045f, cable);
                Torus(w, cp + Vector3.up * 0.09f, cr * 0.82f,
                    0.045f, cable);
            }
            // Battery / power unit beside the generator.
            Box(w, new Vector3(-4.5f, 0.32f, 2.55f),
                new Vector3(0.75f, 0.64f, 0.95f), darkSteel, true);
            foreach (float bz in new[] { 2.32f, 2.78f })
                Sphere(w, new Vector3(-4.5f, 0.72f, bz), 0.07f,
                    Mat(new Color(0.65f, 0.92f, 1f), 0.25f, 0f,
                        2.2f));
            // Cot side table + warm lantern.
            Box(w, new Vector3(1.72f, 0.55f, 4.45f),
                new Vector3(0.65f, 0.08f, 0.65f),
                Mat(new Color(0.42f, 0.29f, 0.17f), 0.85f, 0f, 0f,
                    "wood"), true);
            foreach (float lx in new[] { 1.48f, 1.96f })
            foreach (float lz in new[] { 4.21f, 4.69f })
                Box(w, new Vector3(lx, 0.27f, lz),
                    new Vector3(0.08f, 0.55f, 0.08f), darkSteel);
            Cylinder(w, new Vector3(1.72f, 0.78f, 4.45f), 0.13f,
                0.34f, Mat(new Color(1f, 0.72f, 0.38f), 0.3f, 0f,
                    2.4f));
            Cone(w, new Vector3(1.72f, 1.02f, 4.45f), 0.18f, 0.14f,
                darkSteel, pointDown: false);
            RegisterProcLight(PointLight(w,
                new Vector3(1.72f, 0.85f, 4.45f),
                new Color(1f, 0.74f, 0.42f), 0.85f, 6f),
                0.10f, 20f);
            // Tripod work light aimed at the suit frame.
            foreach (float legAng in new[] { 0f, 120f, 240f })
            {
                float rad = legAng * Mathf.Deg2Rad;
                Cylinder(w, new Vector3(
                        -0.15f + Mathf.Cos(rad) * 0.28f, 0.55f,
                        -3.35f + Mathf.Sin(rad) * 0.28f),
                    0.03f, 1.25f, darkSteel,
                    new Vector3(Mathf.Sin(rad) * 24f, 0f,
                        -Mathf.Cos(rad) * 24f));
            }
            Cylinder(w, new Vector3(-0.15f, 1.35f, -3.35f), 0.04f,
                0.7f, darkSteel);
            Box(w, new Vector3(-0.15f, 1.78f, -3.42f),
                new Vector3(0.52f, 0.36f, 0.14f), darkSteel, false,
                new Vector3(-14f, 0f, 0f));
            GameObject workBulb = Box(w,
                new Vector3(-0.15f, 1.78f, -3.52f),
                new Vector3(0.44f, 0.28f, 0.04f),
                Mat(new Color(1f, 0.86f, 0.58f), 0.3f, 0f, 2.6f),
                false, new Vector3(-14f, 0f, 0f));
            AddLamp(LampKind.HangingLamp,
                new Vector3(-0.15f, 1.78f, -3.55f),
                new Vector3(-0.25f, -0.35f, -1f),
                workBulb.GetComponent<Renderer>(),
                2.5f, 0.8f, 9f, 72f);
            // Metal sheets leaning on the east storage wall.
            foreach (float sz in new[] { 3.55f, 4.05f })
                Box(w, new Vector3(4.72f, 0.62f, sz),
                    new Vector3(0.06f, 1.25f, 0.45f), steel, false,
                    new Vector3(0f, 0f, 12f));
        }

        private Texture2D StarkCrateTexture()
        {
            const int W = 512, H = 256;
            var tex = new Texture2D(W, H, TextureFormat.RGB24, true)
            {
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Trilinear,
                anisoLevel = 4,
                name = "stark_crate"
            };
            var olive = new Color(0.34f, 0.38f, 0.27f);
            var dark = new Color(0.24f, 0.27f, 0.19f);
            var stencil = new Color(0.88f, 0.86f, 0.78f);
            var px = new Color[W * H];
            for (int y = 0; y < H; y++)
            for (int x = 0; x < W; x++)
            {
                float n = Mathf.PerlinNoise(x * 0.045f, y * 0.045f);
                Color c = Color.Lerp(dark, olive, 0.35f + n * 0.65f);
                bool border = x < 14 || x >= W - 14
                    || y < 14 || y >= H - 14
                    || (x >= 22 && x < 30) || (x >= W - 30 && x < W - 22)
                    || (y >= 22 && y < 30) || (y >= H - 30 && y < H - 22);
                if (border) c = dark;
                px[y * W + x] = c;
            }
            // 5x7 stencil font, rows top-to-bottom.
            var glyphs = new Dictionary<char, string[]>
            {
                { 'S', new[] { ".###.", "#....", "#....", ".###.", "....#", "....#", ".###." } },
                { 'T', new[] { "#####", "..#..", "..#..", "..#..", "..#..", "..#..", "..#.." } },
                { 'A', new[] { ".###.", "#...#", "#...#", "#####", "#...#", "#...#", "#...#" } },
                { 'R', new[] { "####.", "#...#", "#...#", "####.", "#.#..", "#..#.", "#...#" } },
                { 'K', new[] { "#...#", "#..#.", "#.#..", "##...", "#.#..", "#..#.", "#...#" } },
                { 'I', new[] { "#####", "..#..", "..#..", "..#..", "..#..", "..#..", "#####" } },
                { 'N', new[] { "#...#", "##..#", "#.#.#", "#..##", "#...#", "#...#", "#...#" } },
                { 'D', new[] { "####.", "#...#", "#...#", "#...#", "#...#", "#...#", "####." } },
                { 'U', new[] { "#...#", "#...#", "#...#", "#...#", "#...#", "#...#", ".###." } },
                { 'E', new[] { "#####", "#....", "#....", "####.", "#....", "#....", "#####" } },
                { 'M', new[] { "#...#", "##.##", "#.#.#", "#.#.#", "#...#", "#...#", "#...#" } },
                { 'P', new[] { "####.", "#...#", "#...#", "####.", "#....", "#....", "#...." } },
                { '1', new[] { "..#..", ".##..", "..#..", "..#..", "..#..", "..#..", "#####" } },
                { '-', new[] { ".....", ".....", ".....", "#####", ".....", ".....", "....." } },
                { ' ', new[] { ".....", ".....", ".....", ".....", ".....", ".....", "....." } },
            };
            void DrawText(string text, int cx, int cy, int scale)
            {
                int tw = text.Length * 6 * scale - scale;
                int x0 = cx - tw / 2, y0 = cy - 7 * scale / 2;
                for (int i = 0; i < text.Length; i++)
                {
                    string[] g;
                    if (!glyphs.TryGetValue(text[i], out g)) continue;
                    for (int r = 0; r < 7; r++)
                    for (int c = 0; c < 5; c++)
                    {
                        if (g[r][c] != '#') continue;
                        // stencil bridge gap through each glyph
                        if (r == 3 && c == 2) continue;
                        for (int dy = 0; dy < scale; dy++)
                        for (int dx = 0; dx < scale; dx++)
                        {
                            int x = x0 + (i * 6 + c) * scale + dx;
                            int y = y0 + (6 - r) * scale + dy;
                            if (x >= 0 && x < W && y >= 0 && y < H)
                                px[y * W + x] = stencil;
                        }
                    }
                }
            }
            DrawText("STARK", W / 2, H - 78, 7);
            DrawText("INDUSTRIES", W / 2, H - 140, 5);
            DrawText("MK-1 PARTS", W / 2, 52, 3);
            tex.SetPixels(px);
            tex.Apply();
            return tex;
        }

        /// <summary>Cave + tunnel wall sconces. Fixtures are
        /// dark metal backplate + arm + cone shade + emissive
        /// bulb; all lighting comes from the brand-new lamp
        /// system (LampLighting.cs, v0.1.22): spot pool aimed
        /// into the room and down, point spill, glow sprite,
        /// volumetric cone and floor pool per sconce, nearest
        /// lamps budgeted per F2 tier. Spots in the tunnel
        /// (z &lt; -5) register as TunnelLamp so the alarm
        /// override turns them red; cave spots are CaveSconce.
        /// Order is round-robin by wall so nearest-lamp culling
        /// still covers every side. No colliders.</summary>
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
                (new Vector3(-3.4f, 2.3f, -4.72f), Vector3.forward),
                (new Vector3(4.72f, 2.3f, 1.2f), Vector3.left),
                (new Vector3(-3f, 2.3f, 4.72f), Vector3.back),
                (new Vector3(-4.72f, 2.3f, 0.6f), Vector3.right),
                (new Vector3(3.4f, 2.3f, -4.72f), Vector3.forward),
                (new Vector3(4.72f, 2.3f, -2.6f), Vector3.left),
                (new Vector3(3f, 2.3f, 4.72f), Vector3.back),
                // Tunnel walls: lamps guiding out to daylight.
                (new Vector3(-1.95f, 2.3f, -7f), Vector3.right),
                (new Vector3(1.95f, 2.3f, -9f), Vector3.left),
                (new Vector3(-1.95f, 2.3f, -11f), Vector3.right),
                (new Vector3(1.95f, 2.3f, -12.4f), Vector3.left),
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
                GameObject bulbGo = Sphere(t,
                    new Vector3(0f, 0.09f, 0.52f), 0.11f, bulb);
                Cylinder(t, new Vector3(0f, -0.05f, 0.52f),
                    0.035f, 0.12f, housing);
                foreach (Renderer r in
                    sconce.GetComponentsInChildren<Renderer>())
                    r.shadowCastingMode = ShadowCastingMode.Off;
                bool tunnel = pos.z < -5f;
                Vector3 bulbWorld = pos + inward * 0.52f
                    + Vector3.up * 0.09f;
                Vector3 aim = inward * 0.55f + Vector3.down
                    + (tunnel ? Vector3.back * 0.22f : Vector3.zero);
                AddLamp(tunnel ? LampKind.TunnelLamp
                        : LampKind.CaveSconce,
                    bulbWorld, aim,
                    bulbGo.GetComponent<Renderer>(),
                    tunnel ? 2.5f : 2.7f, 0.9f, 9f, 84f);
            }
        }

        private void BuildForge()
        {
            Transform w = _world;
            Material stone = Mat(new Color(0.62f, 0.34f, 0.24f), 0.95f, 0f, 0f, "rock");
            Material metal = Mat(new Color(0.36f, 0.37f, 0.40f), 0.5f, 0.85f, 0f, "metal");
            // Forge body on the west wall (x -4.1, z -1.9)
            // with hood + chimney reaching into the vault.
            Box(w, new Vector3(-4.1f, 0.75f, -1.9f), new Vector3(1.6f, 1.5f, 2.4f),
                stone, true);
            Box(w, new Vector3(-3.85f, 1.15f, -1.9f), new Vector3(1.1f, 0.7f, 1.8f),
                Mat(new Color(0.12f, 0.10f, 0.09f), 1f));
            // Brick courses on the forge front (reference).
            Material mortar = Mat(new Color(0.48f, 0.40f, 0.34f), 1f);
            for (int course = 0; course < 5; course++)
                Box(w, new Vector3(-3.28f, 0.22f + course * 0.3f, -1.9f),
                    new Vector3(0.06f, 0.05f, 2.42f), mortar);
            for (int joint = 0; joint < 6; joint++)
                Box(w, new Vector3(-3.28f, 0.75f,
                        -3.0f + joint * 0.44f),
                    new Vector3(0.06f, 1.5f, 0.05f), mortar);
            Cone(w, new Vector3(-4.1f, 2.3f, -1.9f), 1.2f, 1.6f, metal,
                pointDown: false);
            Cylinder(w, new Vector3(-4.1f, 3.35f, -1.9f), 0.30f, 1.7f, metal);
            // Glowing coals + fire particles + light + loop.
            for (int i = 0; i < 9; i++)
                Sphere(w, new Vector3(-3.85f + Random.Range(-0.3f, 0.3f),
                    1.35f + Random.Range(0f, 0.18f),
                    -1.9f + Random.Range(-0.65f, 0.65f)),
                    Random.Range(0.13f, 0.22f),
                    Mat(new Color(1f, 0.45f, 0.12f), 0.6f, 0f, 2.0f));
            // CPU fire (kept as the fallback if compute is
            // unavailable) + GPU fire (v0.1.9). The CPU systems
            // are only switched off once the GPU sim is up.
            ParticleSystem cpuFlames = MakeParticles(w,
                new Vector3(-3.85f, 1.6f, -1.9f),
                new Color(1f, 0.6f, 0.2f, 0.8f), 0.18f, 0.8f, 1.4f, 90, 22f);
            ParticleSystem cpuSparks = MakeParticles(w,
                new Vector3(-3.85f, 1.7f, -1.9f),
                new Color(1f, 0.8f, 0.35f, 0.9f), 0.05f, 1.6f, 1.8f, 50, 18f);
            // GPU forge fire is particles too (v0.1.22).
            if (ParticlesEnabled)
            {
            var gpuFireGo = new GameObject("GpuForgeFire");
            gpuFireGo.transform.SetParent(w, false);
            _gpuFire = gpuFireGo.AddComponent<GpuForgeFire>();
            if (_gpuFire.Initialize(
                    new Vector3(-3.85f, 1.5f, -1.9f),
                    new Vector3(0.34f, 0f, 0.62f))) // v0.1.11: tighter spawn, flame column reads
            {
                if (cpuFlames != null) cpuFlames.Stop(true,
                    ParticleSystemStopBehavior.StopEmittingAndClear);
                if (cpuSparks != null) cpuSparks.Stop(true,
                    ParticleSystemStopBehavior.StopEmittingAndClear);
                if (cpuFlames != null)
                    cpuFlames.gameObject.SetActive(false);
                if (cpuSparks != null)
                    cpuSparks.gameObject.SetActive(false);
            }
            }
            _forgeLight = PointLight(w, new Vector3(-3.0f, 1.9f, -1.9f),
                new Color(1f, 0.62f, 0.30f), 2.1f, 8f);
            _audio.MakeLoop("forge_loop", new Vector3(-3.7f, 1.5f, -1.9f), 0.5f, 8f);
            // Anvil.
            Box(w, new Vector3(-2.75f, 0.45f, -1.9f), new Vector3(0.5f, 0.9f, 0.5f),
                Mat(new Color(0.40f, 0.32f, 0.22f), 0.9f, 0f, 0f, "wood"), true);
            Box(w, new Vector3(-2.75f, 1.02f, -1.9f), new Vector3(1.15f, 0.24f, 0.42f),
                metal);
            Cone(w, new Vector3(-3.4f, 1.02f, -1.9f), 0.2f, 0.55f, metal,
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
            Box(b, new Vector3(0f, 1f, 0f), new Vector3(2.6f, 0.16f, 1.3f), top, true);
            foreach (float sx in new[] { -1.15f, 1.15f })
            foreach (float sz in new[] { -0.5f, 0.5f })
                Box(b, new Vector3(sx, 0.5f, sz), new Vector3(0.14f, 1f, 0.14f),
                    legs, true);
            // Monitor with glowing schematic, computer screen model, hammer.
            Box(b, new Vector3(-0.75f, 1.62f, -0.32f), new Vector3(1.05f, 0.68f, 0.07f),
                legs, false, new Vector3(-6f, 0f, 0f));
            Box(b, new Vector3(-0.75f, 1.62f, -0.27f), new Vector3(0.92f, 0.55f, 0.03f),
                Mat(new Color(0.12f, 0.52f, 0.78f), 0.25f, 0f, 2f),
                false, new Vector3(-6f, 0f, 0f));
            PlaceModel(b, new Vector3(0.85f, 1.08f, -0.36f),
                "desk_computerScreen", 1.05f, 0f, spaceKit: true, castShadow: false);
            GameObject hammer = PlaceModel(b, new Vector3(0.35f, 1.13f, 0.4f),
                "tool-hammer", 2.4f, 0f, castShadow: false);
            hammer.transform.rotation = Quaternion.Euler(0f, 0f, 90f);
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
            // Particles removed (v0.1.22): spawn nothing.
            if (!ParticlesEnabled) return null;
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
            // Dust motes + haze sheets removed (v0.1.22).
            if (!ParticlesEnabled) return;
            _caveDust = MakeDust(w, new Vector3(0f, 2.2f, 0f),
                new Vector3(9.4f, 3.6f, 9.4f), 200,
                new Color(1f, 0.90f, 0.75f, 0.18f));
            _tunnelDust = MakeDust(w, new Vector3(0f, 1.9f, -8.8f),
                new Vector3(3.6f, 3.4f, 8.2f), 90,
                new Color(1f, 0.88f, 0.72f, 0.16f));
            Material haze = HazeMat();
            foreach (Vector3 hp in new[]
            {
                new Vector3(0f, 2.0f, -3.4f),
                new Vector3(-1f, 2.1f, -0.8f),
                new Vector3(1f, 2.0f, 1.8f),
                new Vector3(0f, 2.1f, 4f),
                new Vector3(0f, 1.9f, -7.5f),
                new Vector3(0f, 1.9f, -11f)
            })
            {
                bool tunnel = hp.z < -5f;
                GameObject sheet = Box(w, hp,
                    new Vector3(tunnel ? 3.9f : 9.6f, tunnel ? 3.6f : 2.9f, 0.05f),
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
            // Reference palette: warm tan/brown faceted rock,
            // darker grey edges. No noise texture on the cave
            // mats — flat colour + flat normals = low-poly facets.
            Material rock = Mat(new Color(0.27f, 0.23f, 0.19f), 1f);
            Material rockDark = Mat(new Color(0.16f, 0.15f, 0.14f), 1f);
            Material wetRock = Mat(new Color(0.19f, 0.16f, 0.13f), 0.38f);
            Material floor = Mat(new Color(0.25f, 0.21f, 0.17f), 1f);
            Material crate = Mat(new Color(0.55f, 0.44f, 0.30f), 0.85f, 0f, 0f, "wood");

            // Tunnel z -4.6..-12.9: Blender arched tube, bore
            // 4.0 wide (x +-2.0) x 3.8 tall, flat floor.
            // Invisible safety bounds sit just OUTSIDE the bore
            // (sides inner x +-2.05, ceiling underside 3.85) so
            // the MeshCollider tube is the real collision and
            // nothing invisible narrows the passage (v0.1.21).
            Box(w, new Vector3(0f, -0.5f, -8.75f), new Vector3(4.9f, 1f, 8.5f), floor, true).GetComponent<Renderer>().enabled = false;
            Box(w, new Vector3(0f, 4.35f, -8.75f), new Vector3(4.9f, 1f, 8.5f), rockDark, true).GetComponent<Renderer>().enabled = false;
            Box(w, new Vector3(-2.45f, 1.9f, -8.75f), new Vector3(0.8f, 4.6f, 8.5f), rock, true).GetComponent<Renderer>().enabled = false;
            Box(w, new Vector3(2.45f, 1.9f, -8.75f), new Vector3(0.8f, 4.6f, 8.5f), rock, true).GetComponent<Renderer>().enabled = false;
            // Outside ledge bounds (daylight exit vista + pad,
            // no open world): floor, flared sides, end, sky plug.
            Box(w, new Vector3(0f, -0.5f, -14.5f), new Vector3(5.6f, 1f, 4.2f), floor, true).GetComponent<Renderer>().enabled = false;
            Box(w, new Vector3(-2.85f, 2.2f, -14.5f), new Vector3(0.8f, 5.4f, 4.2f), rock, true).GetComponent<Renderer>().enabled = false;
            Box(w, new Vector3(2.85f, 2.2f, -14.5f), new Vector3(0.8f, 5.4f, 4.2f), rock, true).GetComponent<Renderer>().enabled = false;
            Box(w, new Vector3(0f, 2.2f, -16.55f), new Vector3(6.4f, 5.4f, 0.8f), rock, true).GetComponent<Renderer>().enabled = false;
            Box(w, new Vector3(0f, 5.7f, -14.5f), new Vector3(6.4f, 0.8f, 4.2f), rockDark, true).GetComponent<Renderer>().enabled = false;

            // Tunnel shell is part of the Blender cave model.
            // Wall lamps alternating sides (v0.1.21): fixtures
            // hug the tube walls (x +-1.9), no colliders, bore
            // centre stays completely clear.
            foreach (var (side, z) in new[]
            {
                (-1f, -6.3f), (1f, -8.3f), (-1f, -10.3f), (1f, -12.1f)
            })
            {
                Box(w, new Vector3(side * 1.94f, 2.62f, z),
                    new Vector3(0.12f, 0.4f, 0.3f),
                    Mat(new Color(0.16f, 0.16f, 0.18f), 0.55f, 0.7f, 0f, "metal"));
                Cone(w, new Vector3(side * 1.74f, 2.78f, z), 0.26f, 0.24f,
                    Mat(new Color(0.30f, 0.32f, 0.34f), 0.5f, 0.8f, 0f, "metal"),
                    pointDown: false);
                GameObject tunnelBulb = Sphere(w,
                    new Vector3(side * 1.74f, 2.62f, z), 0.13f,
                    Mat(new Color(1f, 0.8f, 0.5f), 0.3f, 0f, 2.4f));
                // Aim across/down and slightly toward the exit
                // so pools step the player out of the tunnel.
                AddLamp(LampKind.TunnelLamp,
                    new Vector3(side * 1.74f, 2.62f, z),
                    new Vector3(-side * 0.55f, -1f, -0.30f),
                    tunnelBulb.GetComponent<Renderer>(),
                    2.6f, 0.9f, 9f, 86f);
            }
            // v0.1.23: no crates in the tunnel — the 4 m bore
            // stays completely clear cave -> daylight pad.

            // Escape pad on the outside ledge (z=-14.6).
            // No primitive collider here: Unity's cylinder
            // CapsuleCollider ignores the flat Y scale and
            // became a 2.9 m tall invisible dome sealing the
            // tunnel exit (Tucker: "tunnels broken", v0.1.20).
            // A thin invisible box gives the pad its step.
            Cylinder(w, new Vector3(0f, 0.12f, -14.6f), 1.45f,
                0.24f, Mat(new Color(0.42f, 0.44f, 0.48f),
                    0.6f, 0.5f, 0f, "metal"));
            Box(w, new Vector3(0f, 0.12f, -14.6f),
                new Vector3(2.4f, 0.24f, 2.4f),
                Mat(new Color(0.42f, 0.44f, 0.48f), 0.6f, 0.5f),
                true).GetComponent<Renderer>().enabled = false;
            GameObject padRing = Torus(w,
                new Vector3(0f, 0.30f, -14.6f), 1.18f, 0.07f,
                Mat(new Color(0.45f, 0.90f, 1f), 0.3f, 0f, 2.6f),
                new Vector3(90f, 0f, 0f), "EscapePadRing");
            padRing.GetComponent<Renderer>().shadowCastingMode =
                ShadowCastingMode.Off;
            RegisterProcLight(PointLight(w,
                new Vector3(0f, 1.8f, -14.6f),
                new Color(0.55f, 0.90f, 1f), 1.2f, 10f),
                0.14f, 32f);
            MakeParticles(w, new Vector3(0f, 0.4f, -14.6f),
                new Color(0.55f, 0.9f, 1f, 0.65f),
                0.07f, 2.0f, 1.4f, 50, 16f);
            // Daylight flooding the tunnel mouth / outside pad.
            RegisterProcLight(PointLight(w,
                new Vector3(0f, 2.7f, -15.4f),
                new Color(1f, 0.96f, 0.86f), 1.9f, 13f),
                0.02f, 40f);
            RegisterProcLight(PointLight(w,
                new Vector3(0f, 2.2f, -12.9f),
                new Color(1f, 0.92f, 0.78f), 1.1f, 8f),
                0.03f, 36f);
            // Cave model already built in BuildCave.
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
                    0.2f + mark * 1.3f, 0.1f, -4.35f);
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
            // v0.1.19 interior tidy: same pickup counts, laid
            // out in neat perimeter rows in front of each zone
            // so the centre floor and walk paths stay clear.
            foreach (Vector3 p in new[]
            {
                new Vector3(-4.35f, 0.75f, -4.35f), new Vector3(0.9f, 0.8f, -3.5f),
                new Vector3(-3.6f, 0.8f, 2.8f), new Vector3(4.35f, 0.8f, 4.35f)
            }) AddPickup("cell", p);
            foreach (Vector3 p in new[]
            {
                new Vector3(-3.6f, 0.8f, -3.3f), new Vector3(-1.9f, 0.8f, -3.3f),
                new Vector3(1.5f, 0.8f, -3.5f), new Vector3(2.8f, 0.8f, -3.5f),
                new Vector3(4.1f, 0.8f, -3.5f), new Vector3(3.55f, 0.8f, -2.2f),
                new Vector3(3.55f, 0.8f, -0.85f), new Vector3(3.7f, 0.8f, 0.6f),
                new Vector3(-3.6f, 0.8f, 0.1f), new Vector3(-3.6f, 0.8f, 1.6f),
                new Vector3(-3.1f, 0.8f, 3.7f), new Vector3(-1.8f, 0.8f, 3.7f),
                new Vector3(1.3f, 0.8f, 3.6f), new Vector3(2.6f, 0.8f, 3.6f),
                new Vector3(1.0f, 0.8f, -6.2f), new Vector3(-1.0f, 0.8f, -8.8f)
            }) AddPickup("scrap", p);
            foreach (Vector3 p in new[]
            {
                new Vector3(4.45f, 0.9f, 0.55f), new Vector3(-4.45f, 0.9f, 2.5f),
                new Vector3(4.45f, 0.9f, 3.55f)
            }) AddPickup("fuel", p);
            AddPickup("medkit", new Vector3(1.85f, 0.8f, 4.4f));
            AddPickup("medkit", new Vector3(1.05f, 0.9f, -10.6f));
            foreach (Vector3 p in new[]
            {
                new Vector3(-2.9f, 0.9f, -3.3f),
                new Vector3(3.55f, 0.9f, -3.5f),
                new Vector3(-4.4f, 0.9f, 0.85f),
                new Vector3(1.05f, 0.9f, -7.4f),
                new Vector3(-1.05f, 0.9f, -9.8f),
                new Vector3(1.05f, 0.9f, -12.2f),
                new Vector3(3.9f, 0.9f, 3.6f),
                new Vector3(-0.95f, 0.9f, -3.45f)
            }) AddPickup("core", p);
            AddPickup("medkit", new Vector3(-1.5f, 0.9f, -14.2f));
            AddPickup("medkit", new Vector3(-4.4f, 0.9f, 3.55f));
        }

        private void BuildTurrets()
        {
            foreach (Vector3 p in new[]
                { new Vector3(-1.48f, 0f, -8.2f), new Vector3(1.48f, 0f, -11f) })
            {
                var node = new GameObject("Turret");
                node.transform.SetParent(_world, false);
                node.transform.position = p;
                node.transform.rotation = Quaternion.Euler(0f, 180f, 0f);
                node.transform.localScale = Vector3.one * 1.9f;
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
