Shader "MultiplayerJam/Heavy Footed Surface Decal"
{
    Properties
    {
        [PerRendererData] _Fade ("Opacity", Range(0, 1)) = 1
        [PerRendererData] _Seed ("Pattern Rotation", Float) = 0
    }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "Queue"="Transparent-10" "RenderType"="Transparent" "DisableBatching"="True" }
        Pass
        {
            Blend SrcAlpha OneMinusSrcAlpha
            Cull Front
            ZWrite Off
            ZTest Always

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"

            CBUFFER_START(UnityPerMaterial)
                float _Fade;
                float _Seed;
            CBUFFER_END

            float4 Vert(float3 positionOS : POSITION) : SV_POSITION
            {
                return TransformObjectToHClip(positionOS);
            }

            float DistanceToCrack(float angle, float travel, float spread, float sector)
            {
                float id = sector - 8.0 * floor(sector / 8.0);
                float span = lerp(0.66, 0.99, frac(sin(id * 47.23 + 2.0) * 43758.54));
                if (travel > span)
                    return 1.0;

                float bend = sin(travel * 25.0 + id * 2.1) * 0.13
                    + sin(travel * 59.0 + id * 5.7) * 0.052;
                float offset = angle - sector - bend;
                float distanceToCore = abs(offset) * spread;
                float branch = travel - (0.22 + frac(id * 0.37) * 0.34);
                if (branch > 0.0 && branch < 0.26)
                {
                    float side = fmod(id, 2.0) < 1.0 ? -1.0 : 1.0;
                    float split = side * (branch * 1.65 + sin(branch * 37.0) * branch * 0.22);
                    distanceToCore = min(distanceToCore, abs(offset - split) * spread + 0.006 + 0.034 * branch);
                }
                return distanceToCore;
            }

            half4 Frag(float4 positionCS : SV_POSITION) : SV_Target
            {
                float2 uv = positionCS.xy / _ScaledScreenParams.xy;
                float depth = SampleSceneDepth(uv);
                #if UNITY_REVERSED_Z
                    clip(depth - 0.000001);
                #else
                    clip(0.999999 - depth);
                    depth = lerp(UNITY_NEAR_CLIP_VALUE, 1.0, depth);
                #endif

                // Paint the first opaque surface along the camera ray, including vertical geometry.
                float3 world = ComputeWorldSpacePosition(uv, depth, UNITY_MATRIX_I_VP);
                float3 localPosition = TransformWorldToObject(world);
                float travel = length(localPosition);
                clip(1.0 - travel);
                clip(localPosition.y + 0.32);
                float spread = max(0.045, length(localPosition.xz)) * (TWO_PI / 8.0);
                float angle = (atan2(localPosition.z, localPosition.x + 0.00001) + _Seed) * (8.0 / TWO_PI);
                angle += localPosition.y * 1.7 + sin(localPosition.y * 12.0) * 0.20;
                float sector = floor(angle + 0.5);
                float crack = DistanceToCrack(angle, travel, spread, sector);
                float width = lerp(0.030, 0.006, travel);
                float aa = clamp(fwidth(crack), 0.0016, 0.009);
                half core = 1.0 - smoothstep(width * 0.59 - aa, width * 0.59 + aa, crack);
                half rim = 1.0 - smoothstep(width - aa, width + aa, crack);
                half opacity = max(core * 0.96, rim * 0.90) * _Fade;
                clip(opacity - 0.005);
                half3 ember = half3(1.0, 0.38, 0.09) *
                    (0.78 + 0.22 * sin(travel * 80.0 + sector * 2.4));
                return half4(lerp(ember, half3(0.027, 0.010, 0.016), core), opacity);
            }
            ENDHLSL
        }
    }
}
