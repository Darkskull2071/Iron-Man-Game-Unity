using System;

namespace IronManGame
{
    /// <summary>
    /// FastNoiseLite-style noise (v0.1.21): single-file C#
    /// implementation following the design of Auburn's
    /// FastNoiseLite (MIT License, github.com/Auburn/
    /// FastNoiseLite) — seeded gradient noise with fractal
    /// Brownian motion, ridged fractal, cellular (Voronoi)
    /// noise and domain warp, all allocation-free. Written
    /// for this project (not a verbatim vendor copy) so it
    /// compiles with no package and survives the text-only
    /// GitHub updater. Output range is roughly -1..1 for
    /// gradient/fractal types, 0..1 for cellular distance.
    /// </summary>
    public class FastNoiseLite
    {
        public enum NoiseType
        {
            OpenSimplex2,   // gradient noise (simplex lattice)
            Perlin,         // gradient noise (square lattice)
            Cellular,       // Voronoi F1 distance
            Value           // interpolated hash values
        }

        public enum FractalType
        {
            None,
            FBm,
            Ridged,
            PingPong
        }

        private int _seed;
        private float _frequency = 0.01f;
        private NoiseType _noiseType = NoiseType.OpenSimplex2;
        private FractalType _fractalType = FractalType.FBm;
        private int _octaves = 4;
        private float _lacunarity = 2f;
        private float _gain = 0.5f;
        private float _weightedStrength;
        private float _pingPongStrength = 2f;
        private float _cellularJitter = 1f;
        private float _domainWarpAmp;

        public FastNoiseLite(int seed = 1337)
        {
            _seed = seed;
        }

        public void SetSeed(int seed) { _seed = seed; }
        public void SetFrequency(float frequency)
        {
            _frequency = frequency;
        }
        public void SetNoiseType(NoiseType type)
        {
            _noiseType = type;
        }
        public void SetFractalType(FractalType type)
        {
            _fractalType = type;
        }
        public void SetFractalOctaves(int octaves)
        {
            _octaves = Math.Max(1, Math.Min(8, octaves));
        }
        public void SetFractalLacunarity(float lacunarity)
        {
            _lacunarity = lacunarity;
        }
        public void SetFractalGain(float gain) { _gain = gain; }
        public void SetFractalWeightedStrength(float strength)
        {
            _weightedStrength = strength;
        }
        public void SetCellularJitter(float jitter)
        {
            _cellularJitter = jitter;
        }
        public void SetDomainWarpAmp(float amp)
        {
            _domainWarpAmp = amp;
        }

        /// <summary>Sample noise at (x, y). Applies frequency,
        /// optional domain warp, then fractal layering.</summary>
        public float GetNoise(float x, float y)
        {
            x *= _frequency;
            y *= _frequency;
            if (_domainWarpAmp > 0f)
            {
                // Warp by a second, offset fractal sample so
                // features bend organically (FastNoiseLite's
                // DomainWarp, simplified to one warp pass).
                float wx = Fractal(x + 5.2f, y + 1.3f);
                float wy = Fractal(x + 1.7f, y + 9.2f);
                x += wx * _domainWarpAmp;
                y += wy * _domainWarpAmp;
            }
            return Fractal(x, y);
        }

        /// <summary>Cellular edge distance F2-F1 (0 at cell
        /// borders, growing inside cells) — crack/plate
        /// patterns. 0..~0.7.</summary>
        public float GetCellularEdge(float x, float y)
        {
            float f1, f2;
            Cellular(x * _frequency, y * _frequency,
                out f1, out f2);
            return f2 - f1;
        }

        private float Fractal(float x, float y)
        {
            if (_fractalType == FractalType.None
                || _octaves <= 1)
                return Single(x, y, _seed);

            float amp = 1f;
            float ampSum = 0f;
            float sum = 0f;
            float fx = x, fy = y;
            for (int i = 0; i < _octaves; i++)
            {
                float n = Single(fx, fy, _seed + i * 1013);
                float weight = 1f;
                switch (_fractalType)
                {
                    case FractalType.Ridged:
                        n = 1f - Math.Abs(n);
                        n *= n;
                        weight = n;
                        break;
                    case FractalType.PingPong:
                        n = PingPong(n * _pingPongStrength);
                        weight = n;
                        break;
                    default: // FBm
                        weight = 0.5f + 0.5f * n;
                        break;
                }
                sum += n * amp;
                ampSum += amp;
                // Weighted strength: later octaves fade where
                // earlier ones are weak (FastNoiseLite trait).
                amp *= _gain * (1f - _weightedStrength
                    + _weightedStrength * weight);
                fx *= _lacunarity;
                fy *= _lacunarity;
            }
            float result = sum / ampSum;
            if (_fractalType == FractalType.Ridged)
                result = result * 2f - 1f;
            return result;
        }

        private static float PingPong(float t)
        {
            t -= (float)Math.Floor(t * 0.5f) * 2f;
            return t < 1f ? t * 2f - 1f : 3f - t * 2f;
        }

        private float Single(float x, float y, int seed)
        {
            switch (_noiseType)
            {
                case NoiseType.Perlin:
                    return GradientNoise(x, y, seed, false);
                case NoiseType.Value:
                    return ValueNoise(x, y, seed);
                case NoiseType.Cellular:
                    float f1, f2;
                    Cellular(x, y, out f1, out f2);
                    return Math.Min(1f, f1) * 2f - 1f;
                default:
                    return GradientNoise(x, y, seed, true);
            }
        }

