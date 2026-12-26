Shader "AOITest/CapsuleColor" {
   Properties { _Color("Color", Color) = (1,1,1,1) }
   SubShader {
       Tags { "RenderType"="Opaque" }
       Pass {
           CGPROGRAM
           #pragma vertex vert
           #pragma fragment frag
           #pragma multi_compile_instancing
           #pragma target 3.5
           #include "UnityCG.cginc"
           fixed4 _Color;
           struct appdata { float4 vertex : POSITION; UNITY_VERTEX_INPUT_INSTANCE_ID };
           float4 vert(appdata v) : SV_POSITION {
               UNITY_SETUP_INSTANCE_ID(v);
               return UnityObjectToClipPos(v.vertex);
           }
           fixed4 frag(float4 p:SV_POSITION) : SV_Target { return _Color; }
           ENDCG
       }
   }
}
