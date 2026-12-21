# 强子 004.2 云端独立验收

冻结四源Hash前后相等：
- AoiGridObserver.cs 01e9c54cd59968e91c41240b02abff54405be1f3a9e49333a44dddfabb927675
- AoiObserverHistory.cs 11b56120aef5a95c9384dc8e61e90b8b563a4c4ad57240c02aa70be3eeb206e0
- IncrementalLooseGridCandidate.Observer.cs b60188fdcc66bfc57276532ac77cc771bfe49229a82dccbad16b8994df28a4a2
- IncrementalLooseGridCandidate.cs 092a65fecf9f85e0d6a10cd2b5733915efd2d8e5fd305a67c7da8257db476f2b

云端 Linux C#9/.NET10，产品源+托管几何替身，未改Mac或旧版本，无Unity实机。004.1全部完整replay逐数相同：
- CoreReplay.txt PASS 1,472,576 assertions / 4,022 observer frames / 73,152 scans / 9,872 member visits / 3,119 exact tests。
- GridReplay.txt PASS 788,767 assertions / 1,220 adapter frames / 30 fallback frames / 26,753 buckets / 13,688 LargeScans / 4,036 LargeDirtyTests / 11,289 exact tests。

004.2新增专项后 `GridFinal.txt` PASS **788,856 assertions / 1,227 Compare-counted adapter frames / 30 fallback frames / 26,873 bucketScans / 13,688 LargeScans / 4,036 LargeDirtyTests / 11,294 exactTests**。另有3成功直接Advance及1注入失败未计入上述工作累计，但断言已计入。GridOracle.cs SHA dc238851f47611fc0644f43541d49c0f2c28af6c00e873ecfa62155f2bd812b0；测试CSharpGate 1/1零违规。

## 新专项
1. 保持Fat覆盖与双层相机量化格不变，让真实Body从x12.8向x11.9移动，跨过合成真实view边界，真实index无重索引或桶增删。captureDeltas=true、captureBodyDirty=false：HasCompleteDeltas=true且HasCompleteBodyDirty=false；精确observer全量测试2个Inside、粗模式0，两个观察者均零整桶读取，期待可见资格变化正确，无全量Rebuilt。
2. captureBodyDirty=true恢复：静帧零精判/整桶；后续真实Body变化恢复仅1个Dirty精判。
3. 同量化范围下仅改变cameraChanged及独立精确谓词，精确资格更新且2个Inside被重新检测，粗模式不改变资格/零精判；整桶不扫描。
4. 同格精确谓词异常，旧Version/Zone/Visible保留，同一封存Frame重试成功。此前所有跳帧、会话重建、frame池化释放、captureDeltas=false与恢复、两个observer、跨层换代等仍通过。

**边界**：本结果仅说明算法正确性及工作计数；不证明GC减少或CPU速度，也不证明真实Unity视锥、资源回收和渲染，通过证据需分别测量。
