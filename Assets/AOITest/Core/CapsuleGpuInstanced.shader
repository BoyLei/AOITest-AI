Shader "AOITest/CapsuleGpuInstanced" {
    Properties {
        _Slots("Capsule slots",2D)="black" {}
        _AoiState("AOI State",2D)="black" {}
        _AoiData("Inverse map size, Show outside",Vector)=(0.005,0,1.2,0)
        _InsideTint("Inside", Color)=(1,1,1,1)
        _BufferTint("Buffer", Color)=(.439,.059,.090,1)
        _OutsideTint("Outside", Color)=(0,0,0,1)
    }
    SubShader {
        Tags {"RenderType"="Opaque"}
        Pass {
            ZWrite On
            CGPROGRAM
            #pragma target 4.5
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"

            sampler2D _Slots, _AoiState;
            float4 _AoiData;
            float4 _Slots_TexelSize;
            fixed4 _InsideTint, _BufferTint, _OutsideTint;

            struct Varying { float4 pos : SV_POSITION; fixed4 tint : COLOR0; };

            Varying vert(float4 vertex : POSITION, uint slotId : SV_InstanceID) {
                Varying o;
                float2 uv = (float2(slotId % 128u, slotId / 128u) + .5) * _Slots_TexelSize.xy;
                float4 slot = tex2Dlod(_Slots,float4(uv,0,0));
                float state = _AoiData.w > .5 ? slot.w / 3. : tex2Dlod(_AoiState,float4(slot.xy * _AoiData.x,0,0)).r;
                float signY = sign(vertex.y);
                float3 p = float3(slot.x + vertex.x * (2 * slot.z),
                    (_AoiData.z*.5) + signY * (_AoiData.z*.5 - slot.z) + (vertex.y - signY * .1) * (2 * slot.z),
                    slot.y + vertex.z * (2 * slot.z));
                bool excluded = slot.w < .5 || state < .16 || (state < .5 && _AoiData.y < .5);
                o.pos = excluded ? float4(2,2,2,1) : UnityWorldToClipPos(p);
                o.tint = state > .83 ? _InsideTint : state > .5 ? _BufferTint : _OutsideTint;
                return o;
            }

            fixed4 frag(Varying v) : SV_Target { return v.tint; }
            ENDCG
        }
    }
    Fallback Off
}
