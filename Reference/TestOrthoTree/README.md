# OrthoTree — Linux native reference, not a Unity runtime choice
[03046e2e782ac299cfd7f4146f750217e216ba97](https://github.com/attcs/Octree/tree/03046e2e782ac299cfd7f4146f750217e216ba97), MIT. No upstream source or binary imported.
Linux x86-64, G++ 14.2 ran the synthetic comparison over 150 frames, 103 static points and 2 moving observers, 92,850 assertions passed. RangeSearch produces box candidates; the harness applies exact sphere checks and per-observer state. At the edge: single radius 100 flipped 130 times; external 100-enter/110-exit flipped twice. A remote preview query did not change the main query. Neither frustum/GPU rendering, Unity CPU/GC, dynamic index updates nor IL2CPP is covered.
To reproduce outside Unity on Linux, retrieve single_include/orthotree.h from the pinned commit. Rename the shared fixture under ../TestNanoflann to compare.cpp (or use -x c++ instead), then:
```sh
g++ -O2 -std=c++20 -DORTHO -I <single_include-directory> compare.cpp -o ortho-test && ./ortho-test
```
