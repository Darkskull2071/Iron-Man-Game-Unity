using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace IronManGame
{
    /// <summary>
    /// Brand-new lamp lighting (v0.1.22, Tucker: "build brand
    /// new lighting for the lamps"). Replaces the old procedural
    /// registration for every lamp/sconce: cave sconces, tunnel
    /// wall lamps and (when interior props return) hanging /
    /// workshop-frame lamps all run through this one system.
    ///
    /// Each lamp unit is:
    ///   - a SpotLight aimed from the shade at the floor/wall
    ///     (the visible pool, soft inner/outer cone falloff),
    ///   - a short-range PointLight at the bulb for local spill
    ///     on the rock behind/above the fixture,
    ///   - an emissive bulb whose emission tracks the flicker,
    ///   - a billboard glow sprite + additive volumetric cone
    ///     (LampGlow shader, soft depth fade), and
    ///   - an additive radial pool decal on the floor.
    /// No colliders anywhere in a lamp unit.
    ///
    /// Behaviour: per-lamp colour temperature (2400-3200 K
    /// look, deterministic by index), smooth multi-sine +
    /// Perlin flicker with a rare short dip, intensity that
    /// eases up at night / down by day with the day-night
    /// clock, and a red alarm override for tunnel lamps.
    ///
    /// Performance (ROG Ally): lamps are distance-sorted a few
    /// times a second and only the nearest units run real
    /// lights. Low: 4 spots, no cones. Medium: 6 spots +
    /// 3 points + cones. High: 8 spots + 5 points + cones,
    /// soft shadows on the 2 nearest spots (512 px). Farther
    /// lamps keep only their emissive bulb, glow and a faint
    /// pool, so the tunnel still reads as a lit path out.
    /// </summary>
    public partial class IronManGame
    {
        private enum LampKind { CaveSconce, TunnelLamp, HangingLamp }

        private class LampUnit
        {
            public string Name;
            public LampKind Kind;
            public int Index;
            public Vector3 BulbPos;
            public Vector3 Aim;
            public Color BaseColor;
            public float BaseSpot;
            public float BasePoint;
            public float Phase;
            public float DipPeriod;
            public float DipOffset;
            public Light Spot;
            public Light Point;
            public Renderer BulbRenderer;
            public Material BulbMat;
            public Renderer GlowRenderer;
            public Material GlowMat;
            public Renderer ConeRenderer;
            public Material ConeMat;
            public Renderer PoolRenderer;
            public Material PoolMat;
            public float Distance;
            public int Rank;
            public float Level;      // smoothed flicker level
            public bool AlarmCapable;
        }

        private readonly List<LampUnit> _lamps =
            new List<LampUnit>();
        private bool _lampAlarm;
        private float _lampDayFactor = 1f;   // set by DayNight
        private float _lampAmbientScale = 0.85f;
        private float _lampSortTimer;
        private Shader _lampGlowShader;
        private Mesh _lampQuadMesh;
        private Mesh _lampConeMesh;
        private Mesh _lampDiscMesh;

        // ------------------------------------------------ creation

        /// <summary>Deterministic warm colour by index: deep
        /// tungsten orange through warm white (roughly
        /// 2400-3200 K), tunnel lamps a touch cleaner so the
        /// guidance path reads against the cave sconces.</summary>
        private static Color LampColor(int index, LampKind kind)
        {
            float t = Mathf.Repeat(index * 0.618034f, 1f);
            Color deep = new Color(1f, 0.55f, 0.24f);
            Color warm = new Color(1f, 0.78f, 0.52f);
            Color clean = new Color(1f, 0.86f, 0.64f);
            Color c = t < 0.5f
                ? Color.Lerp(deep, warm, t * 2f)
                : Color.Lerp(warm, clean, (t - 0.5f) * 2f);
            if (kind == LampKind.TunnelLamp)
                c = Color.Lerp(c, clean, 0.35f);
            return c;
        }

        private Material LampFxMaterial(float shape, Color color,
            float intensity, float depthFade)
        {
            if (_lampGlowShader == null)
                _lampGlowShader = Resources.Load<Shader>(
                    "Shaders/LampGlow");
            Material mat;
            if (_lampGlowShader != null && _lampGlowShader.isSupported)
            {
                mat = new Material(_lampGlowShader);
                mat.SetFloat("_Shape", shape);
                mat.SetFloat("_DepthFade", depthFade);
            }
            else
            {
                // Additive fallback if the shader is missing:
                // still glows, just without the radial falloff.
                mat = new Material(Shader.Find("Standard"));
                mat.SetFloat("_Mode", 3f);
                mat.SetInt("_SrcBlend", (int)BlendMode.One);
                mat.SetInt("_DstBlend", (int)BlendMode.One);
                mat.SetInt("_ZWrite", 0);
                mat.DisableKeyword("_ALPHATEST_ON");
                mat.EnableKeyword("_ALPHABLEND_ON");
                mat.DisableKeyword("_ALPHAPREMULTIPLY_ON");
                mat.EnableKeyword("_EMISSION");
            }
            mat.SetColor("_Color", color);
            mat.SetFloat("_Intensity", intensity);
            mat.renderQueue = 3050;
            return mat;
        }

        private Mesh LampQuadMesh()
        {
            if (_lampQuadMesh != null) return _lampQuadMesh;
            _lampQuadMesh = new Mesh { name = "LampGlowQuad" };
            _lampQuadMesh.SetVertices(new[]
            {
                new Vector3(-0.5f, -0.5f, 0f),
                new Vector3(0.5f, -0.5f, 0f),
                new Vector3(-0.5f, 0.5f, 0f),
                new Vector3(0.5f, 0.5f, 0f)
            });
            _lampQuadMesh.SetUVs(0, new[]
            {
                new Vector2(0f, 0f), new Vector2(1f, 0f),
                new Vector2(0f, 1f), new Vector2(1f, 1f)
            });
            _lampQuadMesh.SetTriangles(new[] { 0, 2, 1, 1, 2, 3 }, 0);
            _lampQuadMesh.RecalculateNormals();
            _lampQuadMesh.RecalculateBounds();
            return _lampQuadMesh;
        }

        /// <summary>Open cone, apex at origin, base circle at
        /// y=-1 with radius 1; uv.y = 1 at apex, 0 at base.</summary>
        private Mesh LampConeMesh()
        {
            if (_lampConeMesh != null) return _lampConeMesh;
            const int seg = 24;
            var verts = new List<Vector3>();
            var normals = new List<Vector3>();
            var uvs = new List<Vector2>();
            var tris = new List<int>();
            for (int i = 0; i <= seg; i++)
            {
                float a = i / (float)seg * Mathf.PI * 2f;
                var rim = new Vector3(Mathf.Cos(a), -1f, Mathf.Sin(a));
                verts.Add(Vector3.zero);
                normals.Add(new Vector3(Mathf.Cos(a) * 0.7f, 0.7f,
                    Mathf.Sin(a) * 0.7f).normalized);
                uvs.Add(new Vector2(i / (float)seg, 1f));
                verts.Add(rim);
                normals.Add(new Vector3(Mathf.Cos(a), 0.35f,
                    Mathf.Sin(a)).normalized);
                uvs.Add(new Vector2(i / (float)seg, 0f));
            }
            for (int i = 0; i < seg; i++)
            {
                int a = i * 2;
                tris.Add(a); tris.Add(a + 1); tris.Add(a + 2);
                tris.Add(a + 1); tris.Add(a + 3); tris.Add(a + 2);
            }
            _lampConeMesh = new Mesh { name = "LampCone" };
            _lampConeMesh.SetVertices(verts);
            _lampConeMesh.SetNormals(normals);
            _lampConeMesh.SetUVs(0, uvs);
            _lampConeMesh.SetTriangles(tris, 0);
            _lampConeMesh.RecalculateBounds();
            return _lampConeMesh;
        }

        /// <summary>Flat disc radius 0.5 in XZ, uv centred.</summary>
        private Mesh LampDiscMesh()
        {
            if (_lampDiscMesh != null) return _lampDiscMesh;
            const int seg = 28;
            var verts = new List<Vector3> { Vector3.zero };
            var uvs = new List<Vector2> { new Vector2(0.5f, 0.5f) };
            var tris = new List<int>();
            for (int i = 0; i <= seg; i++)
            {
                float a = i / (float)seg * Mathf.PI * 2f;
                verts.Add(new Vector3(Mathf.Cos(a) * 0.5f, 0f,
                    Mathf.Sin(a) * 0.5f));
                uvs.Add(new Vector2(0.5f + Mathf.Cos(a) * 0.5f,
                    0.5f + Mathf.Sin(a) * 0.5f));
            }
            for (int i = 0; i < seg; i++)
            {
                tris.Add(0); tris.Add(i + 2); tris.Add(i + 1);
            }
            _lampDiscMesh = new Mesh { name = "LampPoolDisc" };
            _lampDiscMesh.SetVertices(verts);
            _lampDiscMesh.SetUVs(0, uvs);
            _lampDiscMesh.SetTriangles(tris, 0);
            _lampDiscMesh.RecalculateNormals();
            _lampDiscMesh.RecalculateBounds();
            return _lampDiscMesh;
        }

        private Renderer LampFxObject(Transform parent, string name,
            Mesh mesh, Material mat, Vector3 pos, Quaternion rot,
            Vector3 scale)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.position = pos;
            go.transform.rotation = rot;
            go.transform.localScale = scale;
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = go.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = mat;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            // No collider is ever added: lamp FX never block
            // the player, the tunnel bore included.
            return renderer;
        }

        /// <summary>Registers one lamp with the new system.
        /// bulbPos/aim are world space; bulbRenderer is the
        /// fixture's emissive bulb (its material is cloned so
        /// each lamp flickers independently).</summary>
        private LampUnit AddLamp(LampKind kind, Vector3 bulbPos,
            Vector3 aim, Renderer bulbRenderer, float spotIntensity,
            float pointIntensity, float range, float spotAngle)
        {
            int index = _lamps.Count;
            Color color = LampColor(index, kind);
            aim = aim.normalized;
            var unit = new LampUnit
            {
                Name = "Lamp_" + kind + "_" + index.ToString("00"),
                Kind = kind,
                Index = index,
                BulbPos = bulbPos,
                Aim = aim,
                BaseColor = color,
                BaseSpot = spotIntensity,
                BasePoint = pointIntensity,
                Phase = index * 2.399963f, // golden angle spread
                DipPeriod = 6.5f + Mathf.Repeat(index * 0.754877f, 1f) * 7f,
                DipOffset = Mathf.Repeat(index * 0.569840f, 1f),
                Level = 1f,
                AlarmCapable = kind == LampKind.TunnelLamp,
                Rank = 999
            };

            var root = new GameObject(unit.Name);
            root.transform.SetParent(_world, false);
            root.transform.position = bulbPos;
            Transform rt = root.transform;

            // Spot: the pool-maker, aimed out of the shade.
            var spotGo = new GameObject("LampSpot");
            spotGo.transform.SetParent(rt, false);
            spotGo.transform.position = bulbPos + aim * 0.06f;
            spotGo.transform.rotation = Quaternion.LookRotation(aim);
            unit.Spot = spotGo.AddComponent<Light>();
            unit.Spot.type = LightType.Spot;
            unit.Spot.color = color;
            unit.Spot.intensity = spotIntensity;
            unit.Spot.range = range;
            unit.Spot.spotAngle = spotAngle;
            unit.Spot.innerSpotAngle = spotAngle * 0.45f;
            unit.Spot.shadows = LightShadows.None;
            unit.Spot.renderMode = LightRenderMode.ForcePixel;

            // Point: short-range spill on nearby rock.
            var pointGo = new GameObject("LampPoint");
            pointGo.transform.SetParent(rt, false);
            pointGo.transform.position = bulbPos + aim * 0.16f;
            unit.Point = pointGo.AddComponent<Light>();
            unit.Point.type = LightType.Point;
            unit.Point.color = color;
            unit.Point.intensity = pointIntensity;
            unit.Point.range = range * 0.72f;
            unit.Point.shadows = LightShadows.None;
            unit.Point.renderMode = LightRenderMode.ForcePixel;

            // Bulb emission gets its own material instance.
            unit.BulbRenderer = bulbRenderer;
            if (bulbRenderer != null)
            {
                unit.BulbMat = new Material(bulbRenderer.sharedMaterial);
                unit.BulbMat.EnableKeyword("_EMISSION");
                bulbRenderer.sharedMaterial = unit.BulbMat;
                bulbRenderer.shadowCastingMode =
                    ShadowCastingMode.Off;
            }

            // Glow sprite at the bulb (billboarded per frame).
            unit.GlowMat = LampFxMaterial(0f, color, 0.55f, 0.35f);
            unit.GlowRenderer = LampFxObject(rt, "LampGlow",
                LampQuadMesh(), unit.GlowMat, bulbPos,
                Quaternion.identity, Vector3.one * 0.95f);

            // Volumetric cone from bulb toward the floor pool.
            float drop = Mathf.Max(0.25f, -aim.y);
            float coneLen = Mathf.Clamp(bulbPos.y / drop, 0.8f, 4.2f);
            float coneRadius = Mathf.Tan(spotAngle * 0.5f
                * Mathf.Deg2Rad) * coneLen * 0.82f;
            unit.ConeMat = LampFxMaterial(1f, color, 0.16f, 0.45f);
            unit.ConeRenderer = LampFxObject(rt, "LampCone",
                LampConeMesh(), unit.ConeMat, bulbPos + aim * 0.05f,
                Quaternion.FromToRotation(Vector3.down, aim),
                new Vector3(coneRadius, coneLen, coneRadius));

            // Floor pool where the aim ray meets y=0, stretched
            // along the aim's horizontal direction.
            float tHit = aim.y < -0.05f
                ? bulbPos.y / -aim.y : 2f;
            Vector3 poolPos = bulbPos + aim * tHit;
            poolPos.y = 0.035f;
            float poolRadius = Mathf.Clamp(coneRadius * 1.15f,
                0.7f, 2.3f);
            Vector3 flatAim = new Vector3(aim.x, 0f, aim.z);
            float poolYaw = flatAim.sqrMagnitude > 0.001f
                ? Mathf.Atan2(flatAim.x, flatAim.z) * Mathf.Rad2Deg
                : 0f;
            unit.PoolMat = LampFxMaterial(2f, color, 0.30f, 0.02f);
            unit.PoolRenderer = LampFxObject(rt, "LampPool",
                LampDiscMesh(), unit.PoolMat, poolPos,
                Quaternion.Euler(0f, poolYaw, 0f),
                new Vector3(poolRadius * 2f, 1f,
                    poolRadius * 2f * 1.25f));

            _lamps.Add(unit);
            return unit;
        }

        // ------------------------------------------------ update

        private void SetLampAlarm(bool alarm)
        {
            _lampAlarm = alarm;
        }

        /// <summary>F2 quality hooks for the lamp system. The
        /// per-frame sort in UpdateLampLighting enforces the
        /// budgets; this just forces an immediate re-sort.</summary>
        private void ApplyLampQuality()
        {
            _lampSortTimer = 0f;
            SortLamps();
        }

        private void SortLamps()
        {
            if (_player == null) return;
            Vector3 p = _player.transform.position;
            foreach (LampUnit lamp in _lamps)
                lamp.Distance = Vector3.Distance(p, lamp.BulbPos);
            _lamps.Sort((a, b) =>
                a.Distance.CompareTo(b.Distance));
            for (int i = 0; i < _lamps.Count; i++)
                _lamps[i].Rank = i;
        }

        /// <summary>Smooth flicker: two sines + Perlin wander,
        /// plus a rare short dip (mains sag) per lamp. Level
        /// stays near 1 so pools breathe, never strobe.</summary>
        private float LampFlicker(LampUnit lamp, float time)
        {
            float level = 1f
                + Mathf.Sin(time * 7.3f + lamp.Phase) * 0.028f
                + Mathf.Sin(time * 17.9f + lamp.Phase * 2.7f) * 0.016f
                + (Mathf.PerlinNoise(time * 0.9f + lamp.Phase * 3.1f,
                    lamp.Phase) - 0.5f) * 0.07f;
            float cycle = Mathf.Repeat(
                time / lamp.DipPeriod + lamp.DipOffset, 1f);
            float dipWidth = 0.16f / lamp.DipPeriod;
            if (cycle < dipWidth)
            {
                float dipT = cycle / dipWidth;
                float envelope = Mathf.Sin(dipT * Mathf.PI);
                level *= 1f - 0.38f * envelope * envelope;
            }
            return level;
        }

        private void UpdateLampLighting(float dt)
        {
            if (_lamps.Count == 0 || _player == null) return;

            // Ease with the day/night clock: lamps carry the
            // cave at night, sit back a little by day.
            float targetScale = Mathf.Lerp(1.22f, 0.84f,
                _lampDayFactor);
            _lampAmbientScale = Mathf.MoveTowards(
                _lampAmbientScale, targetScale,
                Mathf.Max(dt, 0.016f) * 0.25f);

            _lampSortTimer -= Mathf.Max(dt, 0.016f);
            if (_lampSortTimer <= 0f)
            {
                _lampSortTimer = 0.15f;
                SortLamps();
            }

            int spotBudget = _qualityLevel == 0 ? 4
                : _qualityLevel == 2 ? 8 : 6;
            int pointBudget = _qualityLevel == 0 ? 0
                : _qualityLevel == 2 ? 5 : 3;
            int shadowBudget = _qualityLevel == 2 ? 2 : 0;
            float time = Time.time;
            float alarmPulse = 0.72f
                + Mathf.Sin(time * 12f) * 0.28f;
            Quaternion camRot = _camera != null
                ? _camera.transform.rotation : Quaternion.identity;

            foreach (LampUnit lamp in _lamps)
            {
                bool alarm = _lampAlarm && lamp.AlarmCapable;
                float flicker = LampFlicker(lamp, time);
                lamp.Level = flicker;
                float level = flicker * _lampAmbientScale;
                if (alarm) level *= alarmPulse * 1.25f;
                Color color = alarm
                    ? new Color(1f, 0.22f, 0.12f)
                    : lamp.BaseColor;

                bool spotOn = lamp.Rank < spotBudget
                    && lamp.Distance < 22f;
                bool pointOn = lamp.Rank < pointBudget
                    && lamp.Distance < 16f;
                lamp.Spot.enabled = spotOn;
                lamp.Point.enabled = pointOn;
                if (spotOn)
                {
                    lamp.Spot.color = color;
                    lamp.Spot.intensity = lamp.BaseSpot * level;
                    bool shadow = lamp.Rank < shadowBudget;
                    lamp.Spot.shadows = shadow
                        ? LightShadows.Soft : LightShadows.None;
                    if (shadow)
                    {
                        lamp.Spot.shadowCustomResolution = 512;
                        lamp.Spot.shadowBias = 0.05f;
                        lamp.Spot.shadowNormalBias = 0.4f;
                        lamp.Spot.shadowNearPlane = 0.1f;
                        lamp.Spot.shadowStrength = 0.85f;
                    }
                }
                if (pointOn)
                {
                    lamp.Point.color = color;
                    lamp.Point.intensity = lamp.BasePoint * level;
                }

                // Bulb emission always tracks, even when the
                // real lights are culled, so fixtures read lit.
                if (lamp.BulbMat != null)
                {
                    lamp.BulbMat.color = color;
                    lamp.BulbMat.SetColor("_EmissionColor",
                        color * (2.3f * level));
                }

                // Glow: visible a long way (guidance), billboard.
                bool glowOn = lamp.Distance < 20f;
                lamp.GlowRenderer.enabled = glowOn;
                if (glowOn)
                {
                    lamp.GlowRenderer.transform.rotation = camRot;
                    float glowScale = 0.95f
                        * (0.92f + 0.08f * flicker);
                    lamp.GlowRenderer.transform.localScale =
                        Vector3.one * glowScale;
                    lamp.GlowMat.SetColor("_Color", color);
                    lamp.GlowMat.SetFloat("_Intensity",
                        0.55f * level);
                }

                // Cone: only for lamps running a real spot,
                // never on Low.
                bool coneOn = spotOn && _qualityLevel > 0;
                lamp.ConeRenderer.enabled = coneOn;
                if (coneOn)
                {
                    lamp.ConeMat.SetColor("_Color", color);
                    lamp.ConeMat.SetFloat("_Intensity",
                        (_qualityLevel == 2 ? 0.19f : 0.16f)
                        * level);
                }

                // Pool: full for active spots, faint for culled
                // lamps so the tunnel path still glows ahead.
                bool poolOn = lamp.Distance < 20f;
                lamp.PoolRenderer.enabled = poolOn;
                if (poolOn)
                {
                    lamp.PoolMat.SetColor("_Color", color);
                    lamp.PoolMat.SetFloat("_Intensity",
                        (spotOn ? 0.30f : 0.13f) * level);
                }
            }
        }

        /// <summary>One-line diagnostics for editor checks:
        /// totals, enabled lights/FX, alarm + quality state.</summary>
        private string LampLightingSummary()
        {
            int spots = 0, points = 0, cones = 0, glows = 0,
                pools = 0, shadows = 0;
            foreach (LampUnit lamp in _lamps)
            {
                if (lamp.Spot.enabled) spots++;
                if (lamp.Point.enabled) points++;
                if (lamp.Spot.enabled
                    && lamp.Spot.shadows != LightShadows.None)
                    shadows++;
                if (lamp.ConeRenderer.enabled) cones++;
                if (lamp.GlowRenderer.enabled) glows++;
                if (lamp.PoolRenderer.enabled) pools++;
            }
            return "LampLighting v" + Version + ": lamps="
                + _lamps.Count + " spots=" + spots
                + " points=" + points + " cones=" + cones
                + " glows=" + glows + " pools=" + pools
                + " shadowSpots=" + shadows
                + " quality=" + _qualityLevel
                + " alarm=" + _lampAlarm
                + " ambientScale="
                + _lampAmbientScale.ToString("0.00");
        }
    }
}
