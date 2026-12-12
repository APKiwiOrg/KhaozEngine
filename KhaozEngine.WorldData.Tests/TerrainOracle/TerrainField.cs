using System;
using System.Numerics;
using System.Runtime.CompilerServices;

namespace KhaozEngine.Tests.WorldData.TerrainOracle
{
    internal sealed class TerrainField
    {
        readonly TerrainConfig _cfg;
        readonly BiomeBand[] _bands;
        volatile TerrainSculpt? _sculpt;

        public TerrainField(TerrainConfig config) : this(config, null) { }
        public TerrainField(TerrainConfig config, TerrainSculpt? sculpt)
        {
            _cfg = config ?? throw new ArgumentNullException(nameof(config));
            _bands = (config.Biomes is { Length: > 0 })
                ? config.Biomes
                : new[] { new BiomeBand { Start = float.NegativeInfinity, End = float.PositiveInfinity, Biome = BiomeId.Meadow, BaseHeight = 0f, HillAmplitude = 0f } };
            _sculpt = sculpt is { IsEmpty: false } ? sculpt : null;
        }

        public float WaterLevel => _cfg.WaterLevel;
        internal (float baseHeight, float hillAmp, BiomeId biome) ShapeAt(float z)
        {
            float blend = MathF.Max(1e-3f, _cfg.BiomeBlend);
            float wSum = 0f, baseH = 0f, hill = 0f, bestW = -1f;
            BiomeId best = _bands[0].Biome;
            for (int i = 0; i < _bands.Length; i++)
            {
                ref readonly BiomeBand b = ref _bands[i];
                float w = BandWeight(in b, blend, z);
                wSum += w;
                baseH += w * b.BaseHeight;
                hill += w * b.HillAmplitude;
                if (w > bestW) { bestW = w; best = b.Biome; }
            }
            if (wSum == 0f)
            {
                BiomeBandGapBlend gap = BiomeBandGapBlend.At(_bands, blend, z);
                ref readonly BiomeBand first = ref _bands[gap.FirstBand];
                baseH = gap.FirstWeight * first.BaseHeight;
                hill = gap.FirstWeight * first.HillAmplitude;
                if (gap.SecondBand >= 0)
                {
                    ref readonly BiomeBand second = ref _bands[gap.SecondBand];
                    baseH += gap.SecondWeight * second.BaseHeight;
                    hill += gap.SecondWeight * second.HillAmplitude;
                }
                best = _bands[gap.DominantBand].Biome;
            }
            else
            {
                baseH /= wSum;
                hill /= wSum;
            }
            return (baseH, hill, best);
        }
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static float BandWeight(in BiomeBand b, float blend, float z)
        {
            float rise = float.IsNegativeInfinity(b.Start) ? 1f : TerrainNoise.SmoothStep(b.Start - blend, b.Start + blend, z);
            float fall = float.IsPositiveInfinity(b.End) ? 1f : 1f - TerrainNoise.SmoothStep(b.End - blend, b.End + blend, z);
            return rise * fall;
        }
        public void SetSculpt(TerrainSculpt? sculpt) => _sculpt = sculpt is { IsEmpty: false } ? sculpt : null;
        public float SampleHeight(float x, float z) => SampleHeight(x, z, _sculpt);
        internal float SampleBaseHeight(float x, float z)
        {
            var shape = ShapeAt(z);
            float gentle = _cfg.GentleAmplitude * TerrainNoise.Fbm(x * _cfg.GentleFrequency, z * _cfg.GentleFrequency, _cfg.Seed);
            float detail = TerrainNoise.Turbulence(x * _cfg.DetailFrequency, z * _cfg.DetailFrequency, _cfg.Seed, _cfg.DetailOctaves);
            return shape.baseHeight + gentle + shape.hillAmp * detail;
        }

        float SampleHeight(float x, float z, TerrainSculpt? sculpt)
        {
            float h = SampleBaseHeight(x, z);
            var feats = _cfg.Features;
            if (feats != null)
                for (int i = 0; i < feats.Length; i++)
                    h = feats[i].Apply(x, z, h);

            if (sculpt != null)
                h += sculpt.SampleDelta(x, z);
            return h;
        }
        public Vector3 SampleNormal(float x, float z)
        {
            TerrainSculpt? sculpt = _sculpt;
            float eps = sculpt is null ? 1f : sculpt.CellSize;
            float hxp = SampleHeight(x + eps, z, sculpt), hxm = SampleHeight(x - eps, z, sculpt);
            float hzp = SampleHeight(x, z + eps, sculpt), hzm = SampleHeight(x, z - eps, sculpt);
            var n = new Vector3(-(hxp - hxm) / (2f * eps), 1f, -(hzp - hzm) / (2f * eps));
            return Vector3.Normalize(n);
        }
        public BiomeId SampleBiome(float x, float z) => ShapeAt(z).biome;
        public BiomeWeights SampleBiomeWeights(float x, float z)
        {
            float blend = MathF.Max(1e-3f, _cfg.BiomeBlend);
            Span<float> shares = stackalloc float[BiomeWeights.Count];
            float wSum = 0f, bestW = -1f;
            BiomeId best = _bands[0].Biome;
            for (int i = 0; i < _bands.Length; i++)
            {
                ref readonly BiomeBand b = ref _bands[i];
                float w = BandWeight(in b, blend, z);
                wSum += w;
                if ((uint)b.Biome < BiomeWeights.Count) shares[(int)b.Biome] += w;
                if (w > bestW) { bestW = w; best = b.Biome; }
            }
            if (wSum == 0f)
            {
                BiomeBandGapBlend gap = BiomeBandGapBlend.At(_bands, blend, z);
                BiomeBand first = _bands[gap.FirstBand];
                if ((uint)first.Biome < BiomeWeights.Count) shares[(int)first.Biome] += gap.FirstWeight;
                if (gap.SecondBand >= 0)
                {
                    BiomeBand second = _bands[gap.SecondBand];
                    if ((uint)second.Biome < BiomeWeights.Count) shares[(int)second.Biome] += gap.SecondWeight;
                }
                best = _bands[gap.DominantBand].Biome;
                return new BiomeWeights(shares, best);
            }
            for (int s = 0; s < shares.Length; s++) shares[s] /= wSum;
            return new BiomeWeights(shares, best);
        }
    }
}
