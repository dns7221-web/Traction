// Cel-shaded terrain for URP. Deliberately narrow: exactly 4 splat layers, no normal/mask maps,
// no holes, no terrain instancing — which is all TractionTerrainLayerBuilder produces. URP's
// TerrainLit handles all of those cases and is far larger as a result.
//
// The anime look comes from quantizing the diffuse term into three bands and tinting the shaded
// bands toward blue rather than just darkening them. PBR falloff is what makes stylized textures
// still read as realistic, so the ramp replaces it entirely.
Shader "Traction/Toon Terrain"
{
    Properties
    {
        [Header(Toon Ramp)]
        // Shaded side is tinted cool. Anime shadows shift hue, they don't just lose value.
        _ShadeColor("Shade Color", Color) = (0.54, 0.58, 0.76, 1)
        _MidColor("Mid Tone Color", Color) = (0.79, 0.82, 0.91, 1)
        // Where the two terminators sit along the half-lambert term.
        _ShadeStep("Shade Step", Range(0, 1)) = 0.46
        _MidStep("Mid Step", Range(0, 1)) = 0.60
        // Band edge softness. Near zero is hard cel; a little softness reads better on huge surfaces.
        _StepFeather("Step Feather", Range(0.001, 0.3)) = 0.035
        [Header(Light Response)]
        _AmbientStrength("Ambient Strength", Range(0, 2)) = 0.9
        _ShadowStrength("Received Shadow Strength", Range(0, 1)) = 0.85

        // Bound by the terrain system, not by hand.
        [HideInInspector] _Control("Control (RGBA)", 2D) = "red" {}
        [HideInInspector] _Splat0("Layer 0", 2D) = "grey" {}
        [HideInInspector] _Splat1("Layer 1", 2D) = "grey" {}
        [HideInInspector] _Splat2("Layer 2", 2D) = "grey" {}
        [HideInInspector] _Splat3("Layer 3", 2D) = "grey" {}
    }

    SubShader
    {
        // TerrainCompatible lets the terrain system accept this as a material template.
        // Geometry-100 matches URP's terrain queue so it draws before regular opaques.
        Tags
        {
            "Queue" = "Geometry-100"
            "RenderType" = "Opaque"
            "RenderPipeline" = "UniversalPipeline"
            "TerrainCompatible" = "True"
            "IgnoreProjector" = "True"
        }

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

        CBUFFER_START(UnityPerMaterial)
            half4 _ShadeColor;
            half4 _MidColor;
            half _ShadeStep;
            half _MidStep;
            half _StepFeather;
            half _AmbientStrength;
            half _ShadowStrength;
        CBUFFER_END

        // Written by the terrain system per terrain, not per material — same buffer name URP uses.
        CBUFFER_START(_Terrain)
            half4 _Splat0_ST, _Splat1_ST, _Splat2_ST, _Splat3_ST;
        CBUFFER_END

        TEXTURE2D(_Control);    SAMPLER(sampler_Control);
        TEXTURE2D(_Splat0);     SAMPLER(sampler_Splat0);
        TEXTURE2D(_Splat1);
        TEXTURE2D(_Splat2);
        TEXTURE2D(_Splat3);

        struct TerrainAttributes
        {
            float4 positionOS : POSITION;
            float3 normalOS   : NORMAL;
            float2 texcoord   : TEXCOORD0;
        };

        // Blends the four layers by the control map. Terrain guarantees the weights sum to 1, but a
        // half-precision control map can drift, and unnormalized weights visibly brighten seams.
        half3 SampleSplatAlbedo(float2 terrainUV)
        {
            half4 control = SAMPLE_TEXTURE2D(_Control, sampler_Control, terrainUV);
            control /= max(dot(control, half4(1.0h, 1.0h, 1.0h, 1.0h)), 1e-4h);

            half3 albedo = control.r * SAMPLE_TEXTURE2D(_Splat0, sampler_Splat0, TRANSFORM_TEX(terrainUV, _Splat0)).rgb;
            albedo += control.g * SAMPLE_TEXTURE2D(_Splat1, sampler_Splat0, TRANSFORM_TEX(terrainUV, _Splat1)).rgb;
            albedo += control.b * SAMPLE_TEXTURE2D(_Splat2, sampler_Splat0, TRANSFORM_TEX(terrainUV, _Splat2)).rgb;
            albedo += control.a * SAMPLE_TEXTURE2D(_Splat3, sampler_Splat0, TRANSFORM_TEX(terrainUV, _Splat3)).rgb;
            return albedo;
        }
        ENDHLSL

        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode" = "UniversalForward" }

            HLSLPROGRAM
            #pragma vertex ToonTerrainVertex
            #pragma fragment ToonTerrainFragment

            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile_fragment _ _SHADOWS_SOFT
            #pragma multi_compile_fog

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 terrainUV  : TEXCOORD0;
                float3 positionWS : TEXCOORD1;
                float3 normalWS   : TEXCOORD2;
                half   fogFactor  : TEXCOORD3;
            };

            Varyings ToonTerrainVertex(TerrainAttributes IN)
            {
                Varyings OUT;
                VertexPositionInputs positions = GetVertexPositionInputs(IN.positionOS.xyz);
                OUT.positionCS = positions.positionCS;
                OUT.positionWS = positions.positionWS;
                OUT.normalWS = TransformObjectToWorldNormal(IN.normalOS);
                OUT.terrainUV = IN.texcoord;
                OUT.fogFactor = ComputeFogFactor(positions.positionCS.z);
                return OUT;
            }

            half4 ToonTerrainFragment(Varyings IN) : SV_Target
            {
                half3 albedo = SampleSplatAlbedo(IN.terrainUV);
                float3 normalWS = normalize(IN.normalWS);

                Light mainLight = GetMainLight(TransformWorldToShadowCoord(IN.positionWS));
                half shadow = lerp(1.0h, mainLight.shadowAttenuation, _ShadowStrength);

                // Half-lambert instead of saturate(NdotL): a raw lambert puts the terminator at the
                // silhouette, which on near-flat ground means the whole surface sits in one band.
                half lightTerm = (dot(normalWS, mainLight.direction) * 0.5h + 0.5h) * shadow;

                half toMid = smoothstep(_ShadeStep - _StepFeather, _ShadeStep + _StepFeather, lightTerm);
                half toLit = smoothstep(_MidStep - _StepFeather, _MidStep + _StepFeather, lightTerm);

                half3 ramp = lerp(_ShadeColor.rgb, _MidColor.rgb, toMid);
                ramp = lerp(ramp, half3(1.0h, 1.0h, 1.0h), toLit);

                half3 color = albedo * ramp * mainLight.color;
                // Without ambient the shaded band goes to the tint colour times zero light and reads
                // as flat black at night or under cascades.
                color += albedo * SampleSH(normalWS) * _AmbientStrength;

                color = MixFog(color, IN.fogFactor);
                return half4(color, 1.0h);
            }
            ENDHLSL
        }

        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode" = "ShadowCaster" }

            ZWrite On
            ZTest LEqual
            ColorMask 0

            HLSLPROGRAM
            #pragma vertex ShadowVertex
            #pragma fragment ShadowFragment
            #pragma multi_compile_vertex _ _CASTING_PUNCTUAL_LIGHT_SHADOW

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Shadows.hlsl"

            float3 _LightDirection;
            float3 _LightPosition;

            float4 ShadowVertex(TerrainAttributes IN) : SV_POSITION
            {
                float3 positionWS = TransformObjectToWorld(IN.positionOS.xyz);
                float3 normalWS = TransformObjectToWorldNormal(IN.normalOS);

                #if _CASTING_PUNCTUAL_LIGHT_SHADOW
                    float3 lightDirectionWS = normalize(_LightPosition - positionWS);
                #else
                    float3 lightDirectionWS = _LightDirection;
                #endif

                float4 positionCS = TransformWorldToHClip(ApplyShadowBias(positionWS, normalWS, lightDirectionWS));
                #if UNITY_REVERSED_Z
                    positionCS.z = min(positionCS.z, UNITY_NEAR_CLIP_VALUE);
                #else
                    positionCS.z = max(positionCS.z, UNITY_NEAR_CLIP_VALUE);
                #endif
                return positionCS;
            }

            half4 ShadowFragment() : SV_Target
            {
                return 0;
            }
            ENDHLSL
        }

        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode" = "DepthOnly" }

            ZWrite On
            ColorMask R

            HLSLPROGRAM
            #pragma vertex DepthVertex
            #pragma fragment DepthFragment

            float4 DepthVertex(TerrainAttributes IN) : SV_POSITION
            {
                return TransformObjectToHClip(IN.positionOS.xyz);
            }

            half4 DepthFragment() : SV_Target
            {
                return 0;
            }
            ENDHLSL
        }

        Pass
        {
            Name "DepthNormals"
            Tags { "LightMode" = "DepthNormals" }

            ZWrite On

            HLSLPROGRAM
            #pragma vertex DepthNormalsVertex
            #pragma fragment DepthNormalsFragment

            struct DepthNormalsVaryings
            {
                float4 positionCS : SV_POSITION;
                float3 normalWS   : TEXCOORD0;
            };

            DepthNormalsVaryings DepthNormalsVertex(TerrainAttributes IN)
            {
                DepthNormalsVaryings OUT;
                OUT.positionCS = TransformObjectToHClip(IN.positionOS.xyz);
                OUT.normalWS = TransformObjectToWorldNormal(IN.normalOS);
                return OUT;
            }

            half4 DepthNormalsFragment(DepthNormalsVaryings IN) : SV_Target
            {
                return half4(NormalizeNormalPerPixel(IN.normalWS), 0.0h);
            }
            ENDHLSL
        }
    }

    Fallback "Hidden/Universal Render Pipeline/FallbackError"
}
