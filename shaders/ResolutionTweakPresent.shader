// ResolutionTweakPresent.shader
//
// 单趟呈现：RawImage 纹理是 Futile.screen.renderTexture，_ContentRect 是它在大屏中的位置。
// 片元从屏幕 UV 反算源像素坐标，所有模式都在源纹理空间求值，不依赖 2× 中间图。
Shader "Hidden/ResolutionTweakPresent"
{
    Properties
    {
        _MainTex ("Texture", 2D) = "white" {}
    }

    SubShader
    {
        Cull Off ZWrite Off ZTest Always
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0
            #pragma multi_compile_local __ RT_SMOOTH RT_EDGE RT_FIVE
            #include "UnityCG.cginc"

            #if defined(RT_SMOOTH) && defined(SHADER_API_D3D11)
                // An independent sampler leaves Futile's shared Point RT untouched.
                Texture2D _MainTex;
                SamplerState linear_clamp_sampler;
                #define RT_LINEAR_SAMPLER
            #else
                sampler2D _MainTex;
            #endif
            float4 _ContentRect;         // normalized rect (left, bottom, width, height)
            float2 _SourceResolution;    // Futile source RT size in pixels
            float _Sharpness;

            float2 TexelSize() { return 1.0 / max(_SourceResolution, 1.0); }

            struct appdata { float4 vertex : POSITION; float2 uv : TEXCOORD0; };
            struct v2f { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; };

            v2f vert(appdata v) { v2f o; o.pos = UnityObjectToClipPos(v.vertex); o.uv = v.uv; return o; }

            float2 SourceUV(float2 screenUV)
            {
                float2 u = (screenUV - _ContentRect.xy) / max(_ContentRect.zw, 0.0001);
                return saturate(u);
            }

            #ifndef RT_LINEAR_SAMPLER
            float4 SampleTexel(float2 index)
            {
                index = clamp(index, 0.0, _SourceResolution - 1.0);
                return tex2D(_MainTex, (index + 0.5) * TexelSize());
            }

            float4 SampleSource(float2 uv)
            {
                // Texel n occupies [n, n+1). Only bilinear taps have a half-texel bias.
                return SampleTexel(floor(uv * _SourceResolution));
            }

            float4 FragNearest(float2 screenUV)
            {
                return SampleSource(SourceUV(screenUV));
            }

            // Manual bilinear: Futile's source RT uses Point filtering, so tex2D at
            // fractional texels snaps to the nearest texel. Interpolate four neighbours
            // explicitly so Smooth actually blends regardless of the source filter mode.
            float4 SampleBilinear(float2 texelPos)
            {
                float2 p = texelPos - 0.5;
                float2 baseP = floor(p);
                float2 f = frac(p);
                float4 c00 = SampleTexel(baseP);
                float4 c10 = SampleTexel(baseP + float2(1, 0));
                float4 c01 = SampleTexel(baseP + float2(0, 1));
                float4 c11 = SampleTexel(baseP + float2(1, 1));
                return lerp(lerp(c00, c10, f.x), lerp(c01, c11, f.x), f.y);
            }

            #endif

            #if defined(RT_SMOOTH)
            float4 FragSmooth(float2 screenUV)
            {
                float2 sourceUV = SourceUV(screenUV) * _SourceResolution;
                float2 fracSourceUV = frac(sourceUV);
                float2 txoffset = clamp(fracSourceUV * _Sharpness, 0, 0.5)
                                - clamp((1 - fracSourceUV) * _Sharpness, 0, 0.5);
                float2 texelPos = floor(sourceUV) + 0.5 + txoffset;
                #ifdef RT_LINEAR_SAMPLER
                    return _MainTex.Sample(linear_clamp_sampler, texelPos * TexelSize());
                #else
                    return SampleBilinear(texelPos);
                #endif
            }

            #elif defined(RT_EDGE)
            // Scale2x with tolerance: neighbours count as equal when their colour
            // difference is below a threshold. This reduces sensitivity to small
            // background changes while preserving the original discrete colours.
            float3 SampleIdx(int2 p)
            {
                return SampleTexel(float2(p)).rgb;
            }

            float DistanceRGB(float3 a, float3 b)
            {
                float3 d = abs(a - b);
                return max(d.x, max(d.y, d.z));
            }

            float4 FragEdgePred(float2 screenUV)
            {
                float2 src = SourceUV(screenUV) * _SourceResolution;
                int2 p = (int2)floor(src);
                int2 side = (int2)step(0.5, frac(src)) * 2 - 1;
                int2 dx = int2(side.x, 0);
                int2 dy = int2(0, side.y);
                float3 center = SampleIdx(p);
                float3 x = SampleIdx(p + dx);
                float3 y = SampleIdx(p + dy);
                float3 oppositeX = SampleIdx(p - dx);
                float3 oppositeY = SampleIdx(p - dy);

                // Evaluate only the Scale2x quadrant containing this fragment.
                // A fixed equality threshold can flip a bright UI pixel to the
                // background when two dark neighbours differ by just one code.
                // Scale the tolerance to local contrast. Confident matches still
                // select an exact palette entry; only ambiguous corners blend.
                float3 candidate = side.x == side.y ? y : x;
                float contrast = DistanceRGB(center, candidate);
                float same = DistanceRGB(x, y);
                float different = min(DistanceRGB(x, oppositeY), DistanceRGB(y, oppositeX));
                float lo = max(0.018, 0.16 * contrast);
                float hi = max(0.045, 0.45 * contrast);
                float weight = (1 - smoothstep(lo, hi, same)) * smoothstep(lo, hi, different);
                return float4(lerp(center, candidate, weight), 1);
            }

            #elif defined(RT_FIVE)
            float Stabilize(float d)
            {
                return max(0.0, d - 0.02);
            }

            float4 FragFiveTap(float2 screenUV)
            {
                float2 uv = SourceUV(screenUV);
                float2 off = (1.0 / 3.0) * TexelSize();
                float3 center = SampleSource(uv).rgb;
                float3 i1 = SampleSource(uv + float2(-off.x,  off.y)).rgb;
                float3 i2 = SampleSource(uv + float2( off.x,  off.y)).rgb;
                float3 i3 = SampleSource(uv + float2( off.x, -off.y)).rgb;
                float3 i4 = SampleSource(uv + float2(-off.x, -off.y)).rgb;
                float3 dt = float3(1, 1, 1);
                // A dead zone reduces background-driven colour drift on
                // semi-transparent UI edges without removing the adaptive response at real edges.
                float ko1 = Stabilize(dot(abs(i1 - center), dt));
                float ko2 = Stabilize(dot(abs(i2 - center), dt));
                float ko3 = Stabilize(dot(abs(i3 - center), dt));
                float ko4 = Stabilize(dot(abs(i4 - center), dt));
                float k1 = min(Stabilize(dot(abs(i1 - i3), dt)), max(ko1, ko3));
                float k2 = min(Stabilize(dot(abs(i2 - i4), dt)), max(ko2, ko4));
                float w1 = k2; if (ko3 < ko1) w1 *= ko3 / max(ko1, 0.0001);
                float w2 = k1; if (ko4 < ko2) w2 *= ko4 / max(ko2, 0.0001);
                float w3 = k2; if (ko1 < ko3) w3 *= ko1 / max(ko3, 0.0001);
                float w4 = k1; if (ko2 < ko4) w4 *= ko2 / max(ko4, 0.0001);
                // On a high-contrast corner, near-zero directional weights
                // must not amplify a tiny background change into a full swap.
                // Keep the original weights when direction is well supported.
                float sum = w1 + w2 + w3 + w4;
                float contrast = max(max(ko1, ko2), max(ko3, ko4));
                float keep = 0.001 + max(0.0, 0.15 * contrast - 0.25 * sum);
                return float4((w1 * i1 + w2 * i2 + w3 * i3 + w4 * i4 + keep * center) / (sum + keep), 1);
            }

            #endif

            fixed4 frag(v2f i) : SV_Target
            {
                float2 uv = i.uv;
                if (uv.x < _ContentRect.x || uv.x >= _ContentRect.x + _ContentRect.z ||
                    uv.y < _ContentRect.y || uv.y >= _ContentRect.y + _ContentRect.w) return float4(0,0,0,1);
                #if defined(RT_SMOOTH)
                    return FragSmooth(uv);
                #elif defined(RT_EDGE)
                    return FragEdgePred(uv);
                #elif defined(RT_FIVE)
                    return FragFiveTap(uv);
                #else
                    return FragNearest(uv);
                #endif
            }
            ENDCG
        }
    }
    Fallback Off
}
