Shader "MultiplayerJam/Default Spell Trace"
{
    Properties
    {
        [PerRendererData] _TraceOpacity ("Trace Opacity", Range(0, 1)) = 1
        [PerRendererData] _TraceGlow ("Trace Glow", Range(0, 3)) = 1
        [PerRendererData] _TailDissolve ("Tail Dissolve", Range(0, 1)) = 0
        [PerRendererData] _CasterTint ("Caster", Color) = (0,0,0,0)
        [PerRendererData] _AccentA ("First Accent", Color) = (0,0,0,0)
        [PerRendererData] _AccentB ("Second Accent", Color) = (0,0,0,0)
        [PerRendererData] _AccentC ("Third Accent", Color) = (0,0,0,0)
        [PerRendererData] _AccentMix ("Accent Count and Strength", Vector) = (0,0,0,0)
        [PerRendererData] _TraceShape ("Homing, Explosive, Ricochet, Gravity", Vector) = (0,0,0,0)
        [PerRendererData] _TraceDetail ("Scatter, Bleed, Wire", Vector) = (0,0,0,0)
    }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "RenderType"="Transparent" "Queue"="Transparent+5" }
        Pass
        {
            Blend SrcAlpha OneMinusSrcAlpha
            Cull Off
            ZWrite Off
            ZTest LEqual

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
                half _TraceOpacity;
                half _TraceGlow;
                half _TailDissolve;
                half4 _CasterTint;
                half4 _AccentA;
                half4 _AccentB;
                half4 _AccentC;
                float4 _AccentMix;
                float4 _TraceShape;
                float4 _TraceDetail;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
                float2 uv : TEXCOORD0;
                half4 color : COLOR;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv : TEXCOORD0;
                half4 color : COLOR;
            };

            Varyings Vert(Attributes input)
            {
                Varyings output;
                output.positionCS = TransformObjectToHClip(input.positionOS.xyz);
                output.uv = input.uv;
                output.color = input.color;
                return output;
            }

            half4 Frag(Varyings input) : SV_Target
            {
                float along = input.uv.x;
                float across = input.uv.y * 2.0 - 1.0;
                float time = _Time.y;
                float drift = along * (57.0 + 32.0 * _AccentMix.y) - time * (18.0 + 14.0 * _AccentMix.y);
                float pulse = pow(0.5 + 0.5 * sin(drift), 5.0);
                float jitter = sin(along * 113.0 - time * 14.0) * 0.12;
                float front = lerp(-0.12, 1.11, _TailDissolve);
                float distanceFromFront = along - front;
                float fade = smoothstep(-0.055, 0.075, distanceFromFront);
                float cutoffGlow = (1.0 - smoothstep(0.02, 0.085, abs(distanceFromFront))) *
                    smoothstep(0.0, 0.10, _TailDissolve);

                // Keep the original surface for the caster rim. Card patterns share the interior.
                float rail = across;
                float compression = _TraceShape.w * (0.22 + 0.23 * sin(along * 26.0 + time * 8.0));
                across /= 1.0 - max(0.0, compression);
                float saw = 1.0 - 4.0 * abs(frac(along * 8.0 - time * 1.10) - 0.5);
                float zigzag = saw * _TraceShape.z * 0.22;
                float explosiveBeat = 0.5 + 0.5 * sin(along * 23.0 - time * 15.0);
                explosiveBeat *= explosiveBeat;
                half core = 1.0h - smoothstep(0.075h, 0.25h + explosiveBeat * _TraceShape.y * 0.32h,
                    abs(across - jitter * 0.28 - zigzag));
                half body = 1.0h - smoothstep(0.27h, 0.65h, abs(across));
                half halo = (1.0h - smoothstep(0.47h, 1.0h, abs(across))) * (1.0h - body);
                float filamentA = abs(across - (0.46 + jitter + sin(drift * 0.61) * 0.17));
                float filamentB = abs(across + (0.52 - jitter + cos(drift * 0.54) * 0.15));
                half filamentLeft = (1.0h - smoothstep(0.016h, 0.102h, filamentA)) * (0.45h + pulse * 0.55h);
                half filamentRight = (1.0h - smoothstep(0.016h, 0.102h, filamentB)) * (0.45h + pulse * 0.55h);
                half filaments = max(filamentLeft, filamentRight);
                filaments *= _TraceGlow;
                halo *= _TraceGlow;

                half coil = 0.0h;
                if (_TraceShape.x > 0.0)
                {
                    float turn = along * (24.0 + _TraceShape.x * 15.0) - time * 12.0;
                    float helixSide, helixDepth;
                    sincos(turn, helixSide, helixDepth);
                    float rotation = helixSide * (0.38 + _TraceShape.x * 0.27);
                    float nearThread = abs(rail - rotation - zigzag);
                    float farThread = abs(rail + rotation - zigzag);
                    half nearCoil = (1.0h - smoothstep(0.025h, 0.145h, nearThread)) * (0.78h + helixDepth * 0.22h);
                    half farCoil = (1.0h - smoothstep(0.025h, 0.145h, farThread)) * (0.72h - helixDepth * 0.22h);
                    coil = max(nearCoil, farCoil) * _TraceShape.x;
                }

                half fork = 0.0h;
                half flecks = 0.0h;
                half wire = 0.0h;
                if (any(_TraceDetail.xyz > 0.0))
                {
                    float forkSpread = 0.17 + smoothstep(0.16, 0.92, frac(along * 3.0 - time * 0.75)) * 0.54;
                    fork = (1.0h - smoothstep(0.014h, 0.093h, abs(abs(rail) - forkSpread))) * _TraceDetail.x;
                    float cell = floor(along * 46.0 + time * 2.0);
                    float side = lerp(-1.0, 1.0, step(0.5, frac(cell * 0.618)));
                    float dash = 1.0 - smoothstep(0.08, 0.25, abs(frac(along * 46.0 + time * 2.0) - 0.5));
                    flecks = dash * (1.0h - smoothstep(0.025h, 0.115h, abs(rail - side * 0.80h))) * _TraceDetail.y;
                    float guides = abs(abs(rail) - 0.64);
                    wire = (1.0h - smoothstep(0.018h, 0.069h, guides)) * _TraceDetail.z * (0.50h + 0.50h * pulse);
                }
                // A stable caster-coloured rim surrounds independent, moving card colours.
                half3 violet = lerp(half3(0.42h, 0.13h, 1.10h), _CasterTint.rgb * 1.08h, _CasterTint.a);
                half3 energy = input.color.rgb * (1.02h + pulse * 0.38h);
                half3 hotWhite = half3(1.48h, 1.98h, 2.20h);
                float laneCount = max(1.0, _AccentMix.x);
                float lane = floor(frac(along * (1.4 + _AccentMix.y) - time * 0.55) * laneCount);
                half3 accent = lane < 0.5 ? _AccentA.rgb : lane < 1.5 ? _AccentB.rgb : _AccentC.rgb;
                half3 leftAccent = _AccentMix.x > 1.5 ? _AccentB.rgb : _AccentA.rgb;
                half3 rightAccent = _AccentMix.x > 2.5 ? _AccentC.rgb : _AccentA.rgb;
                half3 strandColour = lerp(rightAccent, leftAccent, step(filamentRight, filamentLeft));
                half hasCards = step(0.5, _AccentMix.x);
                half3 cardCore = accent * (1.45h + pulse * 0.72h) + 0.14h;
                half3 coreColour = lerp(hotWhite, cardCore, hasCards);
                half3 strandGlow = lerp(hotWhite, strandColour * (1.27h + _AccentMix.y * 0.6h), hasCards);
                half3 color = lerp(violet, energy, body * (1.0h - _CasterTint.a * 0.42h));
                color = lerp(color, strandGlow, saturate(filaments * 0.72h));
                coreColour = lerp(coreColour, half3(2.15h, 1.0h, 0.19h), explosiveBeat * _TraceShape.y * 0.76h);
                color = lerp(color, coreColour, core);
                color = lerp(color, strandGlow, fork * 0.78h);
                color = lerp(color, half3(0.24h, 1.50h, 1.85h), wire * 0.85h);
                color = lerp(color, half3(0.73h, 2.0h, 0.28h), coil * 0.82h);
                color = lerp(color, half3(1.75h, 0.10h, 0.28h), flecks);
                half casterEdge = (1.0h - smoothstep(0.035h, 0.14h, abs(abs(rail) - 0.84h))) * _CasterTint.a;
                color = lerp(color, violet, casterEdge * 0.90h);
                color += cutoffGlow * _TraceGlow * half3(0.09h, 0.18h, 0.26h);
                color = lerp(saturate(color), color, _TraceGlow);
                half opacity = saturate(core * 0.89h + body * 0.54h + halo * 0.27h + filaments * 0.47h +
                    coil * 0.75h + fork * 0.65h + wire * 0.55h + flecks * 0.72h + casterEdge * 0.40h);
                return half4(color, opacity * fade * input.color.a * _TraceOpacity);
            }
            ENDHLSL
        }
    }
}
