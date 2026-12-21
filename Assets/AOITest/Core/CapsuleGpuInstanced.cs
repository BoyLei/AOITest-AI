using System;
using UnityEngine;
using UnityEngine.Rendering;

namespace AOITest
{
    // Optional visual backend. Shares the canonical lease/state textures with the CPU backend.
    /// <summary>
    /// 维护 GPU 间接实例绘制所需的缓冲和提交。
    /// </summary>
    internal sealed class CapsuleGpuInstanced : IDisposable
    {
        internal const string ShaderName = "AOITest/CapsuleGpuInstanced";
        private const CameraEvent RenderEvent = CameraEvent.AfterForwardOpaque;
        private static readonly int slotsPropertyId = Shader.PropertyToID("_Slots");
        private static readonly int aoiStatePropertyId = Shader.PropertyToID("_AoiState");
        private static readonly int aoiDataPropertyId = Shader.PropertyToID("_AoiData");
        private static readonly int insideTintPropertyId = Shader.PropertyToID("_InsideTint");
        private static readonly int bufferTintPropertyId = Shader.PropertyToID("_BufferTint");
        private static readonly int outsideTintPropertyId = Shader.PropertyToID("_OutsideTint");
        private readonly Camera camera;
        private Mesh mesh;
        private Material material;
        private ComputeBuffer args;
        private CommandBuffer draw;
        private Vector4 aoiData;
        private bool active;
        internal CapsuleGpuInstanced(Camera camera, Material source)
        {
            this.camera = camera;
            if (!camera || !source)
            {
                throw new ArgumentException("Camera and capsule source material are required.");
            }

            if (!SystemInfo.supportsInstancing || !SystemInfo.supportsComputeShaders || SystemInfo.graphicsShaderLevel < 45 || GraphicsSettings.currentRenderPipeline != null)
            {
                throw new NotSupportedException("GPU capsules require indirect instancing (shader level 4.5) and the built-in pipeline.");
            }

            var shader = Shader.Find(ShaderName);
            if (!shader || !shader.isSupported)
            {
                throw new NotSupportedException($"Shader not available: {ShaderName}");
            }

            try
            {
                var slots = source.GetTexture(slotsPropertyId);
                var state = source.GetTexture(aoiStatePropertyId);
                if (!slots || slots.width != 128 || !state)
                {
                    throw new InvalidOperationException("GPU capsule slot/state texture contract is not satisfied.");
                }

                mesh = AoiDemo.MakeCapsule(.5f);
                material = new Material(shader)
                {
                    name = "AOI optional indirect capsules",
                    enableInstancing = true
                };
                material.SetTexture(slotsPropertyId, slots);
                material.SetTexture(aoiStatePropertyId, state);
                material.SetColor(insideTintPropertyId, source.GetColor(insideTintPropertyId));
                material.SetColor(bufferTintPropertyId, source.GetColor(bufferTintPropertyId));
                material.SetColor(outsideTintPropertyId, source.GetColor(outsideTintPropertyId));
                aoiData = source.GetVector(aoiDataPropertyId);
                material.SetVector(aoiDataPropertyId, aoiData);
                args = new ComputeBuffer(1, 5 * sizeof(uint), ComputeBufferType.IndirectArguments);
                args.SetData(new[] { mesh.GetIndexCount(0), (uint)(slots.width * slots.height), mesh.GetIndexStart(0), mesh.GetBaseVertex(0), 0u });
                draw = new CommandBuffer
                {
                    name = "AOI indirect capsules (persistent)"
                };
                draw.DrawMeshInstancedIndirect(mesh, 0, material, 0, args, 0);
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        internal void SetActive(bool enabled)
        {
            if (enabled == active)
            {
                return;
            }

            if (draw == null)
            {
                if (enabled)
                {
                    throw new ObjectDisposedException(nameof(CapsuleGpuInstanced));
                }

                return;
            }

            if (camera)
            {
                if (enabled)
                {
                    camera.AddCommandBuffer(RenderEvent, draw);
                }
                else
                {
                    camera.RemoveCommandBuffer(RenderEvent, draw);
                }
            }

            active = enabled;
        }

        internal void SetBlack(bool enabled) => SetVisualMode(enabled, false);
        internal void SetVisualMode(bool enabled, bool slotVisibility)
        {
            float next = enabled ? 1f : 0f;
            float mode = slotVisibility ? 1f : 0f;
            if (aoiData.y == next && aoiData.w == mode || !material)
            {
                return;
            }

            aoiData.y = next;
            aoiData.w = mode;
            material.SetVector(aoiDataPropertyId, aoiData);
        }

        public void Dispose()
        {
            SetActive(false);
            draw?.Release();
            draw = null;
            args?.Release();
            args = null;
            if (material)
            {
                UnityEngine.Object.Destroy(material);
            }

            if (mesh)
            {
                UnityEngine.Object.Destroy(mesh);
            }

            material = null;
            mesh = null;
        }
    }
}
