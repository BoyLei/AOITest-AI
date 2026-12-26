using System;
using UnityEngine;
using UnityEngine.Rendering;

namespace AOITest
{
    // Rendering-only adapter. CapsuleLeases and SelectedAoi remain authoritative.
    // All engines receive the same lease and zone inputs.
    /// <summary>
    /// 管理 GameObject 胶囊视图的借出、绑定和回收。
    /// </summary>
    internal sealed class CapsuleGameObjects : IDisposable
    {
        private const int Unbound = -1;
        private readonly EntityCatalog entities;
        private readonly GameObject root;
        private readonly SlotView[] views;
        private readonly Mesh[] shapes = new Mesh[AoiDemo.Bins];
        private readonly Material[] palette = new Material[3];
        private bool disposed;
        /// <summary>
        /// 记录单个胶囊表现槽位及其 Unity 组件。
        /// </summary>
        private sealed class SlotView
        {
            public GameObject Object;
            public MeshFilter Filter;
            public MeshRenderer Renderer;
            public int Id = Unbound;
            public int Zone = Unbound;
        }

        public int CreatedCount { get; private set; }
        public int LiveCount { get; private set; }
        public int BoundCount { get; private set; }

        public CapsuleGameObjects(Transform parent, Shader flatShader, EntityCatalog entities) : this(parent, flatShader, entities, entities == null ? 0 : entities.Config.Capacity)
        {
        }

