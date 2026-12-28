using WorldSpatial.V1.Contracts;

namespace WorldSpatial.V1.Publication;

/// <summary>完整版本发布后的单观察者通知；回调内只能读取该已提交版本，写入登记到下一事务。</summary>
public delegate void PublicationNotice(ObserverHandle observer, long version);
