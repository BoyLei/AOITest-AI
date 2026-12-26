using System;
using System.Collections.Generic;
using MackySoft.Vision;
using UnityEngine;

namespace AoiVisionValidation
{
    // Optional camera diagnostic. This must never feed AOI candidate results.
    // Snapshot positions/bounds belong to the test scene and may exist without rendered Views.
    /// <summary>
    /// 通过 CullingGroup 诊断各相机的独立裁剪结果。
    /// </summary>
    public sealed class VisionCullingDiagnostic : MonoBehaviour
    {
        /// <summary>
        /// 为裁剪组提供单个球形测试目标。
        /// </summary>
        private sealed class Sphere : ICullingTarget
        {
            public TransformUpdateMode BoundingSphereUpdateMode => TransformUpdateMode.Static;
            public BoundingSphere BoundingSphere { get; private set; }
            public CullingGroup.StateChanged OnStateChanged { get; set; }

            private readonly CullingGroupProxy group;
            private bool reportedVisible;
            public Sphere(CullingGroupProxy owner, BoundingSphere bounds, Action<bool> changed)
            {
                group = owner;
                BoundingSphere = bounds;
                OnStateChanged = ev =>
                {
                    if (reportedVisible == ev.isVisible)
                    {
                        return;
                    }

                    reportedVisible = ev.isVisible;
                    changed(reportedVisible);
                };
                group.Add(this);
            }

            public void Set(BoundingSphere sphere) => BoundingSphere = sphere;
            public BoundingSphere UpdateAndGetBoundingSphere() => BoundingSphere;
            public bool IsVisible() => group.IsVisible(this);
            public int GetDistance() => group.GetDistance(this);
        }

        /// <summary>
        /// 保存诊断观察者和相关裁剪状态。
        /// </summary>
        private sealed class Observer
        {
            public Camera Camera;
            public GameObject Object;
            public CullingGroupProxy Group;
            public Sphere[] Spheres;
            public int Visible;
            public int Transitions;
        }

        private Observer primary;
        private Observer preview;
        public int PrimaryVisible => primary?.Visible ?? 0;
        private bool PreviewIsRendering => preview != null && preview.Camera != null && preview.Camera.isActiveAndEnabled;
        public int PreviewVisible => PreviewIsRendering ? preview.Visible : 0;
        public int PrimaryTransitions => primary?.Transitions ?? 0;
        public int PreviewTransitions => preview?.Transitions ?? 0;
        public int SubjectCount => primary?.Spheres.Length ?? 0;
        public string Summary => primary == null ? "Vision: off" : $"Vision (last camera cull): primary {PrimaryVisible}/{SubjectCount}, " + ((!PreviewIsRendering) ? "preview off" : $"preview {PreviewVisible}/{SubjectCount}");

        // Call only when enabled. Passing no preview Camera does not create one.
        // The outer scene owns cameras, subjects and mode transitions.
        public void Configure(Camera primaryCamera, Camera previewCamera, IReadOnlyList<BoundingSphere> subjects)
        {
            Clear();
            if (!isActiveAndEnabled || primaryCamera == null || subjects == null)
            {
                return;
            }

            primary = Make(primaryCamera, subjects, "Vision diagnostic: primary");
            if (previewCamera != null && previewCamera != primaryCamera)
            {
                preview = Make(previewCamera, subjects, "Vision diagnostic: preview");
            }
        }

        // Caller invokes when the subject snapshot has changed, not on repaint.
        // Camera move/rotation alone requires no call; the engine updates on actual cull.
        public void UpdateSubjects(IReadOnlyList<BoundingSphere> subjects)
        {
            if (primary == null || subjects == null)
            {
                return;
            }

            if (subjects.Count != SubjectCount)
            {
                Configure(primary.Camera, preview?.Camera, subjects);
                return;
            }

            Update(primary, subjects);
            Update(preview, subjects);
        }

        private Observer Make(Camera camera, IReadOnlyList<BoundingSphere> bounds, string label)
        {
            var child = new GameObject(label);
            child.transform.SetParent(transform, false);
            var group = child.AddComponent<CullingGroupProxy>();
            group.TargetCamera = camera;
            group.DistanceReferencePoint = camera.transform;
            group.BoundingDistances = new[]
            {
                float.PositiveInfinity
            };
            group.TargetsUpdateMode = CullingTargetsUpdateMode.Manual;
            var observer = new Observer
            {
                Camera = camera,
                Object = child,
                Group = group,
                Spheres = new Sphere[bounds.Count]
            };
            for (int i = 0; i < bounds.Count; i++)
            {
                observer.Spheres[i] = new Sphere(group, bounds[i], visible =>
                {
                    observer.Visible += visible ? 1 : -1;
                    observer.Transitions++;
                });
            }

            group.UpdateTargets();
            return observer;
        }

        private static void Update(Observer observer, IReadOnlyList<BoundingSphere> subjects)
        {
            if (observer == null)
            {
                return;
            }

            for (int i = 0; i < subjects.Count; i++)
            {
                observer.Spheres[i].Set(subjects[i]);
            }

            observer.Group.UpdateAllBoundingSphereTransforms();
        }

        private static void DisposeObserver(Observer observer)
        {
            if (observer == null || observer.Object == null)
            {
                return;
            }

            observer.Object.SetActive(false);
            Destroy(observer.Object);
        }

        public void Clear()
        {
            DisposeObserver(primary);
            DisposeObserver(preview);
            primary = preview = null;
        }

        private void OnDisable() => Clear();
    }
}
