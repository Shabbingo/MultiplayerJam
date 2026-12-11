Shader "MultiplayerJam/Default Spell Ground Wind"
{
    Properties
    {
        _Opacity ("Wind Opacity", Range(0, 1)) = 0.6
    }
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "RenderType" = "Transparent" "Queue" = "Transparent+1" }
        Pass
        {
            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite Off
            Cull Off

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
                half _Opacity;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
                float2 uv : TEXCOORD0;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv : TEXCOORD0;
            };

            Varyings Vert(Attributes input)
            {
                Varyings output;
                output.positionCS = TransformObjectToHClip(input.positionOS.xyz);
                output.uv = input.uv;
                return output;
            }

            half4 Frag(Varyings input) : SV_Target
            {
                float2 p = input.uv * 2.0 - 1.0;
                float r = length(p);
                float angle = atan2(p.y, p.x);
                float drift = _Time.y * 4.0;
                float gusts = 0.5 + 0.5 * sin(angle * 13.0 + drift +
                    sin(angle * 7.0 - drift) * 1.1 + r * 13.0);
                float turbulentEdge = 0.88 + 0.038 * sin(angle * 9.0 + drift);
                float nose = smoothstep(0.56, turbulentEdge, r) *
                    (1.0 - smoothstep(turbulentEdge, 1.0, r));
                float wake = smoothstep(0.38, 0.72, r) *
                    (1.0 - smoothstep(0.77, 0.93, r));
                float wisps = pow(gusts, 3.0) * wake;
                half alpha = (nose * (0.36 + 0.58 * gusts) + 0.52 * wisps) * _Opacity;
                return half4(0.76h, 0.8h, 0.84h, saturate(alpha));
            }
            ENDHLSL
        }
    }
}
