Shader "MultiplayerJam/Arcane Surface"
{
    Properties
    {
        [Enum(Portal,0,ScorchedGround,1,Heat,2,Smoke,3)] _Mode ("Surface", Float) = 0
        [MainTexture] _MainTex ("Smoke Mask", 2D) = "white" {}
        [HDR] _Accent ("Accent", Color) = (0.48,0.19,1.65,1)
        [HDR] _FissureCore ("Fissure Core", Color) = (2.8,1.20,.20,1)
        _Crust ("Crust", Color) = (.065,.022,.016,1)
        [PerRendererData] _StageEnergy ("Stage Energy", Float) = 1
    }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "Queue"="Transparent+8" "RenderType"="Transparent" }
        Pass
        {
            Blend SrcAlpha OneMinusSrcAlpha
            Cull Off
            ZWrite Off
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareOpaqueTexture.hlsl"
            TEXTURE2D(_MainTex);
            SAMPLER(sampler_MainTex);
            CBUFFER_START(UnityPerMaterial)
                half4 _Accent;
                half4 _FissureCore;
                half4 _Crust;
                float _Mode;
                half _StageEnergy;
            CBUFFER_END
            struct In
            {
                float4 positionOS : POSITION;
                float2 uv : TEXCOORD0;
                half4 color : COLOR;
            };
            struct Out
            {
                float4 positionCS : SV_POSITION;
                float2 uv : TEXCOORD0;
                float4 screen : TEXCOORD1;
                half alpha : COLOR;
            };
            Out Vert(In input)
            {
                Out o;
                o.positionCS = TransformObjectToHClip(input.positionOS.xyz);
                o.screen = ComputeScreenPos(o.positionCS);
                o.uv = input.uv;
                o.alpha = input.color.a;
                return o;
            }
            float Hash(float2 p) { return frac(sin(dot(p,float2(127.1,311.7))) * 43758.5453); }
            half4 Frag(Out input) : SV_Target
            {
                float2 p = input.uv * 2.0 - 1.0;
                float r = length(p);
                float t = _Time.y;
                float a = atan2(p.y,p.x);
                float inside = 1.0 - smoothstep(.72,.79,r);
                float2 screen = input.screen.xy / input.screen.w;
                if (_Mode < .5)
                {
                    float wave = sin(r*28.0-t*6.0 + sin(a*5.0+t*2.0));
                    float2 warp = float2(sin(p.y*25.0+t*3.1), cos(p.x*20.0-t*2.6)) * .026 * inside;
                    half3 distorted = SampleSceneColor(saturate(screen+warp));
                    half3 rim = _Accent.rgb * (1.0 - smoothstep(.016,.063,abs(r-.75))) * 1.5;
                    float reflection = pow(saturate(.5+.5*sin(p.x*15.0 + p.y*6.0 + wave*.55 - t*1.35)), 11.0);
                    half3 inner = half3(.045,.015,.12) + _Accent.rgb * (.19 + reflection*.62 + wave*.05);
                    inner += distorted * .31 + reflection * half3(.40,.55,.74);
                    return half4(inner * inside + rim * _StageEnergy, max(inside*.87, saturate(length(rim)*.69)));
                }
                if (_Mode < 1.5)
                {
                    float2 grid = p * 7.5 + float2(sin(p.y*18.0), sin(p.x*15.0)) * .23;
                    float2 cell = floor(grid);
                    float2 local = frac(grid);
                    float nearest = 8.0;
                    float second = 8.0;
                    float plate = 0.0;
                    [unroll] for (int y = -1; y <= 1; y++)
                    {
                        [unroll] for (int x = -1; x <= 1; x++)
                        {
                            float2 offset = float2(x,y);
                            float2 seed = cell + offset;
                            float h = Hash(seed);
                            float2 delta = offset + .17 + .66 * float2(h, Hash(seed + 17.6)) - local;
                            float d = dot(delta,delta);
                            if (d < nearest)
                            {
                                second = nearest;
                                nearest = d;
                                plate = h;
                            }
                            else
                                second = min(second,d);
                        }
                    }
                    float edgeDistance = second - nearest;
                    float falloff = 1.0 - smoothstep(.48, .79, r + (plate - .5) * .12);
                    float glow = (1.0 - smoothstep(.02, .29, edgeDistance)) * falloff;
                    float magma = (1.0 - smoothstep(.015, .105, edgeDistance)) * falloff;
                    float surge = .73 + .27 * sin(t * 3.3 + r * 12.0 + plate * 3.0);
                    half3 crust = _Crust.rgb * (.45 + plate * .95) + _Accent.rgb * glow * .28;
                    half3 rgb = crust + glow * _Accent.rgb * (.48 + .20 * surge)
                        + magma * _FissureCore.rgb * surge * _StageEnergy;
                    return half4(rgb, saturate(falloff * .67 + glow * .23));
                }
                if (_Mode > 2.5)
                {
                    half density = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, input.uv).a;
                    return half4(_Accent.rgb * (.50h + density * .72h), density * input.alpha * .78h);
                }
                float wave = sin(p.y * 19.0 - t * 11.0 + sin(p.x * 11.0));
                half3 air = SampleSceneColor(saturate(screen + float2(wave, -wave*.4)*.015*inside));
                return half4(air + _Accent.rgb*.14, input.alpha*inside*.30);
            }
            ENDHLSL
        }
    }
}
