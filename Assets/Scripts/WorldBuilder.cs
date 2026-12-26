using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace IronManGame
{
    /// <summary>
    /// Builds the entire world from code: cave (real sun through a
    /// roof crack), tunnel, valley, workshop, pickups, turrets, rings.
    /// Layout coordinates match the Godot v0.1.9 cave 1:1
    /// (x -15..15, z -13..13, door north at z=-13.5, spawn z=9).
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
        // v0.1.21 valley grass tufts (F2 density toggle).
        private readonly List<GameObject> _grassTufts =
            new List<GameObject>();
        // Stalagmite base positions (v0.1.12 set dressing puts
        // rubble/scree clusters around each one).
        private readonly List<Vector3> _stalagmiteBases =
            new List<Vector3>();
        // Procedural cave shell (v0.1.8): per-wall noise seeds,
        // shared by the shell mesh and the sconce placement so
        // sconces sit exactly on the displaced wall surface.
        private const float SeedSouth = 11.3f, SeedNorth = 23.7f,
            SeedWest = 37.1f, SeedEast = 53.9f;

        // ---------------------------------------------------------- materials

        // v0.1.21 Material Maker-style upgrade: 512px maps,
        // multi-octave + voronoi-crack height fields, tinted
        // albedo. Height fields are cached per kind so the
        // four maps (albedo/normal/metallic/AO) share one
        // generation pass and stay in register.
        private const int TexSize = 512;
        private readonly Dictionary<string, float[]> _heightCache =
            new Dictionary<string, float[]>();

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

        /// <summary>GLSL-style smoothstep(edge0, edge1, x).
        /// Mathf.SmoothStep(from, to, t) is an interpolation,
        /// NOT this — using it as a mask was a latent bug in
        /// the PBR worn/damp factors (fixed below too).</summary>
        private static float SStep(float edge0, float edge1, float x)
        {
            float t = Mathf.Clamp01((x - edge0) / (edge1 - edge0));
            return t * t * (3f - 2f * t);
        }

        /// <summary>Seamless Voronoi edge distance (F2-F1):
        /// 0 on cell borders, growing inside cells. Cell
        /// coordinates wrap modulo the cell count so the
        /// pattern tiles at TexSize. Drives rock cracks,
        /// dirt pebbles and floor-plate grout.</summary>
        private static float TileVoronoiEdge(int x, int y,
            int cells, float jitter, int seed)
        {
            float u = x / (float)TexSize * cells;
            float v = y / (float)TexSize * cells;
            int iu = (int)Mathf.Floor(u);
            int iv = (int)Mathf.Floor(v);
            float f1 = float.MaxValue, f2 = float.MaxValue;
            for (int oy = -1; oy <= 1; oy++)
            for (int ox = -1; ox <= 1; ox++)
            {
                int cx = iu + ox;
                int cy = iv + oy;
                int wx = ((cx % cells) + cells) % cells;
                int wy = ((cy % cells) + cells) % cells;
                // Deterministic per-cell feature point.
                float hx = Mathf.PerlinNoise(
                    wx * 17.31f + seed, wy * 29.17f + seed * 0.7f);
                float hy = Mathf.PerlinNoise(
                    wx * 41.13f - seed, wy * 13.71f + seed * 1.3f);
                float px = cx + 0.5f + (hx - 0.5f) * jitter;
                float py = cy + 0.5f + (hy - 0.5f) * jitter;
                float dx = px - u;
                float dy = py - v;
                float d = Mathf.Sqrt(dx * dx + dy * dy);
                if (d < f1) { f2 = f1; f1 = d; }
                else if (d < f2) { f2 = d; }
            }
            return f2 - f1;
        }

        /// <summary>Multi-octave seamless fBm over TileNoise.</summary>
        private static float TileFbm(int x, int y, float scale,
            int octaves, float seedOffset)
        {
            float sum = 0f, amp = 1f, ampSum = 0f;
            float freq = scale;
            for (int i = 0; i < octaves; i++)
            {
                sum += TileNoise(x, y, freq,
                    seedOffset + i * 37f, seedOffset * 0.6f) * amp;
                ampSum += amp;
                amp *= 0.5f;
                freq *= 2.03f;
            }
            return sum / ampSum;
        }

        /// <summary>Procedural height for a surface kind, 0..1.
        /// v0.1.21 Material Maker-style node recipes per kind:
        /// rock = fBm + voronoi crack carve + strata;
        /// floor = metal/stone plates with grout + rivets;
        /// metal/suit = brushed streaks + panel seams;
        /// wood = grain + knots; grass/dirt = fBm + speckle/
        /// pebble cells. Single source for albedo, normal,
        /// metallic/smoothness and AO so every map agrees.</summary>
        private static float HeightValue(string kind, int x, int y)
        {
            float h;
            switch (kind)
            {
                case "rock":
                {
                    h = TileFbm(x, y, 0.028f, 4, 3f);
                    float crack = TileVoronoiEdge(x, y, 7, 0.9f, 11);
                    h -= 0.38f * (1f - SStep(0f, 0.10f, crack));
                    // Sediment strata bands, warped by noise.
                    float strata = Mathf.Sin((y / (float)TexSize * 9f
                        + h * 1.4f) * Mathf.PI * 2f);
                    h += strata * 0.035f;
                    break;
                }
                case "floor":
                {
                    // 4x4 plates: grout lines on plate borders,
                    // per-plate height offset, rivets in corners.
                    float pu = x / (float)TexSize * 4f;
                    float pv = y / (float)TexSize * 4f;
                    float fu = Mathf.Abs(pu - Mathf.Floor(pu) - 0.5f);
                    float fv = Mathf.Abs(pv - Mathf.Floor(pv) - 0.5f);
                    float grout = SStep(0.44f, 0.5f,
                        Mathf.Max(fu, fv));
                    float plate = Mathf.PerlinNoise(
                        Mathf.Floor(pu) * 23.7f + 4f,
                        Mathf.Floor(pv) * 31.9f + 9f);
                    h = 0.62f + plate * 0.14f
                        + TileFbm(x, y, 0.06f, 3, 21f) * 0.18f;
                    h -= grout * 0.42f;
                    float crack = TileVoronoiEdge(x, y, 5, 0.8f, 31);
                    h -= 0.16f * (1f - SStep(0f, 0.05f, crack));
                    // Rivets: raised dots near plate corners.
                    float ru = Mathf.Min(Mathf.Abs(pu - Mathf.Round(pu)),
                        1f);
                    float rv = Mathf.Min(Mathf.Abs(pv - Mathf.Round(pv)),
                        1f);
                    float rivet = SStep(0.10f, 0.03f,
                        Mathf.Sqrt(ru * ru + rv * rv));
                    h += rivet * 0.10f * (1f - grout);
                    break;
                }
                case "metal":
                case "suit":
                {
                    // Brushed metal: fine horizontal streaks
                    // (integer cycles = seamless) + soft fBm.
                    float streakCycles = kind == "suit" ? 180f : 120f;
                    float streak = 0.5f + 0.5f * Mathf.Sin(
                        (streakCycles * y / TexSize
                        + TileNoise(x, y, 0.05f, 60f, 0f) * 6f)
                        * Mathf.PI * 2f);
                    h = 0.55f + TileFbm(x, y, 0.03f, 3, 51f) * 0.22f
                        + streak * 0.10f;
                    // Panel seams (2x2) carved in.
                    float pu = x / (float)TexSize * 2f;
                    float pv = y / (float)TexSize * 2f;
                    float seam = SStep(0.485f, 0.5f,
                        Mathf.Max(
                            Mathf.Abs(pu - Mathf.Floor(pu) - 0.5f),
                            Mathf.Abs(pv - Mathf.Floor(pv) - 0.5f)));
                    h -= seam * 0.20f;
                    break;
                }
                case "wood":
                {
                    float grain = TileFbm(x, y, 0.02f, 3, 71f);
                    h = 0.5f + 0.5f * Mathf.Sin(
                        (22f * y / TexSize + grain * 2.6f)
                        * Mathf.PI * 2f);
                    h = 0.35f + h * 0.45f + grain * 0.2f;
                    break;
                }
                case "grass":
                {
                    h = TileFbm(x, y, 0.05f, 4, 91f) * 0.7f
                        + TileNoise(x, y, 0.45f, 130f, 0f) * 0.3f;
                    break;
                }
                case "dirt":
                {
                    h = TileFbm(x, y, 0.045f, 4, 111f) * 0.75f;
                    float pebble = TileVoronoiEdge(x, y, 14, 0.9f, 41);
                    h += SStep(0.02f, 0.22f, pebble) * 0.25f;
                    break;
                }
                default:
                    h = TileFbm(x, y, 0.05f, 3, 7f);
                    break;
            }
            return Mathf.Clamp01(h);
        }

        /// <summary>Cached height field per kind (512x512);
        /// generated once, shared by all four PBR maps.</summary>
        private float[] HeightField(string kind)
        {
            float[] field;
            if (_heightCache.TryGetValue(kind, out field))
                return field;
            field = new float[TexSize * TexSize];
            for (int y = 0; y < TexSize; y++)
            for (int x = 0; x < TexSize; x++)
                field[y * TexSize + x] = HeightValue(kind, x, y);
            _heightCache[kind] = field;
            return field;
        }

        /// <summary>Albedo tint variation per kind (multiplies
        /// the material colour): warm/cool mineral patches in
        /// rock, dark grout, blue-grey brushed streaks, green
        /// variation in grass. Near-white so it never doubles
        /// down on the authored material colour.</summary>
        private static Color AlbedoTint(string kind, int x, int y,
            float h)
        {
            float patch = TileNoise(x, y, 0.018f, 80f, 30f);
            float v = 0.72f + h * 0.38f;
            switch (kind)
            {
                case "rock":
                    return new Color(
                        v * (0.94f + patch * 0.12f),
                        v * (0.96f + patch * 0.05f),
                        v * (1.04f - patch * 0.10f));
                case "floor":
                    return new Color(v * 0.97f, v * 0.99f, v * 1.03f);
                case "metal":
                case "suit":
                    return new Color(v * 0.96f, v * 0.99f, v * 1.05f);
                case "grass":
                    return new Color(
                        v * (0.82f + patch * 0.30f),
                        v * (1.02f + patch * 0.10f),
                        v * (0.78f + patch * 0.18f));
                case "dirt":
                    return new Color(
                        v * (1.05f - patch * 0.10f),
                        v * (0.95f - patch * 0.05f),
                        v * 0.85f);
                case "wood":
                    return new Color(
                        v * (1.04f - patch * 0.08f),
                        v * 0.96f, v * 0.88f);
                default:
                    return new Color(v, v, v);
            }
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
            float[] field = HeightField(kind);
            var pixels = new Color[TexSize * TexSize];
            for (int y = 0; y < TexSize; y++)
            for (int x = 0; x < TexSize; x++)
                pixels[y * TexSize + x] = AlbedoTint(kind, x, y,
                    field[y * TexSize + x]);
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
            // 512px field: gradients per pixel are half the
            // old 256px ones, strengths roughly doubled.
            float strength = kind == "rock" ? 3.0f
                : kind == "floor" ? 2.6f
                : kind == "wood" ? 0.9f
                : kind == "grass" ? 1.2f
                : kind == "dirt" ? 2.2f
                : kind == "metal" ? 1.0f : 0.8f; // suit: subtle
            float[] height = HeightField(kind);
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


        /// <summary>Normalized height 0..1 for PBR/AO
        /// derivation. v0.1.21 HeightValue already returns
        /// 0..1 for every kind.</summary>
        private float Height01(string kind, int x, int y)
        {
            return HeightField(kind)[y * TexSize + x];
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
                float worn = SStep(0.45f, 0.95f, t)
                    * (0.55f + 0.45f * patch);
                float damp = (1f - t) * (1f - t)
                    * SStep(0.35f, 0.85f, patch);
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
                        // v0.1.12 wet stone: damp low patches AND
                        // polished raised edges go smooth so sconces
                        // catch specular glints; mid crevices stay
                        // matte. (Was damp-only, read as dry clay.)
                        metallicFactor = 0.70f + 0.30f * t;
                        smoothnessFactor = 0.10f + 0.90f
                            * Mathf.Max(damp, worn * 0.85f);
                        break;
                    case "grass":
                    case "dirt":
                        metallicFactor = 0.85f;
                        smoothnessFactor = 0.15f + 0.35f * damp;
                        break;
                    default: // rock
                        metallicFactor = 0.70f + 0.30f * t;
                        smoothnessFactor = 0.08f + 0.92f
                            * Mathf.Max(damp, worn * 0.90f);
                        break;
                }
                if (HdrpActive)
                {
                    // HDRP MaskMap packing: R metallic, G AO,
                    // B detail (unused), A smoothness.
                    float floorAo = kind == "rock"
                        || kind == "floor" ? 0.42f
                        : kind == "wood" ? 0.60f : 0.75f;
                    float ao = Mathf.Lerp(floorAo, 1f,
                        Mathf.Pow(t, 0.7f));
                    pixels[y * TexSize + x] = new Color(
                        metallicFactor, ao, 0f, smoothnessFactor);
                }
                else
                {
                    pixels[y * TexSize + x] = new Color(
                        metallicFactor, metallicFactor,
                        metallicFactor, smoothnessFactor);
                }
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
            float floorAo = kind == "rock" || kind == "floor" ? 0.38f
                : kind == "wood" || kind == "grass"
                || kind == "dirt" ? 0.55f : 0.75f;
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

        /// <summary>Cached material, dual pipeline (v0.1.12):
        /// HDRP/Lit when HDRP is active, Standard on the
        /// built-in fallback. emission > 0 = emissive.</summary>
        private Material Mat(Color color, float roughness = 0.9f,
            float metallic = 0f, float emission = 0f, string texKind = null)
        {
            string key = color + "|" + roughness + "|" + metallic + "|"
                + emission + "|" + texKind + "|" + HdrpActive;
            Material mat;
            if (_matCache.TryGetValue(key, out mat)) return mat;
            Shader shader = HdrpActive
                ? Shader.Find("HDRP/Lit") : null;
            bool hdrp = shader != null;
            if (!hdrp) shader = Shader.Find("Standard");
            mat = new Material(shader);
            float smoothness = 1f - roughness;
            float bumpScale = texKind == "rock" ? 1.0f
                : texKind == "floor" ? 0.9f
                : texKind == "wood" ? 0.7f
                : texKind == "grass" ? 0.6f
                : texKind == "dirt" ? 0.8f
                : texKind == "metal" ? 0.45f : 0.4f;
            // v0.1.21 per-kind tiling: plates/cracks read at
            // architectural scale, grass/dirt tile finer.
            float texScale = texKind == "rock" ? 2f
                : texKind == "floor" ? 2f
                : texKind == "grass" ? 7f
                : texKind == "dirt" ? 4f
                : texKind == "suit" ? 1.5f : 2.5f;
            var tiling = new Vector2(texScale, texScale);
            if (hdrp)
            {
                mat.SetColor("_BaseColor", color);
                mat.SetFloat("_Metallic", metallic);
                mat.SetFloat("_Smoothness", smoothness);
                mat.SetFloat("_SurfaceType", 0f); // opaque
                if (texKind != null)
                {
                    mat.SetTexture("_BaseColorMap",
                        NoiseTexture(texKind));
                    mat.SetTextureScale("_BaseColorMap",
                        tiling);
                    mat.SetTexture("_NormalMap",
                        NormalTexture(texKind));
                    mat.SetTextureScale("_NormalMap",
                        tiling);
                    mat.SetFloat("_NormalScale", bumpScale);
                    mat.EnableKeyword("_NORMALMAP");
                    // MaskMap: R metallic G AO B detail
                    // A smoothness (generated HDRP-packed).
                    float glossFloor = texKind == "rock" ? 0.26f
                        : texKind == "floor" ? 0.30f
                        : texKind == "wood" ? 0.25f : 0f;
                    if (smoothness < glossFloor)
                        mat.SetFloat("_Smoothness", glossFloor);
                    mat.SetTexture("_MaskMap",
                        MetallicGlossTexture(texKind));
                    mat.SetTextureScale("_MaskMap",
                        tiling);
                    mat.EnableKeyword("_MASKMAP");
                }
                if (emission > 0f)
                {
                    mat.SetColor("_EmissiveColor", color);
                    // Nits-ish scale so bloom threshold 1.1
                    // catches bulbs/reactor like built-in did.
                    mat.SetFloat("_EmissiveIntensity",
                        emission * 6f); // v0.1.16 Linear
                    mat.EnableKeyword("_EMISSIVE_COLOR_MAP");
                }
            }
            else
            {
                mat.color = color;
                mat.SetFloat("_Metallic", metallic);
                mat.SetFloat("_Glossiness", smoothness);
                if (texKind != null)
                {
                    mat.mainTexture = NoiseTexture(texKind);
                    mat.mainTextureScale = new Vector2(3f, 3f);
                    mat.SetTexture("_BumpMap",
                        NormalTexture(texKind));
                    mat.SetTextureScale("_BumpMap",
                        tiling);
                    mat.SetFloat("_BumpScale", bumpScale);
                    mat.EnableKeyword("_NORMALMAP");
                    float glossFloor = texKind == "rock" ? 0.26f
                        : texKind == "floor" ? 0.30f
                        : texKind == "wood" ? 0.25f : 0f;
                    if (smoothness < glossFloor)
                        mat.SetFloat("_Glossiness", glossFloor);
                    mat.SetTexture("_MetallicGlossMap",
                        MetallicGlossTexture(texKind));
                    mat.SetTextureScale("_MetallicGlossMap",
                        tiling);
                    mat.EnableKeyword("_METALLICGLOSSMAP");
                    mat.SetTexture("_OcclusionMap",
                        OcclusionTexture(texKind));
                    mat.SetTextureScale("_OcclusionMap",
                        tiling);
                    mat.SetFloat("_OcclusionStrength",
                        texKind == "rock" || texKind == "floor"
                            ? 0.85f
                            : texKind == "wood" ? 0.7f : 0.55f);
                }
                if (emission > 0f)
                {
                    mat.EnableKeyword("_EMISSION");
                    mat.SetColor("_EmissionColor",
                        color * emission);
                }
            }
            _matCache[key] = mat;
            return mat;
        }

        private Material TransparentMat(Color color)
        {
            string key = "transparent|" + color + "|" + HdrpActive;
            Material mat;
            if (_matCache.TryGetValue(key, out mat)) return mat;
            Shader hdrpShader = HdrpActive
                ? Shader.Find("HDRP/Lit") : null;
            if (hdrpShader != null)
            {
                mat = new Material(hdrpShader);
                mat.SetColor("_BaseColor", color);
                mat.SetFloat("_SurfaceType", 1f); // transparent
                mat.SetFloat("_BlendMode", 0f);   // alpha
                mat.SetFloat("_TransparentDepthWrite", 0f);
                mat.SetFloat("_AlphaCutoffEnable", 0f);
                mat.SetFloat("_Metallic", 0f);
                mat.SetFloat("_Smoothness", 0.6f);
                mat.SetColor("_EmissiveColor", color);
                mat.SetFloat("_EmissiveIntensity", 8f);
                mat.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
                mat.renderQueue = 3000;
            }
            else
            {
                mat = new Material(Shader.Find("Standard"))
                    { color = color };
                mat.SetFloat("_Mode", 3f); // transparent
                mat.SetInt("_SrcBlend",
                    (int)BlendMode.SrcAlpha);
                mat.SetInt("_DstBlend",
                    (int)BlendMode.OneMinusSrcAlpha);
                mat.SetInt("_ZWrite", 0);
                mat.DisableKeyword("_ALPHATEST_ON");
                mat.EnableKeyword("_ALPHABLEND_ON");
                mat.DisableKeyword("_ALPHAPREMULTIPLY_ON");
                mat.renderQueue = 3000;
                mat.EnableKeyword("_EMISSION");
                mat.SetColor("_EmissionColor", color * 1.4f);
            }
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
            // HDRP candela conversion (v0.1.12).
            light.intensity = intensity * PointLightScale;
            light.range = range;
            light.shadows = LightShadows.None;
            HdrpLightVolumetrics(light, 0.6f);
            return light;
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

        private Texture2D _particleSprite;

        /// <summary>Procedural radial-falloff particle sprite
        /// (soft dot), shared by all CPU particle systems.</summary>
        private Texture2D ParticleSprite()
        {
            if (_particleSprite != null) return _particleSprite;
            const int n = 64;
            var tex = new Texture2D(n, n,
                TextureFormat.RGBA32, false);
            for (int y = 0; y < n; y++)
            for (int x = 0; x < n; x++)
            {
                float dx = (x + 0.5f) / n * 2f - 1f;
                float dy = (y + 0.5f) / n * 2f - 1f;
                float d = Mathf.Sqrt(dx * dx + dy * dy);
                float a = Mathf.Clamp01(1f - d);
                a = a * a * (3f - 2f * a);
                tex.SetPixel(x, y, new Color(1f, 1f, 1f, a));
            }
            tex.Apply();
            tex.wrapMode = TextureWrapMode.Clamp;
            _particleSprite = tex;
            return tex;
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
            Shader particleShader = HdrpActive
                ? Shader.Find("HDRP/Particles/Unlit") : null;
            if (particleShader == null)
                particleShader = Shader.Find(
                    "Particles/Standard Unlit");
            var particleMat = new Material(particleShader);
            if (particleMat.HasProperty("_BaseColor"))
                particleMat.SetColor("_BaseColor", color);
            if (particleMat.HasProperty("_UnlitColor"))
                particleMat.SetColor("_UnlitColor", color);
            particleMat.color = color;
            // v0.1.20: HDRP/Particles/Unlit with no texture
            // renders raw white squares (Tucker's screenshot:
            // square-pixel cluster by the forge = shaft dust).
            // Give every particle system a procedural radial
            // falloff sprite + transparent additive blending.
            Texture2D sprite = ParticleSprite();
            if (particleMat.HasProperty("_BaseColorMap"))
                particleMat.SetTexture("_BaseColorMap", sprite);
            if (particleMat.HasProperty("_MainTex"))
                particleMat.SetTexture("_MainTex", sprite);
            if (particleMat.HasProperty("_SurfaceType"))
                particleMat.SetFloat("_SurfaceType", 1f);
            if (particleMat.HasProperty("_BlendMode"))
                particleMat.SetFloat("_BlendMode", 1f);
            if (particleMat.HasProperty("_AlphaCutoffEnable"))
                particleMat.SetFloat("_AlphaCutoffEnable", 0f);
            particleMat.renderQueue = 3000;
            renderer.material = particleMat;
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
            sun.intensity = HdrpActive ? 90000f : 1.55f;
            HdrpLightVolumetrics(sun, 1f);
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
            // HDRP: Physically Based Sky + volumetric clouds via
            // the global Volume (HdrpSetup); no skybox material.
            Shader skyShader = HdrpActive ? null
                : Resources.Load<Shader>("Shaders/SkyAtmosphere");
            if (HdrpActive)
            {
                _skyMat = null;
                RenderSettings.skybox = null; // HDRP sky owns it
            }
            else if (skyShader != null && skyShader.isSupported)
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
            // v0.1.12 cinematic pass: cool slate-blue shadow fill
            // (scaled-up #0b121c family) against the warm sconces
            // — never pure-black shadows — with a warm ground
            // bounce. DayNight.cs drives these per-frame; keep
            // the day values in sync.
            // v0.1.15 fallback ambient up too (HDRP static
            // ambient may ignore RenderSettings; harmless if
            // so, guaranteed fill if not).
            RenderSettings.ambientSkyColor = new Color(0.57f, 0.71f, 0.95f);
            RenderSettings.ambientEquatorColor = new Color(0.51f, 0.59f, 0.72f);
            RenderSettings.ambientGroundColor = new Color(0.63f, 0.47f, 0.30f);
            RenderSettings.ambientIntensity = 1.60f;
            RenderSettings.ambientLight =
                new Color(0.45f, 0.55f, 0.75f);
            RenderSettings.reflectionIntensity = 1.1f;
            RenderSettings.fog = true;
            RenderSettings.fogMode = FogMode.ExponentialSquared;
            RenderSettings.fogColor = new Color(0.45f, 0.52f, 0.62f);
            // Subtle exp2 haze: ~2% at cave scale, real depth
            // cueing across the valley.
            RenderSettings.fogDensity = 0.0070f;
            DynamicGI.UpdateEnvironment();
        }

        private void BuildPlayer()
        {
            _player = new GameObject("Player");
            _player.transform.position = new Vector3(0f, 0.1f, 7.6f); // v0.1.16 base chamber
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
            _flashlight.intensity = HdrpActive ? 2500f : 1.7f;
            _flashlight.range = 26f;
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
        /// (1.3, 7.2, 4.1), sun dir (0.355, -0.743, -0.567), floor
        /// patch ~(4.74, 0, -1.39).</summary>
        private void BuildLightShaft(Transform w)
        {
            if (HdrpActive)
            {
                // Real volumetrics replace the cone mesh.
                BuildHdrpShaftVolume(w);
                return;
            }
            var top = new Vector3(0.8f, 3.5f, 4.6f);
            var bottom = new Vector3(1.7f, 0.05f, 3.85f);
            var warm = new Color(1f, 0.93f, 0.78f);

            // Outer glow, mid, bright core.
            // v0.1.12: fake cone dialed to near-zero — the real
            // god rays are screen-space scattering in PostFX;
            // this is only a whisper of dust volume when the sun
            // is off-screen. Dust motes below carry the beam.
            ShaftPiece(w, top, bottom, 1.85f, 1.55f, 2.75f, 2.35f,
                warm, 0.008f, 14f, 0.30f);
            ShaftPiece(w, top, bottom, 1.35f, 1.12f, 2.05f, 1.75f,
                warm, 0.010f, 18f, 0.38f);
            ShaftPiece(w, top, bottom, 0.85f, 0.70f, 1.35f, 1.15f,
                warm, 0.014f, 22f, 0.45f);

            // Slim separate rays, offset inside the crack so the
            // beam breaks into crepuscular bands. Their floor ends
            // follow the same sun slope (dx/dy, dz/dy of the shaft).
            Vector3 slope = (bottom - top) / (top.y - bottom.y);
            foreach (Vector3 off in new[]
            {
                new Vector3(-1.05f, 0f, 0.75f),
                new Vector3(0.95f, 0f, 0.55f),
                new Vector3(-0.35f, 0f, -0.95f),
                new Vector3(1.15f, 0f, -0.65f)
            })
            {
                Vector3 t = top + off;
                Vector3 b = t + slope * (top.y - bottom.y);
                b.y = bottom.y;
                ShaftPiece(w, t, b, 0.42f, 0.36f, 0.62f, 0.54f,
                    warm, 0.010f, 6f, 0.55f);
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
                    verts.Add(new Vector3(
                        c.x + cos * rx, c.y, c.z + sin * rz));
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

        /// <summary>v0.1.16: new cave base built from Tucker's
        /// tunnel model (modular kit converted GLB->OBJ, see
        /// Assets/Models/tunnel_*.obj). Layout, north to south:
        /// door straight (0,-13.4) -> crossroads (0,-9.3) with
        /// west scrap nook + east fuel nook (chambers at
        /// x +-9.1) -> hall (0,-5.2..2.9) with workbench west
        /// -> main chamber (0,5.9) spawn, ONE Mark I suit bay
        /// east wall, forge alcove east, storage alcove west.
        /// Modules are 3.5-4.1 m wide, 3.6 m tall; player is
        /// 1.8 m. Static MeshColliders per module. All v0.1.12
        /// cave treatment carries over: PBR rock/floor maps,
        /// sconces, hanging lamps, forge fire, dust, shaft
        /// spot + volumetrics, puddles/dirt/rubble/cables,
        /// bounce fills, reflection probe. Falls back to the
        /// procedural cave if the model fails to load.</summary>
        private void BuildCave()
        {
            Material rock = Mat(new Color(0.50f, 0.52f, 0.58f),
                0.40f, 0f, 0f, "rock");
            Material rockDark = Mat(new Color(0.40f, 0.42f, 0.48f),
                0.45f, 0f, 0f, "rock");
            Material floor = Mat(new Color(0.54f, 0.52f, 0.56f),
                0.35f, 0f, 0f, "floor");
            Material crate = Mat(new Color(0.55f, 0.44f, 0.30f),
                0.85f, 0f, 0f, "wood");
            Material metal = Mat(new Color(0.48f, 0.50f, 0.54f),
                0.55f, 0.75f, 0f, "metal");
            Material holo = Mat(new Color(0.35f, 0.75f, 1f),
                0.25f, 0f, 2.4f);
            Transform w = _world;

            GameObject cross = PlaceTunnel(w, "tunnel_cross",
                new Vector3(0f, 0f, -9.3f), 0f, rock, floor);
            if (cross == null)
            {
                Debug.LogWarning("Tunnel model missing; "
                    + "procedural cave fallback.");
                BuildCaveLegacy();
                return;
            }
            PlaceTunnel(w, "tunnel_straight",
                new Vector3(0f, 0f, -13.37f), 0f, rock, floor);
            PlaceTunnel(w, "tunnel_straight",
                new Vector3(-4.07f, 0f, -9.3f), 90f, rock, floor);
            PlaceTunnel(w, "tunnel_straight",
                new Vector3(4.07f, 0f, -9.3f), 90f, rock, floor);
            PlaceTunnel(w, "tunnel_chamber",
                new Vector3(-9.14f, 0f, -9.3f), 0f, rock, floor);
            PlaceTunnel(w, "tunnel_chamber",
                new Vector3(9.14f, 0f, -9.3f), 0f, rock, floor);
            PlaceTunnel(w, "tunnel_hall",
                new Vector3(0f, 0f, -5.23f), 0f, rock, floor);
            PlaceTunnel(w, "tunnel_chamber",
                new Vector3(0f, 0f, 5.93f), 0f, rock, floor);
            PlaceTunnel(w, "tunnel_straight",
                new Vector3(5.07f, 0f, 5.93f), 90f, rock, floor);
            PlaceTunnel(w, "tunnel_straight",
                new Vector3(-5.07f, 0f, 5.93f), 90f, rock, floor);
            // Slope module as a collapsed side passage off the
            // crossroads' west arm visual interest is skipped;
            // plug every unused opening with rock.
            foreach (Vector3 p in new[]
            {
                new Vector3(-12.35f, 1.8f, -9.3f),
                new Vector3(12.35f, 1.8f, -9.3f),
                new Vector3(7.25f, 1.8f, 5.93f),
                new Vector3(-7.25f, 1.8f, 5.93f),
            })
                Box(w, p, new Vector3(1f, 3.7f, 3.4f), rockDark,
                    true);
            foreach (Vector3 p in new[]
            {
                new Vector3(-9.14f, 1.8f, -12.5f),
                new Vector3(-9.14f, 1.8f, -6.1f),
                new Vector3(9.14f, 1.8f, -12.5f),
                new Vector3(9.14f, 1.8f, -6.1f),
                new Vector3(0f, 1.8f, 9.2f),
            })
                Box(w, p, new Vector3(3.4f, 3.7f, 1f), rockDark,
                    true);
            // Safety floor under the whole base.
            Box(w, new Vector3(0f, -0.55f, -2f),
                new Vector3(27f, 1f, 27f), floor, true)
                .GetComponent<Renderer>().enabled = false;

            // Sun shaft spot through a chamber ceiling crack
            // (geometry has no hole; spot + volumetrics + dust
            // carry the beam, sun shadows stay outside).
            var spotGo = new GameObject("SunSpot");
            spotGo.transform.SetParent(w, false);
            spotGo.transform.position = new Vector3(0.8f, 3.45f, 4.6f);
            spotGo.transform.rotation = Quaternion.LookRotation(
                new Vector3(0.30f, -1f, -0.25f).normalized);
            var spot = spotGo.AddComponent<Light>();
            spot.type = LightType.Spot;
            spot.color = new Color(1f, 0.93f, 0.78f);
            spot.intensity = HdrpActive ? 6000f : 1.35f;
            HdrpLightVolumetrics(spot, 1.2f);
            spot.range = 9f;
            spot.spotAngle = 42f;
            spot.shadows = LightShadows.Soft;
            spot.shadowStrength = 0.65f;
            spot.shadowBias = 0.05f;
            spot.shadowNormalBias = 0.4f;
            spot.shadowNearPlane = 0.3f;
            _sunSpot = spot;
            BuildLightShaft(w);
            _shaftDust = MakeParticles(w,
                new Vector3(1.25f, 1.8f, 4.2f),
                new Color(1f, 0.94f, 0.80f, 0.55f), 0.045f, 9f,
                0.06f, 110, 40f);
            // Fake-GI bounce fills (carryover).
            foreach (Vector3 p in new[]
            {
                new Vector3(0f, 3.0f, 5.9f),
                new Vector3(0f, 3.0f, -1f),
                new Vector3(0f, 3.0f, -9.3f),
            })
                _bounceLights.Add(PointLight(w, p,
                    new Color(1f, 0.82f, 0.62f),
                    HdrpActive ? 1.20f : 0.60f, 14f));
            foreach (Vector3 p in new[]
            {
                new Vector3(-9.14f, 2.5f, -9.3f),
                new Vector3(9.14f, 2.5f, -9.3f),
            })
                _bounceLights.Add(PointLight(w, p,
                    new Color(1f, 0.74f, 0.50f),
                    HdrpActive ? 0.90f : 0.45f, 11f));

            // Stalactites / rubble carryover, tunnel scale.
            for (int i = 0; i < 26; i++)
            {
                float h = Random.Range(0.5f, 1.3f);
                float x = Random.Range(-2.4f, 2.4f);
                float z = Random.Range(-12.5f, 8.5f);
                if (Mathf.Abs(x) < 1.1f && z > 3f && z < 6f)
                    continue; // keep shaft clear
                DisplacedCone(w, new Vector3(x, 3.6f - h * 0.5f, z),
                    Random.Range(0.16f, 0.32f), h, rockDark, true,
                    i * 1.37f);
            }
            for (int i = 0; i < 30; i++)
            {
                float x = (i % 2 == 0 ? -1f : 1f)
                    * Random.Range(1.9f, 2.6f);
                Rock(w, new Vector3(x, 0.10f,
                    Random.Range(-12f, 8.5f)),
                    Random.Range(0.12f, 0.34f),
                    i % 2 == 0 ? rock : rockDark, 0.6f);
                _stalagmiteBases.Add(new Vector3(x, 0f,
                    Random.Range(-12f, 8.5f)));
            }

            // Hanging work lamps (carryover, tunnel ceiling).
            foreach (Vector3 p in new[]
            {
                new Vector3(0f, 2.95f, 5.9f),
                new Vector3(0f, 2.95f, 0.5f),
                new Vector3(0f, 2.95f, -5.5f),
                new Vector3(0f, 2.95f, -9.3f),
                new Vector3(-9.14f, 2.95f, -9.3f),
                new Vector3(9.14f, 2.95f, -9.3f),
            })
            {
                Cylinder(w, p + Vector3.up * 0.35f, 0.025f, 0.7f,
                    Mat(new Color(0.1f, 0.1f, 0.1f), 0.8f));
                Cone(w, p + Vector3.up * 0.16f, 0.3f, 0.24f,
                    Mat(new Color(0.30f, 0.32f, 0.34f), 0.5f, 0.8f,
                        0f, "metal"), pointDown: false);
                Sphere(w, p, 0.14f,
                    Mat(new Color(1f, 0.85f, 0.55f), 0.3f, 0f, 2.0f))
                    .GetComponent<Renderer>().shadowCastingMode =
                    ShadowCastingMode.Off;
                PointLight(w, p + Vector3.down * 0.3f,
                    new Color(1f, 0.82f, 0.55f), 1.60f, 11f);
            }

            // Forge alcove (east of chamber), bench (hall west),
            // Mark I suit stand flush on chamber south wall
            // (v0.1.20: bay structure removed, forge path clear).
            BuildForge(new Vector3(6.35f, 0f, 5.93f), 0f);
            BuildWorkbench(CaveBenchPos - Vector3.up, 90f);
            // Reactor charging dock + holo accents at bench.
            Cylinder(w, new Vector3(-2.55f, 1.18f, -0.35f), 0.22f,
                0.18f, metal);
            Torus(w, new Vector3(-2.55f, 1.45f, -0.35f), 0.30f,
                0.03f, holo, new Vector3(90f, 0f, 0f),
                "HoloRing").GetComponent<Renderer>()
                .shadowCastingMode = ShadowCastingMode.Off;
            Box(w, new Vector3(-2.88f, 1.75f, 1.35f),
                new Vector3(0.03f, 0.45f, 0.70f), holo)
                .GetComponent<Renderer>().shadowCastingMode =
                ShadowCastingMode.Off;
            Box(w, new Vector3(-2.88f, 1.22f, 1.35f),
                new Vector3(0.03f, 0.22f, 0.52f), holo)
                .GetComponent<Renderer>().shadowCastingMode =
                ShadowCastingMode.Off;
            PointLight(w, new Vector3(-2.2f, 1.8f, 0.5f),
                new Color(0.45f, 0.75f, 1f), 0.45f, 5f);
            BuildSuitBay(w, rockDark, metal, holo);

            // Generator (storage alcove) + hum, crystals, props.
            PlaceModel(w, new Vector3(-6.35f, 0f, 5.2f),
                "machine_generator", 2.1f, 90f, spaceKit: true);
            _audio.MakeLoop("hum_loop",
                new Vector3(-6.35f, 1f, 5.2f), 0.35f, 12f);
            PlaceModel(w, new Vector3(-11.2f, 0f, -11.3f),
                "rock_crystals", 2.2f, 40f, true);
            PlaceModel(w, new Vector3(11.2f, 0f, -7.3f),
                "rock_crystals", 1.9f, 137f, true);
            PointLight(w, new Vector3(-10.9f, 0.8f, -11f),
                new Color(0.45f, 0.80f, 1f), 0.5f, 5f);
            PlaceModel(w, new Vector3(-6.4f, 0f, 7.3f), "chest",
                3.0f, 9f);
            PlaceModel(w, new Vector3(2.35f, 0f, -6.6f), "box",
                2.6f, 17f);
            PlaceModel(w, new Vector3(2.3f, 0.62f, -6.55f), "box",
                2.0f, 43f);
            PlaceModel(w, new Vector3(-2.35f, 0f, 8.15f), "box",
                2.4f, -12f);
            Box(w, new Vector3(-2.2f, 0.35f, 3.4f),
                new Vector3(1.1f, 0.18f, 2.2f), crate, true);
            PlaceModel(w, new Vector3(-2.2f, 0.53f, 3.4f),
                "bedroll", 3.3f, 83f);
            foreach (Vector3 p in new[]
            {
                new Vector3(10.9f, 0f, -11.2f),
                new Vector3(10.1f, 0f, -11.5f),
                new Vector3(-10.9f, 0f, -7.4f),
                new Vector3(2.45f, 0f, 8.2f),
                new Vector3(-2.5f, 0f, -11.6f),
                new Vector3(2.5f, 0f, -11.6f),
            })
                PlaceModel(w, p, "barrel", 4.2f,
                    Random.Range(0f, 360f), true);

            // Steel door in the north straight + warning lamp.
            _door = Box(w, new Vector3(0f, 1.8f, -13.5f),
                new Vector3(3.6f, 3.6f, 0.5f),
                Mat(new Color(0.42f, 0.44f, 0.48f), 0.55f, 0.7f,
                    0f, "metal"), true, name: "SteelDoor");
            _doorRenderer = _door.GetComponent<Renderer>();
            Box(w, new Vector3(0f, 3.78f, -13.1f),
                new Vector3(0.5f, 0.28f, 0.22f),
                Mat(new Color(0.16f, 0.16f, 0.18f), 0.6f, 0.6f));
            Sphere(w, new Vector3(0f, 3.78f, -12.95f), 0.09f,
                Mat(new Color(1f, 0.25f, 0.15f), 0.3f, 0f, 2.2f))
                .GetComponent<Renderer>().shadowCastingMode =
                ShadowCastingMode.Off;
            _doorAlarmLight = PointLight(w,
                new Vector3(0f, 3.7f, -12.6f),
                new Color(1f, 0.3f, 0.18f), 0f, 8f);

            BuildSetDressing(w, rock, rockDark);
            BuildWallLights(w);
        }

        /// <summary>Place one tunnel module with PBR stone/floor
        /// materials (carryover maps) + static MeshCollider.
        /// Returns null if the model is missing.</summary>
        private GameObject PlaceTunnel(Transform w, string model,
            Vector3 pos, float rotY, Material rock, Material floor)
        {
            GameObject go = ObjModelLoader.Load(model);
            MeshFilter mf = go.GetComponent<MeshFilter>();
            if (mf == null || mf.sharedMesh == null)
            {
                Destroy(go);
                return null;
            }
            go.transform.SetParent(w, false);
            go.transform.localPosition = pos;
            go.transform.localRotation = Quaternion.Euler(0f, rotY, 0f);
            Renderer renderer = go.GetComponent<Renderer>();
            Material[] mats = renderer.sharedMaterials;
            for (int i = 0; i < mats.Length; i++)
                mats[i] = mats[i] != null
                    && mats[i].name == "floor" ? floor : rock;
            renderer.sharedMaterials = mats;
            renderer.shadowCastingMode = ShadowCastingMode.On;
            var col = go.AddComponent<MeshCollider>();
            col.sharedMesh = mf.sharedMesh;
            col.convex = false;
            return go;
        }

        /// <summary>v0.1.20: suit bay structure REMOVED at
        /// Tucker's request — the backplate/pylons/blue holo
        /// frame blocked the walkway and sightline from the
        /// chamber to the forge. Only the Mark I suit stand
        /// remains, flush against the chamber south wall,
        /// well clear of the forge path. Frame parts still
        /// reveal as the quest builds.</summary>
        private void BuildSuitBay(Transform w, Material rockDark,
            Material metal, Material holo)
        {
            // Low dark floor plate + stand only. No blue,
            // nothing tall, nothing in the way.
            Cylinder(w, new Vector3(-1.9f, 0.03f, 8.45f), 0.62f,
                0.06f, metal, collider: false);
            BuildSuitFrame(new Vector3(-1.9f, 0.06f, 8.5f), 180f);
            return;
#pragma warning disable CS0162 // old bay kept dormant below
            if (false)
            {
            Box(w, new Vector3(2.82f, 1.7f, 6.9f),
                new Vector3(0.18f, 3.4f, 1.7f), metal, true);
            foreach (float z in new[] { 6.02f, 7.78f })
            {
                Box(w, new Vector3(2.55f, 1.55f, z),
                    new Vector3(0.34f, 3.1f, 0.34f), metal, true);
                Box(w, new Vector3(2.36f, 1.9f, z),
                    new Vector3(0.05f, 2.2f, 0.08f), holo)
                    .GetComponent<Renderer>().shadowCastingMode =
                    ShadowCastingMode.Off;
            }
            Box(w, new Vector3(2.55f, 3.22f, 6.9f),
                new Vector3(0.4f, 0.3f, 2.1f), metal);
            Box(w, new Vector3(2.32f, 3.22f, 6.9f),
                new Vector3(0.05f, 0.09f, 1.7f), holo)
                .GetComponent<Renderer>().shadowCastingMode =
                ShadowCastingMode.Off;
            Cylinder(w, new Vector3(2.35f, 0.06f, 6.9f), 0.85f,
                0.12f, metal, collider: true);
            Torus(w, new Vector3(2.35f, 0.14f, 6.9f), 0.72f,
                0.025f, holo, new Vector3(90f, 0f, 0f),
                "BayRing").GetComponent<Renderer>()
                .shadowCastingMode = ShadowCastingMode.Off;
            PointLight(w, new Vector3(1.7f, 2.4f, 6.9f),
                new Color(0.55f, 0.85f, 1f), 0.55f, 6f);
            BuildSuitFrame(new Vector3(2.35f, 0.12f, 6.9f), -90f);
            }
#pragma warning restore CS0162
        }

        private void BuildCaveLegacy()
        {
            // v0.1.12: desaturated neutral grey-brown (was red-brown
            // clay) + lower base roughness for damp glints.
            // Smoothness base ~0.6-0.65 (roughness 0.35-0.45);
            // the PBR map modulates it to near-matte in
            // crevices so it reads damp, not plastic.
            Material rock = Mat(new Color(0.58f, 0.56f, 0.53f), 0.40f, 0f, 0f, "rock");
            Material rockDark = Mat(new Color(0.45f, 0.44f, 0.42f), 0.45f, 0f, 0f, "rock");
            Material floor = Mat(new Color(0.60f, 0.58f, 0.54f), 0.35f, 0f, 0f, "floor");
            Material crate = Mat(new Color(0.55f, 0.44f, 0.30f), 0.85f, 0f, 0f, "wood");
            Material metal = Mat(new Color(0.48f, 0.50f, 0.54f), 0.55f, 0.75f, 0f, "metal");
            Transform w = _world;

            // Floor + walls + ceiling: invisible colliders only
            // (v0.1.8). The visible cave is the procedural shell
            // built by BuildProceduralCave below; keeping the old
            // box colliders means gameplay bounds, quest anchors
            // and the roof-crack opening are byte-identical.
            Box(w, new Vector3(0f, -0.5f, 0f), new Vector3(31f, 1f, 27f), floor, true).GetComponent<Renderer>().enabled = false;
            Box(w, new Vector3(0f, 3.5f, 13.5f), new Vector3(31f, 8f, 1f), rock, true).GetComponent<Renderer>().enabled = false;
            Box(w, new Vector3(-15.5f, 3.5f, 0f), new Vector3(1f, 8f, 27f), rock, true).GetComponent<Renderer>().enabled = false;
            Box(w, new Vector3(15.5f, 3.5f, 0f), new Vector3(1f, 8f, 27f), rock, true).GetComponent<Renderer>().enabled = false;
            // North wall with 4-wide doorway.
            Box(w, new Vector3(-8.75f, 3.5f, -13.5f), new Vector3(13.5f, 8f, 1f), rock, true).GetComponent<Renderer>().enabled = false;
            Box(w, new Vector3(8.75f, 3.5f, -13.5f), new Vector3(13.5f, 8f, 1f), rock, true).GetComponent<Renderer>().enabled = false;
            Box(w, new Vector3(0f, 5.9f, -13.5f), new Vector3(4.2f, 3.2f, 1f), rock, true).GetComponent<Renderer>().enabled = false;
            // Ceiling slab colliders around the sun crack
            // (x -0.5..3.1, z 2.6..5.6) — shell has the same hole.
            Box(w, new Vector3(-8f, 7.2f, 0f), new Vector3(15f, 1f, 27f), rockDark, true).GetComponent<Renderer>().enabled = false;
            Box(w, new Vector3(9.3f, 7.2f, 0f), new Vector3(12.4f, 1f, 27f), rockDark, true).GetComponent<Renderer>().enabled = false;
            Box(w, new Vector3(1.3f, 7.2f, -5.45f), new Vector3(3.6f, 1f, 16.1f), rockDark, true).GetComponent<Renderer>().enabled = false;
            Box(w, new Vector3(1.3f, 7.2f, 9.55f), new Vector3(3.6f, 1f, 7.9f), rockDark, true).GetComponent<Renderer>().enabled = false;
            // Sky plug: collides (no Mark I burst escape), casts
            // no shadow. v0.1.9: renderer disabled so looking up
            // through the crack shows the real scattering sky,
            // sun disc and clouds instead of an emissive slab.
            GameObject plug = Box(w, new Vector3(1.3f, 8.15f, 4.1f),
                new Vector3(4.4f, 0.5f, 3.8f),
                Mat(new Color(0.78f, 0.87f, 1f), 1f, 0f, 1.7f), true);
            plug.GetComponent<Renderer>().enabled = false;
            plug.GetComponent<Renderer>().shadowCastingMode = ShadowCastingMode.Off;
            // Rim rocks dapple the sun patch edge.
            for (int i = 0; i < 18; i++)
            {
                float ang = i / 18f * Mathf.PI * 2f;
                Rock(w, new Vector3(
                    1.3f + Mathf.Cos(ang) * Random.Range(1.7f, 2.1f),
                    Random.Range(6.8f, 7.35f),
                    4.1f + Mathf.Sin(ang) * Random.Range(1.4f, 1.8f)),
                    Random.Range(0.34f, 0.6f), i % 2 == 0 ? rockDark : rock,
                    0.62f, castShadow: true);
            }
            for (int i = 0; i < 6; i++)
            {
                float ang = i / 6f * Mathf.PI * 2f + 0.35f;
                Rock(w, new Vector3(
                    1.3f + Mathf.Cos(ang) * Random.Range(2.7f, 3.3f), 7.8f,
                    4.1f + Mathf.Sin(ang) * Random.Range(2.4f, 3f)),
                    Random.Range(0.7f, 1.1f), rockDark, 0.65f, castShadow: true);
            }
            Box(w, new Vector3(3.5f, 6.85f, 5.9f), new Vector3(1.7f, 0.35f, 1.3f),
                rockDark, false, new Vector3(11f, 26f, 8f));
            // Soft spot pool along the sun direction.
            var spotGo = new GameObject("SunSpot");
            spotGo.transform.SetParent(w, false);
            spotGo.transform.position = new Vector3(1.3f, 6.8f, 4.1f);
            spotGo.transform.rotation = Quaternion.LookRotation(
                new Vector3(0.355f, -0.743f, -0.567f).normalized);
            var spot = spotGo.AddComponent<Light>();
            spot.type = LightType.Spot;
            spot.color = new Color(1f, 0.93f, 0.78f);
            spot.intensity = HdrpActive ? 20000f : 1.35f;
            HdrpLightVolumetrics(spot, 1.2f);
            spot.range = 16f;
            spot.spotAngle = 38f;
            // v0.1.12: soft shadows from the crack spot so rim
            // rocks/stalactites carve the pool edge; penumbra
            // via shadow strength + PCF. Follows day cycle.
            spot.shadows = LightShadows.Soft;
            spot.shadowStrength = 0.65f;
            spot.shadowBias = 0.05f;
            spot.shadowNormalBias = 0.4f;
            spot.shadowNearPlane = 0.3f;
            _sunSpot = spot; // day/night fades it with the shaft
            // Crepuscular rays through the crack (v0.1.6) + the
            // dust motes drifting inside them.
            BuildLightShaft(w);
            _shaftDust = MakeParticles(w, new Vector3(2.9f, 3.35f, 1.55f),
                new Color(1f, 0.94f, 0.80f, 0.55f), 0.045f, 9f, 0.06f, 110, 40f);
            // Fake-GI bounce (v0.1.12): warm large-range fills
            // simulating sconce/forge light bouncing off walls
            // into corners and under props — kills crushed
            // blacks without baked lightmaps (world is code-built
            // and shipped via updater, so no bake is possible).
            // Three high, two low near the forge/workbench ends.
            // pixelLightCount Medium raised 8 -> 10 for these;
            // F2 Low disables them (ambient slate fill remains).
            foreach (Vector3 p in new[]
            {
                new Vector3(-7.5f, 5.9f, -3f), new Vector3(7.5f, 5.9f, -3f),
                new Vector3(0f, 5.9f, 7.5f)
            })
                _bounceLights.Add(PointLight(w, p,
                    new Color(1f, 0.82f, 0.62f),
                    HdrpActive ? 1.60f : 0.60f, 25f));
            foreach (Vector3 p in new[]
            {
                new Vector3(10.5f, 1.2f, -6.5f),  // forge bounce
                new Vector3(-8.5f, 1.2f, -8.5f)   // workbench bounce
            })
                _bounceLights.Add(PointLight(w, p,
                    new Color(1f, 0.74f, 0.50f),
                    HdrpActive ? 1.20f : 0.45f, 18f));

            // Procedural cave shell (v0.1.8): noise-displaced
            // wall/ceiling/floor meshes replace the old primitive
            // slabs + wall-rock decor.
            BuildProceduralCave(w, rock, rockDark, floor);

            // Stalactites / stalagmites.
            for (int i = 0; i < 40; i++)
            {
                float h = Random.Range(0.9f, 2.9f);
                float x = Random.Range(-14f, 14f), z = Random.Range(-12f, 12f);
                if (x > -1.2f && x < 3.8f && z > 1.9f && z < 6.3f) continue;
                DisplacedCone(w, new Vector3(x, 6.95f - h * 0.5f, z),
                    Random.Range(0.3f, 0.55f), h, rockDark, true, i * 1.37f);
            }
            for (int i = 0; i < 20; i++)
            {
                float h = Random.Range(0.6f, 2.0f);
                float x = Random.Range(-14f, 14f), z = Random.Range(-12f, 12f);
                if (Mathf.Abs(x) < 3f && z < 2f) continue; // keep door path clear
                DisplacedCone(w, new Vector3(x, h * 0.5f, z),
                    Random.Range(0.35f, 0.65f), h, rock, false, i * 2.11f);
                _stalagmiteBases.Add(new Vector3(x, 0f, z));
            }
            // Two free-standing pillars (collide).
            foreach (Vector3 p in new[]
                { new Vector3(-4.5f, 0f, 2.5f), new Vector3(8.5f, 0f, -4.5f) })
            {
                Rock(w, p + Vector3.up * 3.4f, 1.5f, rock, 2.4f, castShadow: true);
                var colGo = new GameObject("PillarCollider");
                colGo.transform.SetParent(w, false);
                colGo.transform.position = p + Vector3.up * 3.5f;
                var col = colGo.AddComponent<CapsuleCollider>();
                col.radius = 1.25f;
                col.height = 7f;
            }
            // Rubble.
            for (int i = 0; i < 40; i++)
                Rock(w, new Vector3(Random.Range(-14f, 14f), 0.12f,
                    Random.Range(-12f, 12f)), Random.Range(0.14f, 0.42f),
                    i % 2 == 0 ? rock : rockDark, 0.6f);

            // Hanging work lamps.
            foreach (Vector3 p in new[]
            {
                new Vector3(0f, 5.6f, -6f), new Vector3(-8f, 5.4f, 2f),
                new Vector3(8f, 5.4f, 2f), new Vector3(0f, 5.6f, 8f),
                new Vector3(-9f, 5.4f, -9f)
            })
            {
                Cylinder(w, p + Vector3.up * 0.8f, 0.025f, 1.6f,
                    Mat(new Color(0.1f, 0.1f, 0.1f), 0.8f));
                Cone(w, p + Vector3.up * 0.16f, 0.3f, 0.24f,
                    Mat(new Color(0.30f, 0.32f, 0.34f), 0.5f, 0.8f, 0f, "metal"),
                    pointDown: false);
                Sphere(w, p, 0.14f,
                    Mat(new Color(1f, 0.85f, 0.55f), 0.3f, 0f, 2.0f))
                    .GetComponent<Renderer>().shadowCastingMode =
                    ShadowCastingMode.Off; // glowing bulb casts nothing
                PointLight(w, p + Vector3.down * 0.3f,
                    new Color(1f, 0.82f, 0.55f), 1.60f, 13f);
            }

            BuildForge();
            BuildWorkbench(CaveBenchPos - Vector3.up, 0f);
            BuildSuitFrame(new Vector3(-2.6f, 0f, -10.1f));

            // Generator (west wall) + hum.
            PlaceModel(w, new Vector3(-13.5f, 0f, -0.6f),
                "machine_generator", 2.1f, 90f, spaceKit: true);
            _audio.MakeLoop("hum_loop", new Vector3(-13.5f, 1f, -0.6f), 0.35f, 12f);
            // Crystals in the corners.
            PlaceModel(w, new Vector3(-13.7f, 0f, 12.1f), "rock_crystals", 2.4f, 40f, true);
            PlaceModel(w, new Vector3(13.9f, 0f, -12.2f), "rock_crystals", 2.0f, 137f, true);
            PlaceModel(w, new Vector3(-14f, 0f, -12.3f), "rock_crystals", 1.7f, 240f, true);
            PointLight(w, new Vector3(-13.4f, 0.8f, 11.8f),
                new Color(0.45f, 0.80f, 1f), 0.5f, 5f);
            // Chest, crates, cot + bedroll, shelves.
            PlaceModel(w, new Vector3(-6.1f, 0f, 12.15f), "chest", 3.2f, 9f);
            PlaceModel(w, new Vector3(10.8f, 0f, -9.7f), "box", 3.0f, 17f);
            PlaceModel(w, new Vector3(10.75f, 0.75f, -9.65f), "box", 2.3f, 43f);
            Box(w, new Vector3(5f, 0.35f, 10.9f), new Vector3(2.2f, 0.18f, 1.1f),
                crate, true);
            PlaceModel(w, new Vector3(5f, 0.53f, 10.9f), "bedroll", 3.3f, 83f);
            foreach (float sx in new[] { -11f, 11.5f })
            {
                for (int shelf = 0; shelf < 3; shelf++)
                    Box(w, new Vector3(sx, 0.7f + shelf * 0.85f, 12.6f),
                        new Vector3(3.4f, 0.09f, 0.7f), crate, shelf == 0);
                for (int i = 0; i < 5; i++)
                    Box(w, new Vector3(sx + Random.Range(-1.4f, 1.4f),
                        1.0f + Random.Range(0, 3) * 0.85f, 12.6f),
                        Vector3.one * Random.Range(0.3f, 0.5f),
                        i % 2 == 0 ? crate : metal);
            }
            // Cave drums.
            foreach (Vector3 p in new[]
            {
                new Vector3(13.8f, 0f, 8.6f), new Vector3(12.9f, 0f, 9.4f),
                new Vector3(-13.8f, 0f, -8.8f), new Vector3(-12.9f, 0f, -9.6f),
                new Vector3(13.9f, 0f, -3.5f), new Vector3(-13.9f, 0f, 4.5f)
            })
                PlaceModel(w, p, "barrel", 4.2f, Random.Range(0f, 360f), true);

            // The steel door + warning lamp.
            _door = Box(w, new Vector3(0f, 2.15f, -13.5f),
                new Vector3(4f, 4.3f, 0.5f),
                Mat(new Color(0.42f, 0.44f, 0.48f), 0.55f, 0.7f, 0f, "metal"),
                true, name: "SteelDoor");
            _doorRenderer = _door.GetComponent<Renderer>();
            Box(w, new Vector3(0f, 4.62f, -13.1f), new Vector3(0.5f, 0.28f, 0.22f),
                Mat(new Color(0.16f, 0.16f, 0.18f), 0.6f, 0.6f));
            Sphere(w, new Vector3(0f, 4.62f, -12.95f), 0.09f,
                Mat(new Color(1f, 0.25f, 0.15f), 0.3f, 0f, 2.2f))
                .GetComponent<Renderer>().shadowCastingMode =
                ShadowCastingMode.Off; // warning lamp lens
            _doorAlarmLight = PointLight(w, new Vector3(0f, 4.6f, -12.6f),
                new Color(1f, 0.3f, 0.18f), 0f, 8f);

            // Set dressing (v0.1.12): puddles, dirt patches,
            // rubble/scree, power cables.
            BuildSetDressing(w, rock, rockDark);

            // Wall sconces around the cave + tunnel (v0.1.8).
            BuildWallLights(w);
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
            float disp = 0.08f + CaveNoise(u, y, seed) * 0.42f;
            disp *= 0.30f + 0.70f * Mathf.SmoothStep(0f, 1f,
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

        private GameObject ShellPiece(Transform w, Mesh mesh,
            Material mat, string name, bool castShadow)
        {
            var go = new GameObject(name);
            go.transform.SetParent(w, false);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = go.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = mat;
            // TwoSided: the shell is a single inward-facing skin;
            // the sun above the ceiling must still see it in the
            // shadow map or light leaks through the roof.
            renderer.shadowCastingMode = castShadow
                ? ShadowCastingMode.TwoSided : ShadowCastingMode.Off;
            renderer.receiveShadows = true;
            return go;
        }

        /// <summary>Procedural cave geometry (v0.1.8): the visible
        /// cave is generated meshes, not primitives — four
        /// noise-displaced wall panels, a displaced ceiling with a
        /// real hole at the roof crack (x -0.5..3.1, z 2.6..5.6,
        /// unchanged so the sun/shaft/patch still line up), and a
        /// gently undulating floor that stays flat under the
        /// workshop anchors. Rectangular footprint matches the old
        /// cave (x +-15, z +-13) so forge/bench/shelves/crystals
        /// still fit; invisible box colliders (BuildCave) keep
        /// gameplay bounds identical. ~11.7k tris total.</summary>
        private void BuildProceduralCave(Transform w, Material rock,
            Material rockDark, Material floor)
        {
            // UVs in world units /9 (material texture scale is 3,
            // so the grain repeats roughly every 3 m).
            System.Func<float, float, Vector2> wallUv =
                (u, v) => new Vector2(u * 30f / 9f, v * 7.3f / 9f);
            System.Func<float, float, Vector2> sideUv =
                (u, v) => new Vector2(u * 26f / 9f, v * 7.3f / 9f);

            // South wall (z=+13, faces -z: flip).
            ShellPiece(w, GridMesh(56, 12,
                (u, v) =>
                {
                    float x = Mathf.Lerp(-15f, 15f, u), y = v * 7.3f;
                    return new Vector3(x, y,
                        13f - CaveWallDisp(x, y, SeedSouth, 15f));
                }, wallUv, null, flip: true), rock, "CaveWallSouth", true);
            // North wall (z=-13, faces +z), doorway hole for the
            // steel door (4 wide, 4.3 tall at x=0).
            ShellPiece(w, GridMesh(56, 12,
                (u, v) =>
                {
                    float x = Mathf.Lerp(-15f, 15f, u), y = v * 7.3f;
                    return new Vector3(x, y,
                        -13f + CaveWallDisp(x, y, SeedNorth, 15f));
                }, wallUv,
                (u, v) => Mathf.Abs(Mathf.Lerp(-15f, 15f, u)) < 2.05f
                    && v * 7.3f < 4.35f,
                flip: false), rock, "CaveWallNorth", true);
            // West wall (x=-15, faces +x: flip).
            ShellPiece(w, GridMesh(48, 12,
                (u, v) =>
                {
                    float z = Mathf.Lerp(-13f, 13f, u), y = v * 7.3f;
                    return new Vector3(
                        -15f + CaveWallDisp(z, y, SeedWest, 13f), y, z);
                }, sideUv, null, flip: true), rock, "CaveWallWest", true);
            // East wall (x=+15, faces -x).
            ShellPiece(w, GridMesh(48, 12,
                (u, v) =>
                {
                    float z = Mathf.Lerp(-13f, 13f, u), y = v * 7.3f;
                    return new Vector3(
                        15f - CaveWallDisp(z, y, SeedEast, 13f), y, z);
                }, sideUv, null, flip: false), rock, "CaveWallEast", true);

            // Ceiling (faces down), displaced downward, real hole
            // at the crack; displacement fades near the crack rim
            // and the perimeter so it meets the walls.
            ShellPiece(w, GridMesh(48, 42,
                (u, v) =>
                {
                    float x = Mathf.Lerp(-15f, 15f, u);
                    float z = Mathf.Lerp(-13f, 13f, v);
                    float dx = Mathf.Max(0f,
                        Mathf.Max(-0.5f - x, x - 3.1f));
                    float dz = Mathf.Max(0f,
                        Mathf.Max(2.6f - z, z - 5.6f));
                    float crackFade = Mathf.SmoothStep(0f, 1f,
                        Mathf.Clamp01(
                            Mathf.Sqrt(dx * dx + dz * dz) / 1.6f));
                    float edgeFade = Mathf.SmoothStep(0f, 1f,
                        Mathf.Clamp01(Mathf.Min(15f - Mathf.Abs(x),
                            13f - Mathf.Abs(z)) / 2f));
                    float y = 7.05f - CaveNoise(x, z, 71.7f) * 0.5f
                        * crackFade * (0.25f + 0.75f * edgeFade);
                    return new Vector3(x, y, z);
                },
                (u, v) => new Vector2(u * 30f / 9f, v * 26f / 9f),
                (u, v) =>
                {
                    float x = Mathf.Lerp(-15f, 15f, u);
                    float z = Mathf.Lerp(-13f, 13f, v);
                    return x > -0.55f && x < 3.15f
                        && z > 2.55f && z < 5.65f;
                },
                flip: false), rockDark, "CaveCeiling", true);

            // Floor (faces up: flip), gentle undulation that fades
            // to flat under the central workshop area.
            ShellPiece(w, GridMesh(40, 34,
                (u, v) =>
                {
                    float x = Mathf.Lerp(-15f, 15f, u);
                    float z = Mathf.Lerp(-13f, 13f, v);
                    float edge = Mathf.SmoothStep(0f, 1f,
                        Mathf.Clamp01((Mathf.Max(Mathf.Abs(x) / 15f,
                            Mathf.Abs(z) / 13f) - 0.55f) / 0.4f));
                    float y = -0.02f + CaveNoise(x, z, 97.3f)
                        * 0.10f * edge;
                    return new Vector3(x, y, z);
                },
                (u, v) => new Vector2(u * 30f / 9f, v * 26f / 9f),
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


        // --------------------------------------- set dressing (v0.1.12)

        /// <summary>Irregular flat disc mesh (puddle / dirt patch):
        /// noise-wobbled rim so it never reads as a perfect circle.
        /// UVs are planar 0..1 for the decal alpha texture.</summary>
        private static Mesh DiscMesh(float radius, float seed)
        {
            const int seg = 26;
            var verts = new List<Vector3> { Vector3.zero };
            var uvs = new List<Vector2> { new Vector2(0.5f, 0.5f) };
            var tris = new List<int>();
            for (int i = 0; i <= seg; i++)
            {
                float a = i / (float)seg * Mathf.PI * 2f;
                float r = radius * (0.72f + CaveNoise(
                    Mathf.Cos(a) * 1.4f + seed,
                    Mathf.Sin(a) * 1.4f, seed) * 0.55f);
                verts.Add(new Vector3(Mathf.Cos(a) * r, 0f,
                    Mathf.Sin(a) * r));
                uvs.Add(new Vector2(
                    0.5f + Mathf.Cos(a) * 0.5f,
                    0.5f + Mathf.Sin(a) * 0.5f));
            }
            for (int i = 1; i <= seg; i++)
            {
                tris.Add(0); tris.Add(i + 1); tris.Add(i);
            }
            var mesh = new Mesh { name = "Disc" };
            mesh.SetVertices(verts);
            mesh.SetUVs(0, uvs);
            mesh.SetTriangles(tris, 0);
            mesh.RecalculateNormals();
            mesh.RecalculateTangents();
            mesh.RecalculateBounds();
            return mesh;
        }

        /// <summary>Radial blotch alpha for dirt/gravel decals:
        /// opaque-ish centre dissolving into noise at the rim.</summary>
        private Texture2D DecalTexture()
        {
            Texture2D tex;
            if (_texCache.TryGetValue("decal", out tex)) return tex;
            tex = new Texture2D(128, 128, TextureFormat.RGBA32, true)
            {
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Trilinear,
                name = "decal_blotch"
            };
            var pixels = new Color[128 * 128];
            for (int y = 0; y < 128; y++)
            for (int x = 0; x < 128; x++)
            {
                float dx = x / 127f * 2f - 1f;
                float dy = y / 127f * 2f - 1f;
                float r = Mathf.Sqrt(dx * dx + dy * dy);
                float n = Mathf.PerlinNoise(x * 0.09f, y * 0.09f);
                float a = Mathf.Clamp01((1f - r) * 2.2f)
                    * (0.45f + 0.55f * n);
                pixels[y * 128 + x] = new Color(1f, 1f, 1f, a);
            }
            tex.SetPixels(pixels);
            tex.Apply();
            _texCache["decal"] = tex;
            return tex;
        }

        /// <summary>Low-poly displaced pebble (~70 tris) merged
        /// many times into one rubble mesh — one draw call for
        /// all scree instead of hundreds of rock objects.</summary>
        private static void AddPebble(List<Vector3> verts,
            List<Vector2> uvs, List<int> tris, Vector3 pos,
            float radius, float seed)
        {
            const int seg = 7, rings = 5;
            float rot = seed * 2.39f;
            float cosR = Mathf.Cos(rot), sinR = Mathf.Sin(rot);
            for (int r = 0; r < rings; r++)
            for (int i = 0; i < seg; i++)
            {
                // Quad corners on a squashed, noise-displaced
                // sphere; flat-shaded by unshared vertices.
                Vector3[] corner = new Vector3[4];
                for (int k = 0; k < 4; k++)
                {
                    int ii = i + (k == 1 || k == 2 ? 1 : 0);
                    int rr = r + (k >= 2 ? 1 : 0);
                    float phi = rr / (float)rings * Mathf.PI;
                    float theta = ii / (float)seg * Mathf.PI * 2f;
                    float disp = 0.75f + CaveNoise(
                        Mathf.Cos(theta) * 1.2f + seed,
                        phi * 1.3f, seed) * 0.55f;
                    var v = new Vector3(
                        Mathf.Sin(phi) * Mathf.Cos(theta),
                        Mathf.Cos(phi) * 0.62f,
                        Mathf.Sin(phi) * Mathf.Sin(theta))
                        * radius * disp;
                    corner[k] = pos + new Vector3(
                        v.x * cosR - v.z * sinR, v.y,
                        v.x * sinR + v.z * cosR);
                }
                int b = verts.Count;
                verts.Add(corner[0]); verts.Add(corner[1]);
                verts.Add(corner[2]); verts.Add(corner[3]);
                for (int k = 0; k < 4; k++)
                    uvs.Add(new Vector2(
                        (pos.x + corner[k].x) * 0.3f,
                        (pos.z + corner[k].z) * 0.3f));
                // Winding verified numerically (outward normals).
                tris.Add(b); tris.Add(b + 1); tris.Add(b + 2);
                tris.Add(b + 1); tris.Add(b + 3); tris.Add(b + 2);
            }
        }

        /// <summary>Thick power cable: tube mesh along a
        /// Catmull-Rom path hugging the floor, slight sag between
        /// waypoints. Ties props to the environment.</summary>
        private void BuildCable(Transform w, Vector3[] points,
            Material mat)
        {
            var samples = new List<Vector3>();
            for (int i = 0; i < points.Length - 1; i++)
            {
                Vector3 p0 = points[Mathf.Max(0, i - 1)];
                Vector3 p1 = points[i];
                Vector3 p2 = points[i + 1];
                Vector3 p3 = points[Mathf.Min(
                    points.Length - 1, i + 2)];
                for (int s = 0; s < 10; s++)
                {
                    float t = s / 10f;
                    Vector3 pos = 0.5f * ((2f * p1)
                        + (-p0 + p2) * t
                        + (2f * p0 - 5f * p1 + 4f * p2 - p3) * t * t
                        + (-p0 + 3f * p1 - 3f * p2 + p3) * t * t * t);
                    pos.y = Mathf.Max(0.055f, pos.y
                        - Mathf.Sin(t * Mathf.PI) * 0.05f);
                    samples.Add(pos);
                }
            }
            samples.Add(points[points.Length - 1]);
            const int seg = 6;
            const float radius = 0.045f;
            var verts = new List<Vector3>();
            var uvs = new List<Vector2>();
            var tris = new List<int>();
            for (int i = 0; i < samples.Count; i++)
            {
                Vector3 tangent = (samples[Mathf.Min(
                        samples.Count - 1, i + 1)]
                    - samples[Mathf.Max(0, i - 1)]).normalized;
                Vector3 side = Vector3.Cross(
                    Vector3.up, tangent).normalized;
                if (side.sqrMagnitude < 0.01f) side = Vector3.right;
                Vector3 up = Vector3.Cross(tangent, side);
                for (int j = 0; j <= seg; j++)
                {
                    float a = j / (float)seg * Mathf.PI * 2f;
                    verts.Add(samples[i]
                        + (side * Mathf.Cos(a)
                            + up * Mathf.Sin(a)) * radius);
                    uvs.Add(new Vector2(j / (float)seg, i * 0.2f));
                }
            }
            for (int i = 0; i < samples.Count - 1; i++)
            for (int j = 0; j < seg; j++)
            {
                int a = i * (seg + 1) + j;
                int b = a + seg + 1;
                // Winding verified numerically (outward normals).
                tris.Add(a); tris.Add(a + 1); tris.Add(b);
                tris.Add(b); tris.Add(a + 1); tris.Add(b + 1);
            }
            var mesh = new Mesh { name = "Cable" };
            mesh.SetVertices(verts);
            mesh.SetUVs(0, uvs);
            mesh.SetTriangles(tris, 0);
            mesh.RecalculateNormals();
            mesh.RecalculateTangents();
            mesh.RecalculateBounds();
            var go = new GameObject("Cable");
            go.transform.SetParent(w, false);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = go.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = mat;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
        }

        /// <summary>Floor breakup + set dressing (v0.1.12):
        /// reflective puddles (one under the sun shaft), dirt/
        /// gravel decal patches, merged rubble/scree hiding every
        /// stalagmite and wall-base seam, and floor power cables
        /// connecting generator -> workbench -> suit frame,
        /// forge -> crates, cot -> chest. All deterministic
        /// placement (seeded noise, no Random) so the cave is
        /// identical every launch. No colliders.</summary>
        private void BuildSetDressing(Transform w, Material rock,
            Material rockDark)
        {
            // Puddles: near-mirror smoothness, dark blue-grey,
            // faint ripple normal — they pick up the reflection
            // probe, sconces and the shaft.
            Material puddle = Mat(new Color(0.045f, 0.06f, 0.08f),
                0.05f, 0f);
            if (HdrpActive)
            {
                puddle.SetTexture("_NormalMap",
                    NormalTexture("floor"));
                puddle.SetFloat("_NormalScale", 0.12f);
            }
            else
            {
                puddle.SetTexture("_BumpMap",
                    NormalTexture("floor"));
                puddle.SetFloat("_BumpScale", 0.12f);
            }
            puddle.EnableKeyword("_NORMALMAP");
            var puddles = new[]
            {
                (new Vector3(1.7f, 0.22f, 3.85f), 1.1f), // shaft pool
                (new Vector3(-1.2f, 0.22f, -2.5f), 0.9f),
                (new Vector3(0.8f, 0.22f, -9.3f), 1.0f),
                (new Vector3(-9.14f, 0.22f, -9.3f), 1.1f),
                (new Vector3(9.14f, 0.22f, -9.3f), 1.1f),
                (new Vector3(-0.6f, 0.22f, 7.6f), 0.8f),
            };
            for (int i = 0; i < puddles.Length; i++)
            {
                var go = new GameObject("Puddle");
                go.transform.SetParent(w, false);
                go.transform.localPosition = puddles[i].Item1;
                go.AddComponent<MeshFilter>().sharedMesh =
                    DiscMesh(puddles[i].Item2, i * 3.7f + 1f);
                var renderer = go.AddComponent<MeshRenderer>();
                renderer.sharedMaterial = puddle;
                renderer.shadowCastingMode = ShadowCastingMode.Off;
                renderer.receiveShadows = true;
            }

            // Dirt / gravel patches: transparent decal discs
            // just above the floor (floor centre is flat at
            // y=-0.02; patches stay off the undulating rim).
            Shader dirtShader = HdrpActive
                ? Shader.Find("HDRP/Lit") : null;
            Material dirt = new Material(dirtShader != null
                ? dirtShader : Shader.Find("Standard"));
            if (dirtShader != null)
            {
                dirt.SetColor("_BaseColor",
                    new Color(0.16f, 0.13f, 0.10f, 0.85f));
                dirt.SetTexture("_BaseColorMap", DecalTexture());
                dirt.SetFloat("_SurfaceType", 1f);
                dirt.SetFloat("_BlendMode", 0f);
                dirt.SetFloat("_TransparentDepthWrite", 0f);
                dirt.SetFloat("_Smoothness", 0.25f);
                dirt.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
                dirt.renderQueue = 2990;
            }
            dirt.color = new Color(0.16f, 0.13f, 0.10f, 0.85f);
            dirt.SetFloat("_Mode", 3f);
            dirt.SetInt("_SrcBlend", (int)BlendMode.SrcAlpha);
            dirt.SetInt("_DstBlend",
                (int)BlendMode.OneMinusSrcAlpha);
            dirt.SetInt("_ZWrite", 0);
            dirt.DisableKeyword("_ALPHATEST_ON");
            dirt.EnableKeyword("_ALPHABLEND_ON");
            dirt.DisableKeyword("_ALPHAPREMULTIPLY_ON");
            dirt.mainTexture = DecalTexture();
            dirt.renderQueue = 2990;
            for (int i = 0; i < 16; i++)
            {
                float x = -2.2f + CaveNoise(i * 1.31f, 4f, 61f) * 4.4f;
                float z = -12f + CaveNoise(7f, i * 1.73f, 67f) * 20f;
                var go = new GameObject("DirtPatch");
                go.transform.SetParent(w, false);
                go.transform.localPosition = new Vector3(x, 0.212f, z);
                go.transform.localRotation = Quaternion.Euler(
                    0f, i * 47f, 0f);
                go.AddComponent<MeshFilter>().sharedMesh =
                    DiscMesh(0.9f + CaveNoise(i, 2f, 71f) * 1.5f,
                        i * 5.3f);
                var renderer = go.AddComponent<MeshRenderer>();
                renderer.sharedMaterial = dirt;
                renderer.shadowCastingMode = ShadowCastingMode.Off;
                renderer.receiveShadows = true;
            }

            // Rubble/scree: one merged mesh. Clusters ring every
            // stalagmite base (hiding the hard seam), both
            // pillars, and lines along the wall bases.
            var verts = new List<Vector3>();
            var uvs = new List<Vector2>();
            var tris = new List<int>();
            int pebble = 0;
            foreach (Vector3 basePos in _stalagmiteBases)
                for (int i = 0; i < 6; i++)
                {
                    float a = i / 6f * Mathf.PI * 2f
                        + CaveNoise(pebble, 1f, 83f) * 1.2f;
                    float dist = 0.45f
                        + CaveNoise(pebble, 3f, 89f) * 0.55f;
                    AddPebble(verts, uvs, tris,
                        basePos + new Vector3(Mathf.Cos(a) * dist,
                            0.03f, Mathf.Sin(a) * dist),
                        0.10f + CaveNoise(pebble, 5f, 97f) * 0.16f,
                        pebble * 1.13f);
                    pebble++;
                }
            // Scree along the tunnel wall bases (v0.1.16).
            for (int i = 0; i < 64; i++)
            {
                float t = i / 64f;
                float along = -12.5f + (t * 2f % 1f) * 21f;
                float jitter = 0.25f
                    + CaveNoise(pebble, 6f, 103f) * 0.55f;
                Vector3 pos = i % 2 == 0
                    ? new Vector3(-2.75f + jitter, 0.23f, along)
                    : new Vector3(2.75f - jitter, 0.23f, along);
                AddPebble(verts, uvs, tris, pos,
                    0.09f + CaveNoise(pebble, 8f, 107f) * 0.18f,
                    pebble * 0.97f);
                pebble++;
            }
            var rubbleMesh = new Mesh { name = "Rubble" };
            rubbleMesh.SetVertices(verts);
            rubbleMesh.SetUVs(0, uvs);
            rubbleMesh.SetTriangles(tris, 0);
            rubbleMesh.RecalculateNormals();
            rubbleMesh.RecalculateTangents();
            rubbleMesh.RecalculateBounds();
            var rubble = new GameObject("Rubble");
            rubble.transform.SetParent(w, false);
            rubble.AddComponent<MeshFilter>().sharedMesh = rubbleMesh;
            var rubbleRenderer = rubble.AddComponent<MeshRenderer>();
            rubbleRenderer.sharedMaterial = rockDark;
            rubbleRenderer.shadowCastingMode = ShadowCastingMode.Off;
            rubbleRenderer.receiveShadows = true;

            // Power cables tying the base together (v0.1.16):
            // generator -> bench -> suit bay, forge -> crates,
            // bench -> crossroads door control.
            Material cable = Mat(new Color(0.05f, 0.05f, 0.06f),
                0.35f, 0.1f);
            BuildCable(w, new[]
            {
                new Vector3(-6.0f, 0.35f, 5.2f),  // generator
                new Vector3(-4.2f, 0.26f, 4.6f),
                new Vector3(-2.9f, 0.26f, 2.6f),
                new Vector3(-2.6f, 0.3f, 0.9f),   // workbench
            }, cable);
            BuildCable(w, new[]
            {
                new Vector3(-1.9f, 0.26f, 1.2f),  // workbench
                new Vector3(0.2f, 0.26f, 3.2f),
                new Vector3(1.6f, 0.26f, 5.6f),
                new Vector3(-1.9f, 0.3f, 8.3f),  // suit stand
            }, cable);
            BuildCable(w, new[]
            {
                new Vector3(5.6f, 0.3f, 5.4f),    // forge
                new Vector3(3.6f, 0.26f, 4.4f),
                new Vector3(-1.6f, 0.26f, 8.1f), // suit stand
            }, cable);
            BuildCable(w, new[]
            {
                new Vector3(-2.4f, 0.26f, -0.6f), // bench
                new Vector3(-1.8f, 0.26f, -4.5f),
                new Vector3(-1.4f, 0.26f, -8.6f),
                new Vector3(-1.2f, 0.3f, -12.8f), // door control
            }, cable);
        }

        /// <summary>One-shot baked-style reflection probe
        /// (v0.1.12) at cave centre with box projection, rendered
        /// once after the world is built: damp rock, puddles and
        /// monitors reflect the actual cave (sconces, shaft,
        /// forge) instead of a generic sky. 128px, HDR, no
        /// per-frame cost. Wrapped so a probe failure can never
        /// block boot — materials just fall back to sky
        /// reflections.</summary>
        private void BuildReflectionProbe()
        {
            try
            {
                var go = new GameObject("CaveReflectionProbe");
                go.transform.SetParent(_world, false);
                go.transform.localPosition = new Vector3(0f, 2.2f, -2f);
                var probe = go.AddComponent<ReflectionProbe>();
                probe.mode = ReflectionProbeMode.Realtime;
                probe.refreshMode =
                    ReflectionProbeRefreshMode.ViaScripting;
                probe.timeSlicingMode =
                    ReflectionProbeTimeSlicingMode.NoTimeSlicing;
                probe.resolution = 128;
                probe.hdr = true;
                probe.boxProjection = true;
                probe.size = new Vector3(26f, 4.2f, 26f);
                probe.center = Vector3.zero;
                probe.intensity = 0.85f;
                probe.nearClipPlane = 0.3f;
                probe.farClipPlane = 60f;
                probe.RenderProbe();
            }
            catch (System.Exception)
            {
                // Sky reflections remain; never block boot.
            }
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
            // (wall point, inward direction)
            var spots = new[]
            {
                // v0.1.16 tunnel base walls (inner faces
                // x +-~2.9 hall/chamber, nooks, cross arms),
                // round-robin so F2 Low half still covers.
                (new Vector3(-2.85f, 2.5f, -3f), Vector3.right),
                (new Vector3(2.85f, 2.5f, 1.5f), Vector3.left),
                (new Vector3(-2.85f, 2.5f, 5.0f), Vector3.right),
                (new Vector3(2.85f, 2.5f, -5.5f), Vector3.left),
                (new Vector3(-4.07f, 2.5f, -10.95f),
                    Vector3.forward),
                (new Vector3(4.07f, 2.5f, -7.65f), Vector3.back),
                (new Vector3(-11.9f, 2.5f, -9.3f), Vector3.right),
                (new Vector3(11.9f, 2.5f, -9.3f), Vector3.left),
                // Escape tunnel walls (inner faces x +-4).
                (new Vector3(-4f, 2.6f, -19.5f), Vector3.right),
                (new Vector3(4f, 2.6f, -27.5f), Vector3.left),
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
                    new Color(1f, 0.68f, 0.36f), 1.70f, 11f));
            }
        }

        private void BuildForge(Vector3 origin = default(Vector3),
            float rotY = 0f)
        {
            // v0.1.16: forge authored in local space (mouth
            // facing -X), placed by origin/rotation. Default
            // origin = old cave east wall (legacy cave).
            if (origin == default(Vector3))
                origin = new Vector3(13.9f, 0f, -6.5f);
            var forgeGo = new GameObject("Forge");
            forgeGo.transform.SetParent(_world, false);
            forgeGo.transform.position = origin;
            forgeGo.transform.rotation =
                Quaternion.Euler(0f, rotY, 0f);
            Transform w = forgeGo.transform;
            Material stone = Mat(new Color(0.33f, 0.32f, 0.30f),
                0.7f, 0f, 0f, "rock");
            Material metal = Mat(new Color(0.36f, 0.37f, 0.40f),
                0.5f, 0.85f, 0f, "metal");
            Box(w, new Vector3(0f, 0.75f, 0f),
                new Vector3(2.2f, 1.5f, 2.6f), stone, true);
            Box(w, new Vector3(-0.3f, 1.15f, 0f),
                new Vector3(1.4f, 0.7f, 2.0f),
                Mat(new Color(0.12f, 0.10f, 0.09f), 1f));
            Cone(w, new Vector3(0f, 2.3f, 0f), 1.5f, 1.6f, metal,
                pointDown: false);
            Cylinder(w, new Vector3(0f, 3.1f, 0f), 0.42f, 1.8f,
                metal);
            for (int i = 0; i < 9; i++)
                Sphere(w, new Vector3(
                    -1.05f + Random.Range(-0.3f, 0.3f),
                    1.35f + Random.Range(0f, 0.18f),
                    Random.Range(-0.75f, 0.75f)),
                    Random.Range(0.13f, 0.22f),
                    Mat(new Color(1f, 0.45f, 0.12f), 0.6f, 0f, 2.0f));
            // CPU fire fallback + GPU fire (v0.1.9); GPU sim
            // is world-space, so it gets the world position.
            ParticleSystem cpuFlames = MakeParticles(w,
                new Vector3(-1.15f, 1.55f, 0f),
                new Color(1f, 0.6f, 0.2f, 0.8f), 0.18f, 0.8f,
                1.4f, 90, 22f);
            ParticleSystem cpuSparks = MakeParticles(w,
                new Vector3(-1.15f, 1.65f, 0f),
                new Color(1f, 0.8f, 0.35f, 0.9f), 0.05f, 1.6f,
                1.8f, 50, 18f);
            var gpuFireGo = new GameObject("GpuForgeFire");
            gpuFireGo.transform.SetParent(_world, false);
            _gpuFire = gpuFireGo.AddComponent<GpuForgeFire>();
            // v0.1.20: emitter at the mouth front (local
            // x -1.15, just outside the stone face at -1.1).
            // It was at -0.3, inside the solid forge/hood
            // geometry — coals showed, flames were occluded.
            Vector3 fireWorld = forgeGo.transform.TransformPoint(
                new Vector3(-1.15f, 1.45f, 0f));
            if (_gpuFire.Initialize(fireWorld,
                    new Vector3(0.34f, 0f, 0.62f)))
            {
                cpuFlames.Stop(true,
                    ParticleSystemStopBehavior.StopEmittingAndClear);
                cpuSparks.Stop(true,
                    ParticleSystemStopBehavior.StopEmittingAndClear);
                cpuFlames.gameObject.SetActive(false);
                cpuSparks.gameObject.SetActive(false);
            }
            _forgeLight = PointLight(w, new Vector3(-1.3f, 1.9f, 0f),
                new Color(1f, 0.62f, 0.30f), 2.1f, 12f);
            _audio.MakeLoop("forge_loop",
                origin + new Vector3(-0.5f, 1.5f, 0f), 0.5f, 14f);
            // Anvil.
            Box(w, new Vector3(-2.1f, 0.45f, 0f),
                new Vector3(0.5f, 0.9f, 0.5f),
                Mat(new Color(0.40f, 0.32f, 0.22f), 0.9f, 0f, 0f,
                    "wood"), true);
            Box(w, new Vector3(-2.1f, 1.02f, 0f),
                new Vector3(1.15f, 0.24f, 0.42f), metal);
            Cone(w, new Vector3(-2.75f, 1.02f, 0f), 0.2f, 0.55f,
                metal, pointDown: false,
                rot: new Vector3(0f, 0f, 90f));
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
            PointLight(b, new Vector3(0f, 2.1f, 0.4f),
                new Color(0.85f, 0.92f, 1f), 0.55f, 6f);
            return bench;
        }

        private void BuildSuitFrame(Vector3 pos, float rotY = 180f)
        {
            _suitFrame = new GameObject("SuitFrame");
            _suitFrame.transform.SetParent(_world, false);
            _suitFrame.transform.position = pos;
            _suitFrame.transform.rotation = Quaternion.Euler(0f, rotY, 0f);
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
        }

        // ---------------------------------------------------------- tunnel + outside


        // ------------------------------------------------ FastNoise terrain
        // v0.1.21: FastNoiseLite heightfield valley replacing
        // the flat outside ground box. Rolling fBm hills +
        // ridged detail, flattened where gameplay needs flat:
        // tunnel mouth/path corridor, workshop pad, landing
        // beacon. Rises toward the boundary ridges so the
        // valley walls feel carved, not boxed.

        private static readonly FastNoiseLite TerrainNoise =
            CreateTerrainNoise();
        private static readonly FastNoiseLite DensityNoise =
            CreateDensityNoise();

        private static FastNoiseLite CreateTerrainNoise()
        {
            var noise = new FastNoiseLite(2071);
            noise.SetNoiseType(FastNoiseLite.NoiseType.OpenSimplex2);
            noise.SetFractalType(FastNoiseLite.FractalType.FBm);
            noise.SetFractalOctaves(5);
            noise.SetFractalLacunarity(2.1f);
            noise.SetFractalGain(0.5f);
            noise.SetFractalWeightedStrength(0.35f);
            noise.SetFrequency(0.016f);
            noise.SetDomainWarpAmp(6f);
            return noise;
        }

        private static FastNoiseLite CreateDensityNoise()
        {
            var noise = new FastNoiseLite(451);
            noise.SetNoiseType(FastNoiseLite.NoiseType.OpenSimplex2);
            noise.SetFractalType(FastNoiseLite.FractalType.FBm);
            noise.SetFractalOctaves(3);
            noise.SetFrequency(0.03f);
            return noise;
        }

        private static float SmoothMask(float distance, float inner,
            float outer)
        {
            // 0 inside inner radius, 1 beyond outer.
            return SStep(inner, outer, distance);
        }

        /// <summary>Valley ground height at (x, z). Single
        /// source for the terrain mesh, tree/rock/grass/
        /// pickup placement and nav-graph valley nodes.</summary>
        public static float TerrainHeight(float x, float z)
        {
            float hills = TerrainNoise.GetNoise(x, z) * 2.6f;
            float detail = DensityNoise.GetNoise(x * 2.7f, z * 2.7f)
                * 0.35f;
            float h = hills + detail;
            // Flatten gameplay areas.
            float flat = 1f;
            // Tunnel mouth + dirt path corridor (x ~1.5).
            float pathDist = Mathf.Abs(x - 1.5f);
            float pathMask = SmoothMask(pathDist, 3.2f, 9f);
            if (z > -68f) flat = Mathf.Min(flat, pathMask);
            // Workshop pad (16, -55).
            flat = Mathf.Min(flat, SmoothMask(
                Vector2.Distance(new Vector2(x, z),
                    new Vector2(16f, -55f)), 8.5f, 15f));
            // Landing beacon (0, -100).
            flat = Mathf.Min(flat, SmoothMask(
                Vector2.Distance(new Vector2(x, z),
                    new Vector2(0f, -100f)), 6.5f, 13f));
            // Tunnel mouth apron: meet the tunnel floor (y=0)
            // seamlessly at z=-34.
            flat *= Mathf.Clamp01((-z - 34f) / 10f);
            h *= flat;
            // Rise toward boundary ridges / far wall.
            float edge = SStep(36f, 52f, Mathf.Abs(x));
            h += edge * edge * 7f;
            float far = SStep(-102f, -122f, z);
            h += far * far * 6f;
            return h;
        }

        /// <summary>Vegetation density 0..1 from noise, so
        /// trees/grass cluster in groves and clearings
        /// instead of uniform scatter.</summary>
        private static float VegetationDensity(float x, float z)
        {
            return 0.5f + 0.5f * DensityNoise.GetNoise(x, z);
        }

        private void BuildTerrain(Transform w, Material grass,
            Material dirt)
        {
            const float minX = -78f, maxX = 78f;
            const float minZ = -132f, maxZ = -29f;
            const int segX = 128, segZ = 96;
            var verts = new List<Vector3>();
            var uvs = new List<Vector2>();
            var tris = new List<int>();
            for (int iz = 0; iz <= segZ; iz++)
            for (int ix = 0; ix <= segX; ix++)
            {
                float x = Mathf.Lerp(minX, maxX, ix / (float)segX);
                float z = Mathf.Lerp(minZ, maxZ, iz / (float)segZ);
                verts.Add(new Vector3(x, TerrainHeight(x, z), z));
                // World-unit UVs: texture tiling in Mat()
                // then means repeats per ~14 m at scale 7.
                uvs.Add(new Vector2(x * 0.07f, z * 0.07f));
            }
            for (int iz = 0; iz < segZ; iz++)
            for (int ix = 0; ix < segX; ix++)
            {
                int a = iz * (segX + 1) + ix;
                int b = a + 1;
                int c = a + segX + 1;
                int d = c + 1;
                tris.Add(a); tris.Add(c); tris.Add(b);
                tris.Add(b); tris.Add(c); tris.Add(d);
            }
            var mesh = new Mesh { name = "ValleyTerrain" };
            mesh.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
            mesh.SetVertices(verts);
            mesh.SetUVs(0, uvs);
            mesh.SetTriangles(tris, 0);
            mesh.RecalculateNormals();
            mesh.RecalculateTangents();
            mesh.RecalculateBounds();
            var go = new GameObject("ValleyTerrain");
            go.transform.SetParent(w, false);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = go.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = grass;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            var col = go.AddComponent<MeshCollider>();
            col.sharedMesh = mesh;
            col.convex = false;

            // Dirt path ribbon hugging the terrain: tunnel
            // mouth -> valley -> beacon, with a spur feel via
            // width taper. Sits 5 cm proud to avoid z-fight.
            var pathVerts = new List<Vector3>();
            var pathUvs = new List<Vector2>();
            var pathTris = new List<int>();
            const int pathSeg = 48;
            for (int i = 0; i <= pathSeg; i++)
            {
                float t = i / (float)pathSeg;
                float z = Mathf.Lerp(-33f, -98f, t);
                float cx = 1.5f + Mathf.Sin(t * 5.2f) * 1.1f;
                float half = Mathf.Lerp(2.6f, 1.9f, t);
                pathVerts.Add(new Vector3(cx - half,
                    TerrainHeight(cx - half, z) + 0.05f, z));
                pathVerts.Add(new Vector3(cx + half,
                    TerrainHeight(cx + half, z) + 0.05f, z));
                pathUvs.Add(new Vector2(0f, t * 22f));
                pathUvs.Add(new Vector2(1f, t * 22f));
                if (i < pathSeg)
                {
                    int a = i * 2;
                    pathTris.Add(a); pathTris.Add(a + 2);
                    pathTris.Add(a + 1);
                    pathTris.Add(a + 1); pathTris.Add(a + 2);
                    pathTris.Add(a + 3);
                }
            }
            var pathMesh = new Mesh { name = "DirtPath" };
            pathMesh.SetVertices(pathVerts);
            pathMesh.SetUVs(0, pathUvs);
            pathMesh.SetTriangles(pathTris, 0);
            pathMesh.RecalculateNormals();
            pathMesh.RecalculateTangents();
            pathMesh.RecalculateBounds();
            var pathGo = new GameObject("DirtPath");
            pathGo.transform.SetParent(w, false);
            pathGo.AddComponent<MeshFilter>().sharedMesh = pathMesh;
            var pathRenderer = pathGo.AddComponent<MeshRenderer>();
            pathRenderer.sharedMaterial = dirt;
            pathRenderer.shadowCastingMode = ShadowCastingMode.Off;
        }

        /// <summary>FastNoise-displaced mountain cone (ridged
        /// fractal radial displacement, flat-shaded) replacing
        /// the smooth backdrop cones.</summary>
        private GameObject Mountain(Transform w, Vector3 pos,
            float radius, float height, Material mat, float seed)
        {
            const int seg = 28, rings = 7;
            var noise = new FastNoiseLite((int)(seed * 100f));
            noise.SetNoiseType(FastNoiseLite.NoiseType.OpenSimplex2);
            noise.SetFractalType(FastNoiseLite.FractalType.Ridged);
            noise.SetFractalOctaves(4);
            noise.SetFrequency(0.9f);
            var verts = new List<Vector3>();
            var uvs = new List<Vector2>();
            var tris = new List<int>();
            for (int ring = 0; ring <= rings; ring++)
            {
                float t = ring / (float)rings; // 0 base, 1 peak
                float y = -0.5f + t;
                float r = 0.5f * (1f - t * 0.96f);
                for (int i = 0; i <= seg; i++)
                {
                    float a = i / (float)seg * Mathf.PI * 2f;
                    float n = noise.GetNoise(
                        Mathf.Cos(a) * 1.6f + seed,
                        Mathf.Sin(a) * 1.6f + t * 2.2f);
                    float rr = r * (1f + n * 0.38f * (1f - t * 0.5f));
                    verts.Add(new Vector3(
                        Mathf.Cos(a) * rr, y, Mathf.Sin(a) * rr));
                    uvs.Add(new Vector2(i / (float)seg * 4f, t * 2f));
                }
            }
            for (int ring = 0; ring < rings; ring++)
            for (int i = 0; i < seg; i++)
            {
                int a = ring * (seg + 1) + i;
                int b = a + 1;
                int c = a + seg + 1;
                int d = c + 1;
                tris.Add(a); tris.Add(b); tris.Add(c);
                tris.Add(b); tris.Add(d); tris.Add(c);
            }
            // Flat-shade: unshare vertices.
            var flatVerts = new List<Vector3>();
            var flatUvs = new List<Vector2>();
            var flatTris = new List<int>();
            for (int i = 0; i < tris.Count; i++)
            {
                flatTris.Add(flatVerts.Count);
                flatVerts.Add(verts[tris[i]]);
                flatUvs.Add(uvs[tris[i]]);
            }
            var mesh = new Mesh { name = "Mountain" };
            mesh.SetVertices(flatVerts);
            mesh.SetUVs(0, flatUvs);
            mesh.SetTriangles(flatTris, 0);
            mesh.RecalculateNormals();
            mesh.RecalculateTangents();
            mesh.RecalculateBounds();
            var go = new GameObject("Mountain");
            go.transform.SetParent(w, false);
            go.transform.localPosition = pos;
            go.transform.localScale = new Vector3(
                radius * 2f, height, radius * 2f);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = go.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = mat;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            return go;
        }

        private void BuildTunnelAndOutside()
        {
            Transform w = _world;
            // v0.1.12: desaturated neutral grey-brown (was red-brown
            // clay) + lower base roughness for damp glints.
            // Smoothness base ~0.6-0.65 (roughness 0.35-0.45);
            // the PBR map modulates it to near-matte in
            // crevices so it reads damp, not plastic.
            Material rock = Mat(new Color(0.58f, 0.56f, 0.53f), 0.40f, 0f, 0f, "rock");
            Material rockDark = Mat(new Color(0.45f, 0.44f, 0.42f), 0.45f, 0f, 0f, "rock");
            Material floor = Mat(new Color(0.60f, 0.58f, 0.54f), 0.35f, 0f, 0f, "floor");
            Material crate = Mat(new Color(0.55f, 0.44f, 0.30f), 0.85f, 0f, 0f, "wood");

            // Tunnel z -13..-34, width 8.
            Box(w, new Vector3(0f, -0.5f, -23.5f), new Vector3(9f, 1f, 22f), floor, true);
            Box(w, new Vector3(0f, 7.2f, -23.5f), new Vector3(9f, 1f, 22f), rockDark, true);
            Box(w, new Vector3(-4.5f, 3.5f, -23.5f), new Vector3(1f, 8f, 22f), rock, true);
            Box(w, new Vector3(4.5f, 3.5f, -23.5f), new Vector3(1f, 8f, 22f), rock, true);
            for (int i = 0; i < 44; i++)
                Rock(w, new Vector3(i % 2 == 0 ? -4.25f : 4.25f,
                    Random.Range(0.1f, 6.5f), Random.Range(-33.5f, -14f)),
                    Random.Range(0.5f, 1.4f), i % 2 == 0 ? rockDark : rock, 0.9f);
            for (int i = 0; i < 20; i++)
            {
                float h = Random.Range(0.8f, 2.4f);
                Cone(w, new Vector3(Random.Range(-3.4f, 3.4f), 7f - h * 0.5f,
                    Random.Range(-33f, -14.5f)), Random.Range(0.28f, 0.5f), h,
                    rockDark, pointDown: true);
            }
            for (int i = 0; i < 12; i++)
                Rock(w, new Vector3(Random.Range(-3.4f, 3.4f), 0.15f,
                    Random.Range(-33f, -14.5f)), Random.Range(0.18f, 0.45f),
                    rock, 0.6f);
            foreach (float z in new[] { -17f, -22f, -27f, -32f })
            {
                Cylinder(w, new Vector3(0f, 6.45f, z), 0.02f, 1.1f,
                    Mat(new Color(0.1f, 0.1f, 0.1f), 0.8f));
                Sphere(w, new Vector3(0f, 5.8f, z), 0.13f,
                    Mat(new Color(1f, 0.8f, 0.5f), 0.3f, 0f, 2.4f))
                    .GetComponent<Renderer>().shadowCastingMode =
                    ShadowCastingMode.Off; // glowing bulb
                _tunnelLamps.Add(PointLight(w, new Vector3(0f, 5.4f, z),
                    new Color(1f, 0.78f, 0.5f), 1.45f, 12f));
            }
            foreach (Vector3 p in new[]
            {
                new Vector3(-3.1f, 0.6f, -18.5f), new Vector3(3.1f, 0.6f, -21.5f),
                new Vector3(-3.1f, 0.6f, -26.5f), new Vector3(3.1f, 0.6f, -30.5f),
                new Vector3(3.1f, 1.75f, -30.5f)
            })
                Box(w, p, Vector3.one * 1.2f, crate, true,
                    new Vector3(0f, Random.Range(-11f, 11f), 0f));

            // Outside: FastNoise terrain + mountain face +
            // boundary ridges (v0.1.21, was flat grass box).
            Material grass = Mat(new Color(0.34f, 0.48f, 0.24f), 1f, 0f, 0f, "grass");
            Material dirt = Mat(new Color(0.48f, 0.38f, 0.27f), 1f, 0f, 0f, "dirt");
            BuildTerrain(w, grass, dirt);
            Box(w, new Vector3(-26f, 7f, -34.5f), new Vector3(44f, 16f, 3f), rock, true);
            Box(w, new Vector3(26f, 7f, -34.5f), new Vector3(44f, 16f, 3f), rock, true);
            Box(w, new Vector3(0f, 12.5f, -34.5f), new Vector3(10f, 7f, 3f), rock, true);
            for (int i = 0; i < 60; i++)
            {
                float x = Random.Range(-47f, 47f);
                if (Mathf.Abs(x) < 5.5f) continue;
                Rock(w, new Vector3(x, Random.Range(0.3f, 13.5f), -33.2f),
                    Random.Range(0.8f, 2.4f), i % 2 == 0 ? rockDark : rock, 0.9f);
            }
            Box(w, new Vector3(-46f, 15f, -72f), new Vector3(2f, 34f, 84f), rockDark, true);
            Box(w, new Vector3(46f, 15f, -72f), new Vector3(2f, 34f, 84f), rockDark, true);
            Box(w, new Vector3(0f, 15f, -112f), new Vector3(94f, 34f, 2f), rockDark, true);
            // Dirt path ribbon is part of BuildTerrain.

            // Distant mountains + clouds.
            Material mtn = Mat(new Color(0.42f, 0.47f, 0.55f), 1f, 0f, 0f, "rock");
            Material snow = Mat(new Color(0.92f, 0.95f, 1f), 0.9f);
            foreach (Vector3 mp in new[]
            {
                new Vector3(-72f, 0f, -150f), new Vector3(-28f, 0f, -165f),
                new Vector3(30f, 0f, -158f), new Vector3(78f, 0f, -142f),
                new Vector3(-95f, 0f, -95f), new Vector3(98f, 0f, -88f)
            })
            {
                float h = Random.Range(34f, 52f);
                // Backdrop only: never cast (far outside shadow
                // range). v0.1.21 ridged-FastNoise displaced.
                Mountain(w, mp + Vector3.up * (h * 0.5f - 2f),
                    h * 0.62f, h, mtn, mp.x * 0.13f + mp.z * 0.07f);
                Mountain(w, mp + Vector3.up * (h * 0.88f - 2f),
                    h * 0.17f, h * 0.27f, snow,
                    mp.x * 0.13f + mp.z * 0.07f + 5f);
            }
            Material cloudMat = Mat(new Color(0.96f, 0.97f, 1f), 1f);
            for (int i = 0; i < 9; i++)
            {
                var cloud = new GameObject("Cloud");
                cloud.transform.SetParent(w, false);
                cloud.transform.position = new Vector3(
                    Random.Range(-110f, 110f), Random.Range(42f, 58f),
                    Random.Range(-160f, -50f));
                for (int puff = 0; puff < 4; puff++)
                {
                    GameObject s = Sphere(cloud.transform,
                        new Vector3(Random.Range(-7f, 7f), Random.Range(-1f, 1f),
                            Random.Range(-3f, 3f)),
                        Random.Range(3.2f, 6.5f), cloudMat,
                        new Vector3(1.5f, 0.42f, 1f));
                    s.GetComponent<Renderer>().shadowCastingMode =
                        ShadowCastingMode.Off;
                }
                _clouds.Add(cloud);
            }

            // Pine trees + boulders + grass tufts.
            Material trunk = Mat(new Color(0.36f, 0.26f, 0.18f), 1f, 0f, 0f, "wood");
            Material pine = Mat(new Color(0.16f, 0.34f, 0.18f), 1f, 0f, 0f, "rock");
            Material pine2 = Mat(new Color(0.20f, 0.42f, 0.20f), 1f, 0f, 0f, "rock");
            for (int i = 0; i < 140; i++)
            {
                var p = new Vector3(Random.Range(-43f, 43f), 0f,
                    Random.Range(-108f, -38f));
                if (Vector3.Distance(p, new Vector3(16f, 0f, -54f)) < 11f) continue;
                if (Mathf.Abs(p.x - 1.5f) < 4.5f && p.z > -68f) continue; // path
                if (Vector3.Distance(p, new Vector3(0f, 0f, -100f)) < 8f) continue;
                // FastNoise grove density: cluster, don't scatter.
                if (Random.value > VegetationDensity(p.x, p.z) * 1.15f)
                    continue;
                p.y = TerrainHeight(p.x, p.z) - 0.15f;
                float h = Random.Range(4.5f, 7.5f);
                Cylinder(w, p + Vector3.up * (h * 0.22f), 0.22f, h * 0.45f, trunk);
                Cone(w, p + Vector3.up * (h * 0.55f), h * 0.30f, h * 0.62f,
                    i % 2 == 0 ? pine : pine2, pointDown: false);
                Cone(w, p + Vector3.up * (h * 0.82f), h * 0.21f, h * 0.5f,
                    i % 2 == 0 ? pine2 : pine, pointDown: false);
                var colGo = new GameObject("TreeCollider");
                colGo.transform.SetParent(w, false);
                colGo.transform.position = p + Vector3.up * 2f;
                var col = colGo.AddComponent<CapsuleCollider>();
                col.radius = 0.4f;
                col.height = 4f;
            }
            for (int i = 0; i < 40; i++)
            {
                float bx = Random.Range(-42f, 42f);
                float bz = Random.Range(-106f, -38f);
                if (Mathf.Abs(bx - 1.5f) < 3.5f && bz > -68f) continue;
                Rock(w, new Vector3(bx,
                    TerrainHeight(bx, bz) + 0.15f, bz),
                    Random.Range(0.4f, 1.5f),
                    i % 2 == 0 ? rock : rockDark, 0.75f,
                    castShadow: true);
            }
            for (int i = 0; i < 900; i++)
            {
                float gx = Random.Range(-44f, 44f);
                float gz = Random.Range(-110f, -36f);
                if (Random.value > VegetationDensity(gx, gz))
                    continue;
                // Grass tufts receive but don't cast (hundreds
                // of tiny casters = shadow noise + wasted map
                // renders). F2 Low hides every other tuft.
                GameObject tuft = Cone(w, new Vector3(gx,
                    TerrainHeight(gx, gz) + 0.20f, gz), 0.17f,
                    Random.Range(0.35f, 0.70f),
                    i % 2 == 0 ? pine : pine2, pointDown: false);
                tuft.GetComponent<Renderer>().shadowCastingMode =
                    ShadowCastingMode.Off;
                _grassTufts.Add(tuft);
            }
        }

        private void BuildWorkshop()
        {
            Transform w = _world;
            Material wall = Mat(new Color(0.52f, 0.50f, 0.46f), 0.9f, 0f, 0f, "floor");
            Material roof = Mat(new Color(0.38f, 0.30f, 0.26f), 0.9f, 0f, 0f, "wood");
            Material crate = Mat(new Color(0.55f, 0.44f, 0.30f), 0.85f, 0f, 0f, "wood");
            // Open-front workshop around the shop bench (16, -55).
            Box(w, new Vector3(16f, 0.05f, -55f), new Vector3(14f, 0.1f, 11f),
                Mat(new Color(0.46f, 0.46f, 0.48f), 0.9f, 0f, 0f, "floor"), true);
            Box(w, new Vector3(16f, 2.5f, -60.5f), new Vector3(14f, 5f, 0.5f), wall, true);
            Box(w, new Vector3(9.25f, 2.5f, -55f), new Vector3(0.5f, 5f, 11f), wall, true);
            Box(w, new Vector3(22.75f, 2.5f, -55f), new Vector3(0.5f, 5f, 11f), wall, true);
            Box(w, new Vector3(16f, 5.4f, -55f), new Vector3(15f, 0.35f, 12.5f),
                roof, true, new Vector3(4f, 0f, 0f));
            foreach (float px in new[] { 9.6f, 22.4f })
                Cylinder(w, new Vector3(px, 2.5f, -49.8f), 0.14f, 5f,
                    Mat(new Color(0.36f, 0.37f, 0.40f), 0.5f, 0.85f, 0f, "metal"),
                    collider: true);
            BuildWorkbench(ShopBenchPos - Vector3.up, 180f);
            PointLight(w, new Vector3(16f, 4.2f, -55f),
                new Color(1f, 0.9f, 0.75f), 0.9f, 13f);
            PlaceModel(w, new Vector3(11f, 0.1f, -58.5f), "machine_generator",
                2.4f, 180f, spaceKit: true);
            PlaceModel(w, new Vector3(20.8f, 0.1f, -51.5f), "barrel", 4.2f, 30f, true);
            PlaceModel(w, new Vector3(21.6f, 0.1f, -52.4f), "barrel", 4.2f, 120f, true);
            PlaceModel(w, new Vector3(10.6f, 0.1f, -51.8f), "chest", 3.2f, -15f);
            Box(w, new Vector3(20.5f, 0.7f, -58.8f), Vector3.one * 1.4f, crate, true);
            Box(w, new Vector3(20.4f, 2.0f, -58.7f), Vector3.one * 1.1f, crate, true,
                new Vector3(0f, 18f, 0f));

            // Suit display stands (revealed as each Mark is built).
            for (int mark = 1; mark <= 3; mark++)
            {
                var stand = new GameObject("SuitStand" + mark);
                stand.transform.SetParent(w, false);
                stand.transform.position = new Vector3(12.5f + mark * 2.6f, 0.1f, -59.3f);
                Transform s = stand.transform;
                Cylinder(s, new Vector3(0f, 0.12f, 0f), 0.55f, 0.24f,
                    Mat(new Color(0.30f, 0.31f, 0.34f), 0.5f, 0.8f, 0f, "metal"));
                Material armor = Mat(SuitColors[mark], 0.45f, 0.85f, 0f, "suit");
                Material accent = Mat(SuitAccent[mark], 0.45f, 0.85f, 0f, "suit");
                float bulk = mark == 1 ? 1.18f : 1f;
                Box(s, new Vector3(0f, 1.35f, 0f),
                    new Vector3(0.6f * bulk, 0.66f, 0.38f * bulk), armor);
                Box(s, new Vector3(0f, 1.5f, 0.2f),
                    new Vector3(0.54f * bulk, 0.34f, 0.08f), accent);
                Sphere(s, new Vector3(0f, 1.48f, 0.26f), 0.09f,
                    Mat(new Color(0.65f, 0.92f, 1f), 0.2f, 0f, 3f));
                Box(s, new Vector3(-0.46f * bulk, 1.15f, 0f),
                    new Vector3(0.2f, 0.72f, 0.24f), armor);
                Box(s, new Vector3(0.46f * bulk, 1.15f, 0f),
                    new Vector3(0.2f, 0.72f, 0.24f), armor);
                Box(s, new Vector3(-0.18f, 0.55f, 0f),
                    new Vector3(0.26f * bulk, 0.85f, 0.3f), armor);
                Box(s, new Vector3(0.18f, 0.55f, 0f),
                    new Vector3(0.26f * bulk, 0.85f, 0.3f), armor);
                Box(s, new Vector3(0f, 1.92f, 0f),
                    new Vector3(0.36f, 0.4f, 0.38f), armor);
                Box(s, new Vector3(0f, 1.90f, 0.19f),
                    new Vector3(0.3f, 0.32f, 0.05f), accent);
                Box(s, new Vector3(0f, 1.98f, 0.22f),
                    new Vector3(0.24f, 0.05f, 0.03f),
                    Mat(new Color(0.65f, 0.92f, 1f), 0.2f, 0f, 2.6f));
                stand.SetActive(false);
                _stands[mark] = stand;
            }
        }

        // ---------------------------------------------------------- pickups / turrets / rings

        private void AddPickup(string kind, Vector3 pos)
        {
            // v0.1.21: valley pickups ride the FastNoise
            // terrain instead of the old flat y=0 ground.
            if (pos.z < -34f)
                pos.y = TerrainHeight(pos.x, pos.z)
                    + (kind == "core" ? 1.6f : 0.9f);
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
            PointLight(n, new Vector3(0f, 0.25f, 0f), lightColor,
                kind == "cell" || kind == "core" ? 0.55f : 0.35f, 3f);
            _pickups.Add(new Pickup
            {
                Node = node, Kind = kind, BaseY = pos.y,
                Phase = Random.Range(0f, 6.28f)
            });
        }

        private void BuildPickups()
        {
            // v0.1.16 base layout: cells/scrap/fuel spread
            // through nooks, hall and alcoves so the quest
            // walks the whole tunnel base.
            foreach (Vector3 p in new[]
            {
                new Vector3(-9.14f, 0.9f, -10.9f),
                new Vector3(9.14f, 0.9f, -7.7f),
                new Vector3(2.2f, 0.9f, -3.5f),
                new Vector3(-6.3f, 0.9f, 4.4f)
            }) AddPickup("cell", p);
            foreach (Vector3 p in new[]
            {
                new Vector3(-10.6f, 0.8f, -8.2f),
                new Vector3(-7.8f, 0.8f, -10.6f),
                new Vector3(2.4f, 0.8f, 1.9f),
                new Vector3(-2.4f, 0.8f, -6.3f),
                new Vector3(6.3f, 0.8f, 7.25f),
                new Vector3(-6.3f, 0.8f, 7.25f),
                new Vector3(0.9f, 0.8f, -11.9f)
            }) AddPickup("scrap", p);
            foreach (Vector3 p in new[]
            {
                new Vector3(10.6f, 0.8f, -10.5f),
                new Vector3(7.8f, 0.8f, -8.1f),
                new Vector3(6.55f, 0.8f, 4.65f)
            }) AddPickup("fuel", p);
            AddPickup("medkit", new Vector3(-2.3f, 0.8f, 8.15f));
            AddPickup("medkit", new Vector3(3.1f, 1.35f, -26.5f));
            foreach (Vector3 p in new[]
            {
                new Vector3(-8f, 1.9f, -44f), new Vector3(-20f, 1.9f, -66f),
                new Vector3(28f, 1.9f, -50f), new Vector3(-30f, 1.1f, -56f),
                new Vector3(34f, 1.1f, -68f), new Vector3(-14f, 1.1f, -84f),
                new Vector3(24f, 1.1f, -92f), new Vector3(-34f, 1.1f, -96f)
            }) AddPickup("core", p);
            foreach (Vector3 p in new[]
            {
                new Vector3(-6f, 0.9f, -40f), new Vector3(6f, 0.9f, -42f),
                new Vector3(-24f, 0.9f, -48f), new Vector3(32f, 0.9f, -58f),
                new Vector3(-28f, 0.9f, -76f), new Vector3(12f, 0.9f, -80f),
                new Vector3(-10f, 0.9f, -96f), new Vector3(36f, 0.9f, -88f),
                new Vector3(4f, 0.9f, -64f)
            }) AddPickup("scrap", p);
            AddPickup("medkit", new Vector3(20f, 0.9f, -48f));
            AddPickup("medkit", new Vector3(-16f, 0.9f, -58f));
        }

        private void BuildTurrets()
        {
            foreach (Vector3 p in new[]
                { new Vector3(-3.1f, 0f, -20.5f), new Vector3(3.1f, 0f, -27.5f) })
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

        private void BuildRingsAndBeacon()
        {
            foreach (Vector3 spot in new[]
            {
                new Vector3(-6f, 13f, -58f), new Vector3(-22f, 19f, -74f),
                new Vector3(10f, 24f, -90f)
            })
            {
                GameObject ring = Torus(_world, spot, 2.85f, 0.25f,
                    Mat(new Color(0.45f, 0.80f, 1f), 0.3f, 0.2f, 2.2f),
                    new Vector3(0f, 28f, 0f), "FlightRing");
                ring.GetComponent<Renderer>().shadowCastingMode =
                    ShadowCastingMode.Off;
                _rings.Add(new Ring
                {
                    Node = ring,
                    Renderer = ring.GetComponent<Renderer>(),
                    Pos = spot
                });
            }
            // Landing beacon.
            Cylinder(_world, new Vector3(0f, 0.25f, -100f), 2.8f, 0.5f,
                Mat(new Color(0.48f, 0.50f, 0.54f), 0.6f, 0.4f, 0f, "floor"),
                collider: true);
            GameObject beam = Cylinder(_world, new Vector3(0f, 7.5f, -100f),
                0.7f, 15f, TransparentMat(new Color(0.55f, 0.90f, 1f, 0.30f)));
            beam.GetComponent<Renderer>().shadowCastingMode = ShadowCastingMode.Off;
            Sphere(_world, new Vector3(0f, 15.4f, -100f), 0.8f,
                Mat(new Color(0.75f, 0.95f, 1f), 0.2f, 0f, 2.6f))
                .GetComponent<Renderer>().shadowCastingMode =
                ShadowCastingMode.Off; // beacon glow ball
            PointLight(_world, new Vector3(0f, 3f, -100f),
                new Color(0.55f, 0.85f, 1f), 1.6f, 17f);
            MakeParticles(_world, new Vector3(0f, 0.6f, -100f),
                new Color(0.55f, 0.9f, 1f, 0.7f), 0.09f, 2.2f, 2.2f, 70, 14f);
        }
    }
}
