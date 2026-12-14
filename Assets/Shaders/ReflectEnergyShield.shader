Shader "MultiplayerJam/Reflect Energy Shield"
{
    Properties
    {
        _ShieldColor ("Shield Color", Color) = (0.15, 0.7, 1, 0.38)
        _ShieldOpacity ("Opacity", Range(0, 1)) = 1
        _ShieldTexture ("Shield Texture", 2D) = "white" {}
        _RimPower ("Rim Power", Range(0.5, 8)) = 2.4
        _PulseSpeed ("Pulse Speed", Range(0, 20)) = 9
        _WaveScale ("Wave Scale", Range(0, 30)) = 8
        _ShellThickness ("Shell Thickness", Range(0, 0.08)) = 0
        [Enum(UnityEngine.Rendering.CullMode)] _Cull ("Cull", Float) = 2
    }

    SubShader
    {
        Tags
        {
            "RenderType" = "Transparent"
            "Queue" = "Transparent+20"
            "RenderPipeline" = "UniversalPipeline"
        }

        Pass
        {
            Name "ReflectEnergyShield"
            Tags { "LightMode" = "UniversalForward" }

            Blend SrcAlpha One
            ZWrite Off
            Cull [_Cull]

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
                float2 uv : TEXCOORD0;
            };

            struct Varyings
            {
                float4 positionHCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                half3 normalWS : TEXCOORD1;
                float2 uv : TEXCOORD2;
            };

            TEXTURE2D(_ShieldTexture);
            SAMPLER(sampler_ShieldTexture);

            CBUFFER_START(UnityPerMaterial)
                half4 _ShieldColor;
                float _ShieldOpacity;
                float4 _ShieldTexture_ST;
                float _RimPower;
                float _PulseSpeed;
                float _WaveScale;
                float _ShellThickness;
            CBUFFER_END

            Varyings Vert(Attributes input)
            {
                Varyings output;
                float3 expandedPositionOS = input.positionOS.xyz +
                    normalize(input.normalOS) * _ShellThickness;
                VertexPositionInputs positionInputs =
                    GetVertexPositionInputs(expandedPositionOS);
                VertexNormalInputs normalInputs =
                    GetVertexNormalInputs(input.normalOS);
                output.positionHCS = positionInputs.positionCS;
                output.positionWS = positionInputs.positionWS;
                output.normalWS = normalInputs.normalWS;
                output.uv = TRANSFORM_TEX(input.uv, _ShieldTexture);
                return output;
            }

            half4 Frag(Varyings input) : SV_Target
            {
                half3 normalWS = normalize(input.normalWS);
                half3 viewDirectionWS = SafeNormalize(
                    GetWorldSpaceViewDir(input.positionWS));
                half fresnel = pow(1.0h - saturate(
                    dot(normalWS, viewDirectionWS)), _RimPower);
                half wave = 0.78h + 0.22h * sin(
                    _Time.y * _PulseSpeed + input.positionWS.y * _WaveScale);
                half energy = saturate(fresnel * 1.35h + 0.1h) * wave;
                half4 pattern = SAMPLE_TEXTURE2D(_ShieldTexture, sampler_ShieldTexture, input.uv);
                half alpha = _ShieldColor.a * _ShieldOpacity * pattern.a * energy;
                half3 color = _ShieldColor.rgb * pattern.rgb *
                    (1.25h + fresnel * 2.5h) * wave;
                return half4(color, alpha);
            }
            ENDHLSL
        }
    }
}
