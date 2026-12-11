Shader "MultiplayerJam/Default Spell Shockwave"
{
    Properties
    {
        _DistortionStrength ("Mirage Strength", Range(0, 0.04)) = 0.019
        [HideInInspector] _UseSceneColor ("Use Opaque Texture", Float) = 1
    }

    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "RenderType" = "Transparent" "Queue" = "Transparent" }
        Pass
        {
            Blend SrcAlpha OneMinusSrcAlpha
            Cull Back
            ZTest LEqual
            ZWrite Off

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareOpaqueTexture.hlsl"

            CBUFFER_START(UnityPerMaterial)
                float _DistortionStrength;
                float _UseSceneColor;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
                half4 color : COLOR;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                half3 normalWS : TEXCOORD1;
                half4 color : COLOR;
            };

            Varyings Vert(Attributes input)
            {
                Varyings output;
                output.positionWS = TransformObjectToWorld(input.positionOS.xyz);
                output.positionCS = TransformWorldToHClip(output.positionWS);
                output.normalWS = TransformObjectToWorldNormal(input.normalOS);
                output.color = input.color;
                return output;
            }

            half4 Frag(Varyings input) : SV_Target
            {
                float3 normal = normalize(input.normalWS);
                float3 view = normalize(GetWorldSpaceViewDir(input.positionWS));
                half grazing = 1.0h - saturate(dot(normal, view));
                half fresnel = smoothstep(0.12h, 0.96h, grazing);
                half edgeFade = 1.0h - smoothstep(0.72h, 1.0h, grazing);
                float time = _Time.y;
                float wave = sin(normal.y * 19.0 - time * 20.0 +
                    sin(normal.x * 8.0 + normal.z * 7.0) * 2.0);
                float counterWave = cos(normal.z * 15.0 + normal.x * 8.0 + time * 15.0);

                float2 uv = GetNormalizedScreenSpaceUV(input.positionCS);
                float2 normalVS = TransformWorldToViewDir(normal, true).xy;
                float2 mirage = (normalVS * (0.38 + wave * 0.28) +
                    float2(wave, counterWave) * 0.19) *
                    _DistortionStrength * (0.4 + grazing * 0.6) * input.color.a;
                float2 sampleUV = saturate(uv + mirage);
                float2 blur = normalVS * fresnel * 0.004 * input.color.a;
                half3 refracted = SampleSceneColor(sampleUV) * 0.5h +
                    SampleSceneColor(saturate(sampleUV - blur)) * 0.25h +
                    SampleSceneColor(saturate(sampleUV + blur)) * 0.25h;
                half sceneAvailable = step(0.5h, _UseSceneColor);
                half3 neutral = half3(0.72h, 0.77h, 0.82h);
                refracted = lerp(refracted, neutral, fresnel * 0.065h);
                half3 color = lerp(neutral, refracted, sceneAvailable);
                half alpha = lerp(fresnel * 0.12h, 0.32h + fresnel * 0.48h, sceneAvailable);
                return half4(color, alpha * edgeFade * input.color.a);
            }
            ENDHLSL
        }
    }
}
