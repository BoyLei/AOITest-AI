using System.Collections.Generic;
using System.Collections.ObjectModel;

namespace WorldSpatial.V1.Presentation
{
    /// <summary>按到达顺序记录静态事件值副本，并仅暴露只读视图。</summary>
    public sealed class StaticZoneTransitionRecorder : IStaticZoneTransitionConsumer
    {
        private readonly List<StaticZoneTransition> transitions = new();
        private readonly ReadOnlyCollection<StaticZoneTransition> view;

        public StaticZoneTransitionRecorder()
        {
            view = transitions.AsReadOnly();
        }

        /// <summary>已记录的净区带变化数量。</summary>
        public int Count => transitions.Count;

        /// <summary>不得由外部直接写入、清空或重新排序的只读记录。</summary>
        public IReadOnlyList<StaticZoneTransition> Transitions => view;

        /// <summary>追加静态变化的值副本。</summary>
        public void OnZoneChanged(StaticZoneTransition transition)
        {
            transitions.Add(transition);
        }
    }
}
