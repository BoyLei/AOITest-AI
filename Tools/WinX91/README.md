# COLD-01 Windows isolated configuration experiment

Base 4c443b6769c65c562cf34c212f95857d6273c1e6. Program.cs is the unchanged r7 source, SHA-256 2e9448403f180a2716da575477d67747c2e9841e8fac8fd660ffc0505661fdf7.

From this folder with Python 3 (assertions enabled), Windows x64 SDK 10.0.100 and the 22 matching Release WorldSpatial assemblies from that base:

    python run.py --isolated-all-far DOTNET_ROOT RELEASE_DLL_DIR NEW_OUTPUT_DIR
    python verify.py NEW_OUTPUT_DIR

Use an empty destination that does not exist yet. The launcher accepts no production input. It creates disposable zero-observer worlds with 17,625 entities on fixed tracks inside their original cells. Only the separate camera negative control has an observer. No production setting, existing world or near-field timer is changed. Stop using the launcher to revert.

Both arms set four global limits (world, visible, preload, external) to (200,200,300,500) or (500,500,500,500) ticks at 1000 ticks/s. This does not switch entities between zones. The second configuration changes public tickets and silent publication versions. Do not use it in a mixed world. Seeing the entity immediately in the camera control does not prove restoration of near-field deadlines.

Run ABBA in separate processes per workload. Each timed process warms a separate world before recording 40 frames. The audit independently checks every pose and cell membership. Inspect the negative controls in camera*.csv. In move, simultaneous writes precede processing of due tickets. In silent, they are consumed. Keep all frames including first and worst. Compare total_ms, not sums of stage peaks.

Win X91 Ryzen 7 9700X .NET 10.0.0 measured move mean 8.542 to 6.405 ms but max 25.000 to 43.383 ms. Silent max 22.957 to 44.360 ms. Experimental only. Neither meets the 3 ms peak target.