        public CapsuleGameObjects(Transform parent, Shader flatShader, EntityCatalog entities, int capacity)
        {
            if (!parent)
            {
                throw new ArgumentNullException(nameof(parent));
            }

            if (!flatShader || !flatShader.isSupported)
            {
                throw new ArgumentException("Supported flat shader required.", nameof(flatShader));
            }

            if (entities == null)
            {
                throw new ArgumentException("Full body table required.", nameof(entities));
            }

            this.entities = entities;
            views = new SlotView[capacity];
            root = new GameObject("Capsules (Unity GameObject pool)");
            root.transform.SetParent(parent, false);
            root.SetActive(false);
            try
            {
                palette[0] = new Material(flatShader)
                {
                    name = "AOI Outside",
                    color = Color.black
                };
                palette[1] = new Material(flatShader)
                {
                    name = "AOI Buffer",
                    color = (Color)new Color32(112, 15, 23, 255)
                };
                palette[2] = new Material(flatShader)
                {
                    name = "AOI Inside",
                    color = Color.white
                };
                for (int bin = 0; bin < shapes.Length; bin++)
                {
                    var mesh = AoiDemo.MakeCapsule(entities.Config.Radius(bin), entities.Config.Height);
                    shapes[bin] = mesh;
                    mesh.UploadMeshData(true);
                }
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        public void SetActive(bool on)
        {
            if (!disposed && root.activeSelf != on)
            {
                root.SetActive(on);
            }
        }

        private SlotView Create(int slot)
        {
            var go = new GameObject("Capsule slot " + slot);
            go.SetActive(false);
            go.transform.SetParent(root.transform, false);
            var filter = go.AddComponent<MeshFilter>();
            var renderer = go.AddComponent<MeshRenderer>();
            renderer.enabled = false;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            renderer.lightProbeUsage = LightProbeUsage.Off;
            renderer.reflectionProbeUsage = ReflectionProbeUsage.Off;
            renderer.motionVectorGenerationMode = MotionVectorGenerationMode.ForceNoMotion;
            var view = new SlotView
            {
                Object = go,
                Filter = filter,
                Renderer = renderer
            };
            views[slot] = view;
            CreatedCount++;
            LiveCount++;
            return view;
        }

        private void Unbind(int slot)
        {
            var view = views[slot];
            if (view == null || view.Id == Unbound)
            {
                return;
            }

            view.Renderer.enabled = false;
            view.Object.SetActive(false);
            view.Id = view.Zone = Unbound;
            BoundCount--;
        }

        private void Bind(int slot, int id)
        {
            var view = views[slot] ?? Create(slot);
            if (view.Id == id)
            {
                return;
            }

            if (view.Id != Unbound)
            {
                Unbind(slot);
            }

            var body = entities[id];
            int bin = Mathf.Clamp(Mathf.RoundToInt((body.Radius - entities.Config.MinRadius) * (shapes.Length - 1) / Mathf.Max(.00001f, entities.Config.MaxRadius - entities.Config.MinRadius)), 0, shapes.Length - 1);
            view.Object.transform.localPosition = body.Center;
            if (view.Filter.sharedMesh != shapes[bin])
            {
                view.Filter.sharedMesh = shapes[bin];
            }

            view.Id = id;
            BoundCount++;
            view.Object.SetActive(true); // Renderer stays disabled until authoritative Publish.
        }

        public void ApplyLeases(CapsuleLeases leases)
        {
            // A move may reuse a released slot in the very same frame. Release first.
            foreach (int slot in leases.ReleasedSlots)
            {
                Unbind(slot);
            }

            foreach (int id in leases.AcquiredIds)
            {
                Bind(leases.Slot(id), id);
            }

            // Same-frame entrants reuse leaving objects; unmatched exits do not keep spare
            // native GameObjects outside 30m. Unbind has already disabled them before Destroy.
            foreach (int slot in leases.ReleasedSlots)
            {
                Trim(slot);
            }
        }

        private void Trim(int slot)
        {
            var view = views[slot];
            if (view == null || view.Id != Unbound)
            {
                return;
            }

            views[slot] = null;
            LiveCount--;
            UnityEngine.Object.Destroy(view.Object);
        }

        public void SyncAll(CapsuleLeases leases)
        {
            // Mode switches can skip prior deltas. Reconcile from the current lease snapshot.
            for (int slot = 0; slot < views.Length; slot++)
            {
                var view = views[slot];
                if (view != null && view.Id != Unbound && leases.Slot(view.Id) != slot)
                {
                    Unbind(slot);
                }
            }

            var active = leases.Active;
            for (int i = 0; i < active.Count; i++)
            {
                int id = active[i];
                Bind(leases.Slot(id), id);
            }

            for (int slot = 0; slot < views.Length; slot++)
            {
                Trim(slot);
            }
        }

        public void UpdatePositions(CapsuleLeases leases)
        {
            foreach (int id in leases.Active)
            {
                var view = views[leases.Slot(id)];
                if (view != null && view.Id == id)
                {
                    view.Object.transform.localPosition = entities[id].Center;
                }
            }
        }

        public void Publish(CapsuleLeases leases, int[] zones, bool showBlack)
        {
            var active = leases.Active;
            for (int i = 0; i < active.Count; i++)
            {
                int id = active[i];
                var view = views[leases.Slot(id)];
                if (view == null || view.Id != id)
                {
                    throw new InvalidOperationException("Capsule view not synced to current lease.");
                }

                int zone = Mathf.Max(0, zones[id]);
                // This view already owns a valid 30m lease: unclassified maps to outside black.
                // showBlack is visual only and never releases a lease.
                bool visible = zone > 0 || zone == 0 && showBlack;
                if (visible && view.Zone != zone)
                {
                    view.Renderer.sharedMaterial = palette[zone];
                    view.Zone = zone;
                }

                if (view.Renderer.enabled != visible)
                {
                    view.Renderer.enabled = visible;
                }
            }
        }

        public void Dispose()
        {
            if (disposed)
            {
                return;
            }

            disposed = true;
            root.SetActive(false);
            UnityEngine.Object.Destroy(root);
            foreach (var mesh in shapes)
            {
                if (mesh)
                {
                    UnityEngine.Object.Destroy(mesh);
                }
            }

            foreach (var material in palette)
            {
                if (material)
                {
                    UnityEngine.Object.Destroy(material);
                }
            }
        }
    }
}
