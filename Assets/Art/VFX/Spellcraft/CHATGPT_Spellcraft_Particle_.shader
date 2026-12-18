Shader "MultiplayerJam/Spellcraft Particle"
{
    Properties
    {
        [HDR] _Core ("Core", Color) = (1.2, 1.5, 2.2, 1)
        [HDR] _Aura ("Aura", Color) = (0.25, 0.1, 1.2, 1)
        [Enum(Mote,0,ShockRing,1,RuneSeal,2,Spark,3)] _Shape ("Shape", Float) = 0
        _Strength ("Emission", Range(0, 4)) = 1
    }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "Queue"="Transparent" "RenderType"="Transparent" "IgnoreProjector"="True" }
        Pass
        {
            Cull Off
            ZWrite Off
            Blend One One
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
                float4 _Core, _Aura;
                float _Shape, _Strength;
            CBUFFER_END
            struct Attributes
            {
                float4 positionOS : POSITION;
                float2 uv : TEXCOORD0;
                half4 color : COLOR;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };
            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv : TEXCOORD0;
                half4 color : COLOR;
                UNITY_VERTEX_OUTPUT_STEREO
            };
            Varyings Vert(Attributes input)
            {
                Varyings output;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
                output.positionCS = TransformObjectToHClip(input.positionOS.xyz);
                output.uv = input.uv;
                output.color = input.color;
                return output;
            }
            half4 Frag(Varyings input) : SV_Target
            {
                float2 p = input.uv * 2.0 - 1.0;
                float r = length(p);
                float core, glow;
                if (_Shape < 0.5)
                {
                    core = 1.0 - smoothstep(0.03, 0.27, r);
                    glow = pow(saturate(1.0 - r), 2.5);
                }
                else if (_Shape < 1.5)
                {
                    float d = abs(r - 0.62);
                    core = 1.0 - smoothstep(0.012, 0.045, d);
                    glow = 1.0 - smoothstep(0.035, 0.26, d);
                }
                else if (_Shape < 2.5)
                {
                    float angle = atan2(p.y, p.x);
                    float ticks = pow(abs(cos(angle * 9.0 + _Time.y * 0.8)), 16.0);
                    float ring = 1.0 - smoothstep(0.01, 0.035, abs(r - 0.63));
                    float inner = 1.0 - smoothstep(0.008, 0.025, abs(r - 0.43));
                    float marks = ticks * smoothstep(0.60, 0.67, r) * (1.0 - smoothstep(0.76, 0.81, r));
                    core = saturate(ring * 0.8 + inner * 0.45 + marks);
                    glow = 1.0 - smoothstep(0.01, 0.23, abs(r - 0.61));
                }
                else
                {
                    float distanceToSpark = length(p * float2(1.0, 4.5));
                    core = 1.0 - smoothstep(0.02, 0.28, distanceToSpark);
                    glow = pow(saturate(1.0 - distanceToSpark), 1.7);
                }
                float fade = (1.0 - smoothstep(0.81, 0.99, r)) * input.color.a * _Strength;
                return half4((_Core.rgb * core + _Aura.rgb * glow) * input.color.rgb * fade, 0);
            }
            ENDHLSL
        }
    }
}
