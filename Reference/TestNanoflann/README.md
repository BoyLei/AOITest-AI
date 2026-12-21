# nanoflann — Linux native reference, not a Unity runtime choice
[4e832c0842f2de9072a00736d542741e578cfc7c](https://github.com/jlblancoc/nanoflann/tree/4e832c0842f2de9072a00736d542741e578cfc7c), BSD-2-Clause. No upstream source or binary imported.
Linux x86-64, G++ 14.2 ran 150 frames, 103 static points and 2 moving observers, 92,850 assertions passed. KD-tree radiusSearch uses squared radii for this L2 metric; state/history are external. The same edge case flipped 130 times without hysteresis and twice with external 100-enter/110-exit; preview query did not affect main query. Neither frustum/GPU rendering, Unity CPU/GC, dynamic index updates nor IL2CPP is covered.
To reproduce outside Unity on Linux, obtain include/nanoflann.hpp from the pinned commit, place it beside the fixture renamed compare.cpp, and run:
```sh
g++ -O2 -std=c++20 compare.cpp -o nano-test && ./nano-test
```
