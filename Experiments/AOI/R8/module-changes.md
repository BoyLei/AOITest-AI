# R8 变更
独立新增显式 PredictionStrategy.Deferred；Early/Disabled 及默认未切换。只把未来目标包围盒和目标细格坐标作为候选（用中心按需算格）；正式 Fat/桶只受实际越界、新生/换代、实际缩小降层影响。候选必须同 session、同 Fat revision、在预测时限内、实际 Body 在候选盒内且中心落在同细格，才作为真实重登记的范围。其他情况从真实 Body 建盒。
