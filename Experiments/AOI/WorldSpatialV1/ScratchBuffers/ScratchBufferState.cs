namespace WorldSpatial.V1.ScratchBuffers
{
    /// <summary>临时缓冲区在一个批生命周期中的阶段。</summary>
    public enum ScratchBufferState
    {
        /// <summary>空闲，可供下一批借用；不保留上一批有效项。</summary>
        Free,
        /// <summary>本批正在写入，可追加并按需扩容。</summary>
        Writing,
        /// <summary>本批已封存，只读供消费者查看，直到释放。</summary>
        Published
    }
}
