Shader "MultiplayerJam/Default Spell Trace"
{
    Properties
    {
        [PerRendererData] _TraceOpacity ("Trace Opacity", Range(0, 1)) = 1
        [PerRendererData] _TraceGlow ("Trace Glow", Range(0, 3)) = 1
        [PerRendererData] _AirburstFragments ("Airburst Fragments", Float) = 0
        [PerRendererData] _ImpactEnergy ("Impact Energy", Range(0, 1)) = 0
        [PerRendererData] _TailDissolve ("Tail Dissolve", Range(0, 1)) = 0
        [PerRendererData] _AccentA ("First Accent", Color) = (0,0,0,0)
        [PerRendererData] _AccentMix ("Has Accent and Strength", Vector) = (0,0,0,0)
        [PerRendererData] _TraceShape ("Homing, Explosive, Ricochet, Gravity", Vector) = (0,0,0,0)
        [PerRendererData] _TraceDetail ("Scatter, Bleed, Wire, Grenade Smoke", Vector) = (0,0,0,0)
        [PerRendererData] _TraceSignature ("Piercing, Scorched Earth, Siphon, Frost", Vector) = (0,0,0,0)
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
                half _AirburstFragments;
                half _ImpactEnergy;
                half _TailDissolve;
                half4 _AccentA;
                float4 _AccentMix;
                float4 _TraceShape;
                float4 _TraceDetail;
                float4 _TraceSignature;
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

                // Keep the silhouette coordinates separate from the compressed gravity core.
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
                if (_TraceSignature.z > 0.0)
                {
                    float turn = along * 42.0 + time * 12.0;
                    float helixSide, helixDepth;
                    sincos(turn, helixSide, helixDepth);
                    float rotation = helixSide * 0.61;
                    float nearThread = abs(rail - rotation - zigzag);
                    float farThread = abs(rail + rotation - zigzag);
                    half nearCoil = (1.0h - smoothstep(0.025h, 0.145h, nearThread)) * (0.78h + helixDepth * 0.22h);
                    half farCoil = (1.0h - smoothstep(0.025h, 0.145h, farThread)) * (0.72h - helixDepth * 0.22h);
                    coil = max(nearCoil, farCoil) * _TraceSignature.z;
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
                half3 violet = half3(0.42h, 0.13h, 1.10h);
                half3 energy = input.color.rgb * (1.02h + pulse * 0.38h);
                half3 hotWhite = half3(1.48h, 1.98h, 2.20h);
                half hasAccent = step(0.5, _AccentMix.x);
                half3 accent = lerp(half3(0.49h, 0.29h, 1.0h), _AccentA.rgb, hasAccent);
                half3 coreColour = lerp(hotWhite, accent * 1.8h, hasAccent * 0.28h);
                half3 strandGlow = lerp(hotWhite, accent * 1.72h, 0.72h);
                half3 color = lerp(lerp(violet, accent * 0.65h, hasAccent * 0.65h), energy, body * 0.7h);
                float ringPhase = frac(along * 9.0 - time * 2.55) - 0.5;
                float ringDistance = abs(length(float2(ringPhase * 2.8, rail)) - 0.78);
                half shockRing = (1.0h - smoothstep(0.025h, 0.11h, ringDistance))
                    * _TraceShape.y * (0.20h + 0.28h * explosiveBeat);
                float nodePhase = abs(frac(along * 8.0 - time * 1.10) - 0.5);
                half ricochetNode = (1.0h - smoothstep(0.01h, 0.10h, nodePhase))
                    * (1.0h - smoothstep(0.05h, 0.30h, abs(rail - zigzag))) * _TraceShape.z;
                float swirl = sin(along * 64.0 + time * 13.0) * (0.40 + 0.22 * cos(along * 26.0 + time * 8.0));
                half gravityThread = (1.0h - smoothstep(0.018h, 0.09h, abs(abs(rail) - abs(swirl))))
                    * _TraceShape.w;
                float etchedTick = abs(frac(along * 15.0 - time * 3.1 + abs(rail) * 0.4) - 0.5);
                half piercingMark = (1.0h - smoothstep(0.035h, 0.15h, etchedTick))
                    * (1.0h - smoothstep(0.04h, 0.28h, abs(abs(rail) - 0.32)))
                    * _TraceSignature.x;
                float emberCell = floor(along * 32.0 - time * 3.0);
                float emberSide = lerp(-1.0, 1.0, step(0.5, frac(emberCell * 0.618)));
                float emberLift = frac(emberCell * 0.37 + time * 1.7);
                half ember = (1.0h - smoothstep(0.02h, 0.14h, abs(frac(along * 32.0 - time * 3.0) - 0.5)))
                    * (1.0h - smoothstep(0.025h, 0.18h, abs(rail - emberSide * (0.44 + emberLift * 0.51))))
                    * (1.0h - emberLift) * _TraceSignature.y;
                color = lerp(color, strandGlow, saturate(filaments * 0.82h));
                color = lerp(color, coreColour, core);
                color = lerp(color, strandGlow, fork * 0.78h);
                half cue = max(max(wire * 0.78h, coil * 0.86h), max(flecks * 0.78h, shockRing * 0.90h));
                cue = max(cue, max(max(ricochetNode, gravityThread), max(piercingMark, ember)) * 0.85h);
                color = lerp(color, strandGlow, saturate(cue * _TraceGlow));
                float spearWidth = saturate((1.0 - along) * 9.0) * 0.72 - 0.9 * saturate((0.92 - along) * 10.0);
                half spear = smoothstep(0.81h, 0.88h, along) *
                    (1.0h - smoothstep(spearWidth - 0.08h, spearWidth + 0.04h, abs(rail))) *
                    max(_TraceShape.x, _TraceSignature.x);
                color = lerp(color, lerp(half3(1.55h, 1.96h, 2.5h), half3(1.31h, 0.59h, 2.44h),
                    _TraceShape.x * (1.0h - _TraceSignature.x)), spear);
                color = lerp(color, half3(0.24h,1.53h,0.59h), coil * 0.88h);
                color = lerp(color, half3(1.8h,0.022h,0.07h), flecks * 0.9h);
                half wireNode = wire * smoothstep(.68h, .96h, pulse);
                color = lerp(color, half3(.105h, .044h, .36h), wire * 0.85h);
                half frost = _TraceSignature.w * smoothstep(.82h, .97h, explosiveBeat)
                    * (1.0h - smoothstep(.03h, .18h, abs(abs(rail) - .46h)));
                half homing = spear * _TraceShape.x;
                half3 cardLight = max(flecks * half3(2.9h, .024h, .12h), coil * half3(.10h, 2.6h, .73h));
                cardLight = max(cardLight, gravityThread * half3(.81h, .16h, 2.05h));
                cardLight = max(cardLight, homing * half3(1.53h, .30h, 2.5h));
                cardLight = max(cardLight, frost * half3(.25h, 1.60h, 2.6h));
                cardLight = max(cardLight, wireNode * half3(.55h, .24h, 2.45h));
                color += cardLight * saturate(_TraceGlow);
                color += cutoffGlow * _TraceGlow * half3(0.09h, 0.18h, 0.26h);
                half impact = _ImpactEnergy * smoothstep(0.88h, 1.0h, along)
                    * (1.0h - smoothstep(0.25h, 0.8h, abs(rail))) * saturate(_TraceGlow);
                color += impact * lerp(hotWhite, strandGlow, 0.63h);
                color = lerp(saturate(color), color, _TraceGlow);
                half detailOpacity = max(cue, fork * 0.62h);
                float fragmentPhase = frac(along * 12.0 - time * 7.0 + step(0.0, rail) * .5);
                float fragmentRail = .69 + (fragmentPhase - .45) * .43;
                half fragment = _AirburstFragments
                    * (1.0 - smoothstep(.065, .105, abs(fragmentPhase - .5)))
                    * (1.0 - smoothstep(.024, .077, abs(abs(rail) - fragmentRail)));
                color += fragment * half3(2.4h, 1.58h, .82h);
                half opacity = saturate(core * 0.88h + body * 0.48h + halo * 0.24h
                    + filaments * 0.30h + detailOpacity * 0.83h + spear * 0.74h + impact * 0.44h + frost * .48h + fragment);
                if (_TraceDetail.w > 0.0)
                {
                    float stream = along * 21.0 - time * 9.0;
                    float curl = .21 * sin(stream) + .12 * sin(stream * 1.8 + 1.7);
                    float spread = lerp(.87, .22, smoothstep(.3, 1.0, along));
                    float edge = abs(rail - curl) / spread;
                    float wisps = .53 + .27 * sin(stream * .84 + rail * 8.0)
                        + .20 * sin(stream * 1.72 - rail * 10.0);
                    half smoke = (1.0 - smoothstep(.16, 1.0, edge)) * wisps
                        * smoothstep(0.0, .13, along) * (1.0 - smoothstep(.91, 1.0, along))
                        * _TraceDetail.w * .78;
                    half alpha = opacity + smoke * (1.0h - opacity);
                    color = (color * opacity + half3(.15h, .16h, .18h) * smoke * (1.0h - opacity)) / max(.001h, alpha);
                    opacity = alpha;
                }
                return half4(color, opacity * fade * input.color.a * _TraceOpacity);
            }
            ENDHLSL
        }
    }
}