        // ------------------------------------------------ hash

        private static int Hash(int seed, int x, int y)
        {
            int h = seed ^ (x * 374761393) ^ (y * 668265263);
            h = (h ^ (h >> 13)) * 1274126177;
            return h ^ (h >> 16);
        }

        private static float Hash01(int seed, int x, int y)
        {
            return (Hash(seed, x, y) & 0xffffff) / 16777216f;
        }

        // 8 unit gradients, FastNoiseLite-style lookup.
        private static readonly float[] GradX =
        {
            1f, 0.7071f, 0f, -0.7071f,
            -1f, -0.7071f, 0f, 0.7071f
        };
        private static readonly float[] GradY =
        {
            0f, 0.7071f, 1f, 0.7071f,
            0f, -0.7071f, -1f, -0.7071f
        };

        private static float GradientDot(int seed, int ix, int iy,
            float dx, float dy)
        {
            int g = Hash(seed, ix, iy) & 7;
            return GradX[g] * dx + GradY[g] * dy;
        }

        private static float Fade(float t)
        {
            return t * t * t * (t * (t * 6f - 15f) + 10f);
        }

        /// <summary>Gradient noise. simplex=true skews the
        /// lattice (OpenSimplex2 flavour: triangular cells,
        /// fewer axis artefacts); false is classic Perlin.</summary>
        private static float GradientNoise(float x, float y,
            int seed, bool simplex)
        {
            if (simplex)
            {
                const float skew = 0.36602540378f;   // (sqrt3-1)/2
                const float unskew = 0.21132486540f; // (3-sqrt3)/6
                float s = (x + y) * skew;
                int i = (int)Math.Floor(x + s);
                int j = (int)Math.Floor(y + s);
                float t = (i + j) * unskew;
                float x0 = x - (i - t);
                float y0 = y - (j - t);
                int i1 = x0 > y0 ? 1 : 0;
                int j1 = x0 > y0 ? 0 : 1;
                float x1 = x0 - i1 + unskew;
                float y1 = y0 - j1 + unskew;
                float x2 = x0 - 1f + 2f * unskew;
                float y2 = y0 - 1f + 2f * unskew;
                float n = 0f;
                n += SimplexCorner(seed, i, j, x0, y0);
                n += SimplexCorner(seed, i + i1, j + j1, x1, y1);
                n += SimplexCorner(seed, i + 1, j + 1, x2, y2);
                // 70x normalizes the kernel sum to ~[-1, 1].
                return Clamp(70f * n, -1f, 1f);
            }
            int ix = (int)Math.Floor(x);
            int iy = (int)Math.Floor(y);
            float fx = x - ix;
            float fy = y - iy;
            float u = Fade(fx);
            float v = Fade(fy);
            float n00 = GradientDot(seed, ix, iy, fx, fy);
            float n10 = GradientDot(seed, ix + 1, iy, fx - 1f, fy);
            float n01 = GradientDot(seed, ix, iy + 1, fx, fy - 1f);
            float n11 = GradientDot(seed, ix + 1, iy + 1,
                fx - 1f, fy - 1f);
            float nx0 = n00 + u * (n10 - n00);
            float nx1 = n01 + u * (n11 - n01);
            return Clamp((nx0 + v * (nx1 - nx0)) * 1.4142f,
                -1f, 1f);
        }

        private static float SimplexCorner(int seed, int i, int j,
            float dx, float dy)
        {
            float t = 0.5f - dx * dx - dy * dy;
            if (t <= 0f) return 0f;
            t *= t;
            return t * t * GradientDot(seed, i, j, dx, dy);
        }

        private static float ValueNoise(float x, float y, int seed)
        {
            int ix = (int)Math.Floor(x);
            int iy = (int)Math.Floor(y);
            float fx = Fade(x - ix);
            float fy = Fade(y - iy);
            float v00 = Hash01(seed, ix, iy);
            float v10 = Hash01(seed, ix + 1, iy);
            float v01 = Hash01(seed, ix, iy + 1);
            float v11 = Hash01(seed, ix + 1, iy + 1);
            float vx0 = v00 + fx * (v10 - v00);
            float vx1 = v01 + fx * (v11 - v01);
            return (vx0 + fy * (vx1 - vx0)) * 2f - 1f;
        }

        /// <summary>Voronoi F1/F2 distances with jittered
        /// feature points (FastNoiseLite Cellular).</summary>
        private void Cellular(float x, float y,
            out float f1, out float f2)
        {
            int ix = (int)Math.Floor(x);
            int iy = (int)Math.Floor(y);
            f1 = float.MaxValue;
            f2 = float.MaxValue;
            for (int oy = -1; oy <= 1; oy++)
            for (int ox = -1; ox <= 1; ox++)
            {
                int cx = ix + ox;
                int cy = iy + oy;
                float px = cx + 0.5f + (Hash01(_seed, cx, cy)
                    - 0.5f) * _cellularJitter;
                float py = cy + 0.5f + (Hash01(_seed ^ 0x5f3, cx, cy)
                    - 0.5f) * _cellularJitter;
                float dx = px - x;
                float dy = py - y;
                float d = (float)Math.Sqrt(dx * dx + dy * dy);
                if (d < f1) { f2 = f1; f1 = d; }
                else if (d < f2) { f2 = d; }
            }
        }

        private static float Clamp(float v, float lo, float hi)
        {
            return v < lo ? lo : v > hi ? hi : v;
        }
    }
}
