# cloudwu/aoi — reference only
Pinned source: [54660b509d6f91bba24d0307c565a5f355508812](https://github.com/cloudwu/aoi/tree/54660b509d6f91bba24d0307c565a5f355508812). No clear upstream license was found, so no upstream source or binary is copied and no Unity runtime is registered.
On Linux x86-64, GCC 14.2.0 rebuilt the upstream C/H and a synthetic fixture. The 13/13 expected observations confirm a limitation: Near fires (and can repeat inside), but no Leave is emitted; a large step across the region does not produce intermediate events. This is not Unity coverage.
Reproduce outside Unity only when authorized to retrieve/use the upstream: place aoi.c, aoi.h and the checked-in fixture together in a scratch directory, rename the fixture to cloudwu-fixture.c, then run:
```sh
gcc -O2 -std=c11 aoi.c cloudwu-fixture.c -lm -o cloudwu-test && ./cloudwu-test
```
